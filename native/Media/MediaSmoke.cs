#if DEBUG
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace ViewEverything.Native;
internal static partial class Smoke
{
    static async Task CheckMedia(Desktop app,string folder,Action<bool,string> check)
    {
        var samples=Environment.GetEnvironmentVariable("VE_MEDIA_SAMPLES");
        if(samples==null)return;
        var editor=app.NewWindow();
        editor.Raise();
        try{
            foreach(var codec in new[]{"h264","hevc","av1","vp9","pq","hlg"}){
                var path=Path.Combine(samples,codec+".mp4");
                var quick=codec is "hevc" or "vp9" or "hlg";
                if(quick)app.Preview([path],new System.Drawing.Rectangle(40,40,45,45));
                else editor.Add(path);
                var window=quick?app.Quick!:editor;
                var view=(MediaView)window.CurrentFile!.View!;
                await WaitUntil(()=>view.Frames>0,"decoded frame "+codec);
                check(view.FrameWidth==384,"video "+codec+" "+view.VideoLabel);
                if(codec is "pq" or "hlg")check(view.VideoLabel.Contains(codec.ToUpperInvariant()+" → SDR"),"mapped HDR "+codec);
                if(codec is "h264" or "hevc"){
                    var before=view.Frames;
                    for(int i=0;i<20;i++)view.Scrub(i*.14);
                    view.Scrub(4.1);
                    await WaitUntil(()=>view.Frames>before,"seek "+codec);
                    var actual=view.Pixels();
                    check(actual.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(samples,codec+".bgra"))),"frame 123 from long GOP "+codec);
                    view.PlayTest();
                    await WaitUntil(()=>view.Frames>before+7,"video playback "+codec);
                    view.PauseTest();
                    check(view.Frames>before+7,"play/pause "+codec);
                    window.SwitchView(ViewMode.Hex);
                    await WaitUntil(()=>window.CurrentFile?.View is LargeTextView {HexMode:true},"hex "+codec);
                    window.SwitchView(ViewMode.Text);
                    await WaitUntil(()=>window.CurrentFile?.View is LargeTextView {HexMode:false},"text "+codec);
                    window.SwitchView(ViewMode.Auto);
                    check(window.CurrentFile?.View==view,"restore video "+codec);
                }
                if(codec=="pq"){
                    var clip=Path.Combine(folder,"mapped.mp4");
                    var details=await MediaTools.ReadMetadata(path,default);
                    await MediaTools.ExportClip(path,clip,true,1,2,0,default,details.Filter);
                    var output=await MediaTools.ReadMetadata(clip,default);
                    check(output.Codec=="h264" && output.Primaries=="bt709" && output.HasAudio,"HDR clip to SDR H.264");
                }
                if(quick){window.Dismiss();await WaitUntil(()=>app.Quick==null,"close video");}
            }
        }finally{editor.ForceClose();}
    }
}

internal sealed partial class MediaView
{
    internal long Frames=>stream?.Presented??0;
    internal int FrameWidth=>(decoded.Source as BitmapSource)?.PixelWidth??0;
    internal string VideoLabel=>metadata.Description;
    internal void Scrub(double value)=>MoveTo(value);
    internal void PlayTest()=>Play();
    internal void PauseTest()=>Pause();
    internal byte[] Pixels(){
        var image=(BitmapSource)decoded.Source;
        byte[] result=new byte[image.PixelWidth*image.PixelHeight*4];
        image.CopyPixels(result,image.PixelWidth*4,0);
        return result;
    }
}
#endif
