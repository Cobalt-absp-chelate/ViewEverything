using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ViewEverything.Native;

internal static class MediaTools
{
    internal readonly record struct Metadata(bool HasVideo,bool HasAudio,double Seconds,int Width,int Height,double Fps,string Codec,
        string Primaries,string Transfer,string Matrix,string Range)
    {
        internal string Filter=>VideoColor.Filter(Primaries,Transfer,Matrix,Range);
        internal string Description=>string.Join(" · ",new[]{Codec switch{"hevc"=>"H.265 / HEVC","h264"=>"H.264 / AVC",_=>Codec.ToUpperInvariant()},
            $"{Width} × {Height}",Primaries switch{"bt2020"=>"BT.2020","smpte432"=>"Display P3","smpte431"=>"DCI-P3","bt709"=>"BT.709",_=>""},
            Transfer switch{"smpte2084"=>"PQ → SDR","arib-std-b67"=>"HLG → SDR",_=>""}}.Where(s=>s.Length>0));
    }
    internal static string Decoder=>Encoder.Value??throw new IOException("找不到视频解码器。");

    private static readonly Lazy<string?> Encoder = new(() => FindExecutable("ffmpeg.exe"));
    private static readonly Lazy<string?> Probe = new(() => FindExecutable("ffprobe.exe"));
    internal static bool Available => Encoder.Value is not null;
    internal static bool CanProbe => Probe.Value is not null;

    internal static async Task<Metadata> ReadMetadata(string path, CancellationToken token)
    {
        string output = await Execute(Probe.Value, [
            "-v", "error", "-protocol_whitelist", "file,pipe", "-show_entries",
            "format=duration:stream=codec_type,codec_name,width,height,avg_frame_rate,color_space,color_transfer,color_primaries,color_range,sample_aspect_ratio:stream_disposition=attached_pic:stream_side_data=rotation", "-of", "json", path
        ], token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(output);
        JsonElement root = document.RootElement;
        int width=0,height=0;
        double fps=30;
        string codec="",primaries="",transfer="",matrix="",range="";
        static string Field(JsonElement obj,string key)=>obj.TryGetProperty(key,out var value)?value.ToString():"";
        static double Ratio(string text,char sep,double fallback){
            var pair=text.Split(sep);
            return pair.Length==2 && double.TryParse(pair[0],CultureInfo.InvariantCulture,out double a) &&
                double.TryParse(pair[1],CultureInfo.InvariantCulture,out double b) && a>0 && b>0 && double.IsFinite(a/b)?a/b:fallback;
        }
        bool video = false;
        bool audio = false;
        if (root.TryGetProperty("streams", out JsonElement streams))
        {
            foreach (var stream in streams.EnumerateArray())
            {
                string? type = stream.GetProperty("codec_type").GetString();
                bool attached = stream.TryGetProperty("disposition", out JsonElement disposition)
                    && disposition.TryGetProperty("attached_pic", out JsonElement picture) && picture.GetInt32() == 1;
                if(!video && type=="video" && !attached){
                    video=true;
                    int.TryParse(Field(stream,"width"),out width);
                    int.TryParse(Field(stream,"height"),out height);
                    width=(int)Math.Round(width*Math.Clamp(Ratio(Field(stream,"sample_aspect_ratio"),':',1),.1,10));
                    if(stream.TryGetProperty("side_data_list",out var sides))
                        foreach(var side in sides.EnumerateArray())
                            if(int.TryParse(Field(side,"rotation"),out int angle) && angle%180!=0)(width,height)=(height,width);
                    fps=Math.Clamp(Ratio(Field(stream,"avg_frame_rate"),'/',30),1,60);
                    codec=Field(stream,"codec_name");primaries=Field(stream,"color_primaries");
                    transfer=Field(stream,"color_transfer");matrix=Field(stream,"color_space");range=Field(stream,"color_range");
                }
                audio |= type == "audio";
            }
        }

        double seconds = 0;
        if (root.TryGetProperty("format", out JsonElement format) && format.TryGetProperty("duration", out JsonElement duration))
            double.TryParse(duration.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds);

        return new Metadata(video, audio, double.IsFinite(seconds) && seconds > 0 ? seconds : 0,width,height,fps,codec,primaries,transfer,matrix,range);
    }

    internal static Task ExportClip(string source, string destination, bool video, double start, double end, int rotation, CancellationToken token,string color="")
    {
        var args = OpenMedia(source, start);
        args.AddRange(["-t", Seconds(end - start), "-map_metadata", "-1", "-map_chapters", "-1"]);
        if (video)
        {
            args.AddRange(["-map", "0:V:0", "-map", "0:a:0?", "-sn", "-dn"]);
            var filters = RotationFilters(rotation);
            if(color.Length>0)filters.Insert(0,color);
            filters.Add("setpts=PTS-STARTPTS");
            // H.264 4:2:0 requires even dimensions, including after a quarter turn.
            filters.Add("pad=ceil(iw/2)*2:ceil(ih/2)*2");
            args.AddRange(["-vf", string.Join(',', filters)]);
            if(color.Length>0)args.AddRange(["-colorspace","bt709","-color_primaries","bt709","-color_trc","bt709","-color_range","tv"]);
            AddMp4Encoding(args);
        }
        else
        {
            args.AddRange(["-map", "0:a:0", "-vn", "-sn", "-dn", "-c:a", "pcm_s16le", "-f", "wav"]);
        }
        return ExportAtomic(source, destination, args, token);
    }

    internal static Task ExportFrame(string source, string destination, double position, int rotation, CancellationToken token,string color="")
    {
        var args = OpenMedia(source, position);
        args.AddRange(["-map", "0:V:0", "-frames:v", "1", "-an", "-sn", "-dn"]);
        var filters = RotationFilters(rotation);
        if(color.Length>0)filters.Insert(0,color);
        if (filters.Count > 0) args.AddRange(["-vf", string.Join(',', filters)]);
        args.AddRange(["-c:v", "png", "-f", "image2", "-update", "1"]);
        return ExportAtomic(source, destination, args, token);
    }

    internal static Task CreatePlaybackCopy(string source, string destination, bool video, CancellationToken token)
    {
        var args = OpenMedia(source, 0);
        if (video)
        {
            args.AddRange(["-map", "0:V:0", "-map", "0:a:0?", "-sn", "-dn",
                "-vf", "scale=w='min(iw,1280)':h='min(ih,720)':force_original_aspect_ratio=decrease:force_divisible_by=2"]);
            AddMp4Encoding(args);
        }
        else
        {
            args.AddRange(["-map", "0:a:0", "-vn", "-sn", "-dn", "-c:a", "pcm_s16le", "-f", "wav"]);
        }
        return ExportAtomic(source, destination, args, token);
    }

    private static List<string> RotationFilters(int rotation) => rotation switch
    {
        90 => ["transpose=clock"],
        180 => ["hflip", "vflip"],
        270 => ["transpose=cclock"],
        _ => []
    };

    private static void AddMp4Encoding(List<string> arguments)
        => arguments.AddRange(["-c:v", File.Exists(Path.Combine(AppContext.BaseDirectory,"media","ffmpeg.exe"))?"libopenh264":"libx264", "-b:v", "8M", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", "-f", "mp4"]);

    private static List<string> OpenMedia(string source, double seconds)
    {
        List<string> arguments = ["-hide_banner", "-loglevel", "error", "-nostdin", "-n",
            "-protocol_whitelist", "file,pipe"];
        if (seconds > 0) arguments.AddRange(["-ss", Seconds(seconds)]);
        arguments.AddRange(["-i", source]);
        return arguments;
    }

    private static async Task ExportAtomic(string source, string destination, List<string> arguments, CancellationToken token)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择与原文件不同的导出位置。");
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".ve-media-{Guid.NewGuid():N}{Path.GetExtension(destination)}");
        arguments.Add(temporary);

        try
        {
            await Execute(Encoder.Value, arguments, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!File.Exists(temporary) || new FileInfo(temporary).Length == 0)
                throw new IOException("选定时间没有可导出的帧或音频。");
            File.Move(temporary, destination, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static async Task<string> Execute(string? executable, IEnumerable<string> arguments, CancellationToken token)
    {
        if (executable is null) throw new IOException("找不到本机的 FFmpeg 工具。");
        token.ThrowIfCancellationRequested();
        var launch = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        foreach (string argument in arguments) launch.ArgumentList.Add(argument);

        using var process = Process.Start(launch) ?? throw new IOException("无法启动媒体工具。");
        using var cancellation = token.Register(static state =>
        {
            var current = (Process)state!;
            try { if (!current.HasExited) current.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }, process);

        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        await Task.WhenAll(output, errors).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            string? detail = errors.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            throw new IOException(string.IsNullOrWhiteSpace(detail) ? "媒体处理失败。" : detail);
        }
        return output.Result;
    }

    private static string? FindExecutable(string name)
    {
        string candidate = Path.Combine(AppContext.BaseDirectory, "media",name);
        if (File.Exists(candidate)) return candidate;
        candidate=Path.Combine(AppContext.BaseDirectory,name);
        if (File.Exists(candidate)) return candidate;

        string variables = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string entry in variables.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string path = Environment.ExpandEnvironmentVariables(entry.Trim('"'));
            if (!Path.IsPathFullyQualified(path)) continue;
            candidate = Path.Combine(path, name);
            if (File.Exists(candidate)) return candidate;
        }

        string winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet");
        candidate = Path.Combine(winget, "Links", name);
        if (File.Exists(candidate)) return candidate;
        string packages = Path.Combine(winget, "Packages");
        if (!Directory.Exists(packages)) return null;

        try
        {
            return Directory.EnumerateDirectories(packages, "Gyan.FFmpeg*")
                .SelectMany(package => Directory.EnumerateDirectories(package, "ffmpeg-*"))
                .Select(directory => Path.Combine(directory, "bin", name))
                .FirstOrDefault(File.Exists);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static string Seconds(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
