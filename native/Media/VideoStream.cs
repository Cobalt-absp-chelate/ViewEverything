using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Buffers;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.Wave;

namespace ViewEverything.Native;

// A seek starts at the preceding keyframe. FFmpeg discards earlier frames before
// writing the requested timestamp, even for open GOPs and reordered B-frames.
internal sealed class VideoStream(string source,MediaTools.Metadata info,Image screen,Action ended,Action<string> failed):IDisposable
{
    CancellationTokenSource? active;
    WriteableBitmap? frame;
    volatile float gain=.78f;
    readonly Stopwatch clock=new();
    double origin,speed=1;
#if DEBUG
    internal long Presented {get;private set;}
#endif
    internal double Position=>origin+clock.Elapsed.TotalSeconds*speed;
    internal void Volume(double level)=>gain=(float)Math.Clamp(level,0,1);

    internal void Stop()
    {
        clock.Stop();
        active?.Cancel();
        active=null;
    }
    public void Dispose(){Stop();screen.Source=null;frame=null;}

    internal void Seek(double seconds,bool play,double rate,bool debounce=false)
    {
        Stop();
        origin=seconds;speed=rate;clock.Reset();
        active=new CancellationTokenSource();
        _=Pump(seconds,play,rate,debounce,active);
    }

    static string Number(double value)=>value.ToString("0.######",CultureInfo.InvariantCulture);
    Process Start(double seconds,params string[] output)
    {
        var options=new ProcessStartInfo(MediaTools.Decoder){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"-nostdin","-hide_banner","-loglevel","error","-protocol_whitelist","file,pipe","-threads","4",
            "-filter_threads","3","-ss",Number(seconds),"-i",source})options.ArgumentList.Add(arg);
        foreach(string arg in output)options.ArgumentList.Add(arg);
        options.ArgumentList.Add("pipe:1");
        var process=Process.Start(options)??throw new IOException("视频解码器启动失败");
        process.BeginErrorReadLine();
        return process;
    }
    static void Kill(Process process)
    {
        try{if(!process.HasExited)process.Kill();}
        catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
    }

    async Task Pump(double seconds,bool play,double rate,bool debounce,CancellationTokenSource job)
    {
        var token=job.Token;
        try{
            if(debounce)await Task.Delay(75,token);
            double scale=Math.Min(1,Math.Min(1920d/info.Width,1080d/info.Height));
            int width=Math.Max(2,(int)(info.Width*scale)&~1), height=Math.Max(2,(int)(info.Height*scale)&~1);
            double start=info.Seconds>0?Math.Min(seconds,Math.Max(0,info.Seconds-1/info.Fps)):seconds;
            var filters=new List<string>();
            if(play)filters.Add("fps="+Number(info.Fps));
            filters.Add($"scale={width}:{height}:flags=bilinear");
            if(info.Filter is {Length:>0} color)filters.Add(color);
            filters.Add("format=bgra");
            var args=new List<string>{"-map","0:V:0","-an","-sn","-dn","-vf",string.Join(',',filters)};
            if(!play)args.AddRange(["-frames:v","1"]);
            args.AddRange(["-c:v","rawvideo","-threads:v","1","-f","rawvideo"]);
            await Task.Run(async()=>{
                token.ThrowIfCancellationRequested();
                using var process=Start(start,args.ToArray());
                using var cancel=token.Register(()=>Kill(process));
                var pipe=process.StandardOutput.BaseStream;
                int length=width*height*4;
                var pixels=ArrayPool<byte>.Shared.Rent(length);
                int count=0;
                using var audioStop=CancellationTokenSource.CreateLinkedTokenSource(token);
                var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var begin=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task audio=Task.CompletedTask;
                if(play && info.HasAudio)audio=PlayAudio(start,rate,ready,begin.Task,audioStop.Token);
                else ready.TrySetResult();
                try{
                    while(await pipe.ReadAtLeastAsync(pixels.AsMemory(0,length),length,false,token)==length){
                        token.ThrowIfCancellationRequested();
                        double stamp=count++/info.Fps/rate;
                        if(count==1){
                            await ready.Task.WaitAsync(TimeSpan.FromSeconds(6),token);
                            await screen.Dispatcher.InvokeAsync(()=>{
                                if(active!=job)return;
                                if(frame==null||frame.PixelWidth!=width||frame.PixelHeight!=height)
                                    screen.Source=frame=new WriteableBitmap(width,height,96,96,PixelFormats.Bgra32,null);
                                if(play)clock.Restart();
                                begin.TrySetResult();
                            },System.Windows.Threading.DispatcherPriority.Render,token);
                        }
                        double wait=stamp-clock.Elapsed.TotalSeconds;
                        if(wait>.002)await Task.Delay(TimeSpan.FromSeconds(wait),token);
                        if(count>1 && wait<-.07 && count%6!=0)continue;
                        await screen.Dispatcher.InvokeAsync(()=>{
                            if(active!=job)return;
                            frame!.WritePixels(new Int32Rect(0,0,width,height),pixels,width*4,0);
#if DEBUG
                            Presented++;
#endif
                        },System.Windows.Threading.DispatcherPriority.Render,token);
                        if(!play)break;
                    }
                    token.ThrowIfCancellationRequested();
                    if(count==0)throw new InvalidDataException("无法读取所选视频帧。");
                }finally{
                    ArrayPool<byte>.Shared.Return(pixels);
                    audioStop.Cancel();
                    Kill(process);
                    await audio;
                }
            },token);
            if(active==job && play){clock.Stop();ended();}
        }catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception error) when(error is not OutOfMemoryException){
            if(active==job){clock.Stop();failed(error.Message);}
        }finally{
            if(active==job)active=null;
            job.Dispose();
        }
    }

    async Task PlayAudio(double at,double rate,TaskCompletionSource ready,Task begin,CancellationToken token)
    {
        try{
            using var process=Start(at,"-map","0:a:0","-vn","-sn","-dn","-af","atempo="+Number(rate),"-ar","48000","-ac","2","-f","s16le");
            using var cancel=token.Register(()=>Kill(process));
            try{
                var pcm=new BufferedWaveProvider(new WaveFormat(48000,16,2)){BufferDuration=TimeSpan.FromSeconds(.6)};
                using var output=new WaveOutEvent{DesiredLatency=90,NumberOfBuffers=3};
                var volume=new VolumeWaveProvider16(pcm){Volume=gain};
                output.Init(volume);
                var bytes=new byte[7680];
                var audio=process.StandardOutput.BaseStream;
                bool started=false;
                while(!token.IsCancellationRequested){
                    int n=await audio.ReadAtLeastAsync(bytes,bytes.Length,false,token);
                    while(pcm.BufferedBytes+n>pcm.BufferLength)await Task.Delay(10,token);
                    volume.Volume=gain;
                    if(n>0)pcm.AddSamples(bytes,0,n);
                    if(!started && (pcm.BufferedBytes>=23040||n==0)){
                        ready.TrySetResult();
                        await begin.WaitAsync(token);
                        output.Play();started=true;
                    }
                    if(n==0)break;
                }
                while(pcm.BufferedBytes>0)await Task.Delay(20,token);
            }finally{Kill(process);}
        }catch(Exception e) when(e is not OutOfMemoryException){Debug.WriteLine(e.Message);}
        finally{ready.TrySetResult();}
    }
}
