#if DEBUG
using System;
using System.IO;
using System.Threading.Tasks;
using ImageMagick;

namespace ViewEverything.Native;

internal static class PhotoColorSmoke
{
    internal static async Task Check(string folder, Action<bool,string> check)
    {
        // The reference swatch is RGB 189,121,84. Expected values are from
        // independent LittleCMS conversions with Display P3 and Rec.2020 profiles.
        foreach (var (code,expected) in new[]{("12/13/6/1",new byte[]{76,117,200,137}),
                                              ("9/14/6/1",new byte[]{91,123,227,137})})
        {
            byte[] pixel=[84,121,189,137];
            Cicp.Parse(code)!.Value.ToSrgb(pixel,default);
            check(pixel.AsSpan().SequenceEqual(expected),"NCLX RGB and alpha "+code);
        }
        foreach (int transfer in new[]{16,18})
        {
            byte[] ramp=new byte[256*4];
            for (int i=0;i<256;i++)ramp.AsSpan(4*i,4).Fill((byte)i);
            new Cicp(9,transfer).ToSrgb(ramp,default);
            bool neutral=true;
            for (int i=1;i<256;i++)
            {
                int n=4*i;
                neutral &= ramp[n]>=ramp[n-4] && Math.Abs(ramp[n]-ramp[n+1])<=1
                    && Math.Abs(ramp[n]-ramp[n+2])<=1 && ramp[n+3]==i;
            }
            check(neutral && ramp[0]==0 && ramp[^4]>245,"HDR to SDR neutral ramp "+transfer);
        }

        // A frozen WIC copy must remain independent after the decoder stream closes.
        var original=System.Windows.Media.Imaging.BitmapSource.Create(2,1,96,96,System.Windows.Media.PixelFormats.Bgra32,null,
            new byte[]{1,2,3,0,4,5,6,255},8);
        var copied=ImageRaster.Copy(original,System.Windows.Media.PixelFormats.Bgra32);
        var probe=new byte[8];
        copied.CopyPixels(probe,8,0);
        check(copied.IsFrozen && probe.AsSpan().SequenceEqual(new byte[]{1,2,3,0,4,5,6,255}),"lossless BGRA and alpha");
        string webp=Path.Combine(folder,"strips.webp");
        using(var img=new MagickImage(new MagickColor("#3973AA"),1500,95)){
            img.Settings.SetDefine(MagickFormat.WebP,"lossless",true);
            img.Write(webp,MagickFormat.WebP);
        }
        var strips=(await ImageRaster.ReadAsync(webp,".webp",default)).Pictures[0].Bitmap;
        foreach(var row in new[]{0,13,94}){
            var color=new byte[4];
            strips.CopyPixels(new System.Windows.Int32Rect(4,row,1,1),color,4,0);
            check(color.AsSpan().SequenceEqual(new byte[]{170,115,57,255}),"WebP strip "+row);
        }
        string path=Path.Combine(folder,"tagged-srgb.tiff");
        using(var source=new MagickImage(new MagickColor("#bd7954"),8,8))
        {
            source.SetProfile(ImageInspection.SrgbProfile());
            source.Write(path,MagickFormat.Tiff);
        }
        var picture=(await ImageRaster.ReadAsync(path,".tiff",default)).Pictures[0];
        byte[] pixels=new byte[8*8*4];
        picture.Bitmap.CopyPixels(pixels,32,0);
        check(picture.Color?.Display=="ICC → sRGB" && Math.Abs(pixels[2]-189)<=1 &&
              Math.Abs(pixels[1]-121)<=1 && Math.Abs(pixels[0]-84)<=1,"embedded sRGB ICC round trip");
    }
}
#endif
