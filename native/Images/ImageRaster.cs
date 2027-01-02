using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;
using ImageMagick;
using SharpVectors.Converters;
using SharpVectors.Renderers.Wpf;

namespace ViewEverything.Native;

internal static class ImageRaster
{
    internal const int MaxDimension = 24_000;
    private const long MaxPixels = 80_000_000;
    private const long MaxDocumentPixels = 120_000_000;
    private const int MaxFrames = 240;

    internal sealed record Picture(BitmapSource Bitmap, TimeSpan Delay, PhotoColor? Color = null, BitmapSource? Fit = null);
    internal sealed record Loaded(IReadOnlyList<Picture> Pictures, bool Animated, bool Limited);
    internal sealed record ExportFormat(string Name, string Extension);
    internal readonly record struct Adjustment(double Exposure, double Contrast, double Saturation,
        double Warmth, double Gamma, bool AutoLevels);

    internal static readonly ExportFormat[] ExportFormats =
    [
        new("PNG 图像", ".png"),
        new("JPEG 图像", ".jpg"),
        new("WebP 图像", ".webp"),
        new("TIFF 图像", ".tiff"),
        new("BMP 图像", ".bmp"),
        new("GIF 图像", ".gif"),
        new("AVIF 图像", ".avif")
    ];

    private static readonly Dictionary<string, MagickFormat> ExtraFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        [".webp"] = MagickFormat.WebP,
        [".avif"] = MagickFormat.Avif,
        [".psd"] = MagickFormat.Psd,
        [".tga"] = MagickFormat.Tga,
        [".jxl"] = MagickFormat.Jxl,
        [".jp2"] = MagickFormat.Jp2,
        [".j2k"] = MagickFormat.J2k,
        [".pnm"] = MagickFormat.Pnm,
        [".pgm"] = MagickFormat.Pgm,
        [".ppm"] = MagickFormat.Ppm,
        [".pbm"] = MagickFormat.Pbm,
        [".dds"] = MagickFormat.Dds,
        [".gif"] = MagickFormat.Gif
    };

    // LibRaw and HEVC may retain large native buffers until the current frame finishes.
    private static readonly SemaphoreSlim PhotoDecode = new(1, 1);

    internal static async Task<Loaded> ReadAsync(string path, string extension, CancellationToken cancellation)
    {
        bool photo = PhotoFormats.Contains(extension) || extension == ".avif";
        if (photo)
            await PhotoDecode.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Read(path, extension, cancellation), cancellation).ConfigureAwait(false);
        }
        finally
        {
            if (photo)
                PhotoDecode.Release();
        }
    }

    private static Loaded Read(string path, string extension, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();

        bool photo = PhotoFormats.Contains(extension);
        if (photo || extension is ".avif" or ".gif" or ".webp")
        {
            try
            {
                // WIC can mistake a TIFF-based camera file for its embedded thumbnail.
                return ReadMagick(path, photo ? PhotoFormats.Decoder(extension) : ExtraFormats[extension], cancellation);
            }
            catch (Exception error) when (error is MagickException or DllNotFoundException)
            {
                cancellation.ThrowIfCancellationRequested();
                return ReadWic(path, cancellation);
            }
        }

        if (extension.Equals(".svg", StringComparison.OrdinalIgnoreCase))
            return ReadSvg(path, cancellation);

        try
        {
            return ReadWic(path, cancellation);
        }
        catch (Exception error) when (error is NotSupportedException or FileFormatException)
        {
            if (!ExtraFormats.TryGetValue(extension, out var format))
                throw;
            return ReadMagick(path, format, cancellation);
        }
    }

    private static Loaded ReadWic(string path, CancellationToken cancellation)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        // DisplayColor applies the profile explicitly. WPF would otherwise apply it twice.
        var decoder = BitmapDecoder.Create(file, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        // Retain the encoded source for full-resolution edits, export, OCR and 1:1 zoom.
        // At fit zoom only the screen-sized decode is uploaded to the compositor.
        if(decoder is JpegBitmapDecoder or PngBitmapDecoder && file.Length<=32*1024*1024 && decoder.Frames.Count==1){
            var first=decoder.Frames[0];
            long area=ValidateSize(first.PixelWidth,first.PixelHeight);
            if(area>6_000_000 && file.Length<area*2 && GetOrientation(first)<=1 && CanScaleDirectly(first)){
                file.Position=0;
                byte[] bytes=GC.AllocateUninitializedArray<byte>((int)file.Length);
                file.ReadExactly(bytes);
                cancellation.ThrowIfCancellationRequested();
                var source=BitmapDecoder.Create(new MemoryStream(bytes,false),BitmapCreateOptions.PreservePixelFormat|
                    BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None).Frames[0];
                var full=DisplayColor(source,out var profile,true);
                var fit=new BitmapImage();
                fit.BeginInit();
                fit.StreamSource=new MemoryStream(bytes,false);
                fit.CacheOption=BitmapCacheOption.OnLoad;
                fit.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
                if(first.PixelWidth>=first.PixelHeight)fit.DecodePixelWidth=2048;
                else fit.DecodePixelHeight=2048;
                fit.EndInit();
                cancellation.ThrowIfCancellationRequested();
                return new Loaded([new Picture(full,TimeSpan.FromMilliseconds(100),profile,Frozen(fit))],false,false);
            }
        }
        // A compressed TIFF can expand to hundreds of MiB. Keep an immutable copy
        // of the encoded data when it is much smaller than all decoded pages.
        // The first pages are warmed here; the rest stay WIC-backed until drawn.
        bool deferred=decoder is TiffBitmapDecoder && decoder.Frames.Count>3 &&
            file.Length<=32*1024*1024 && decoder.Frames.Take(MaxFrames).Sum(f=>Math.Min(MaxPixels,(long)f.PixelWidth*f.PixelHeight))>Math.Max(8_000_000,file.Length);
        if(deferred){
            file.Position=0;
            var encoded=GC.AllocateUninitializedArray<byte>((int)file.Length);
            file.ReadExactly(encoded);
            cancellation.ThrowIfCancellationRequested();
            decoder=new TiffBitmapDecoder(new MemoryStream(encoded,false),
                BitmapCreateOptions.PreservePixelFormat|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
        }
        var pictures = new List<Picture>();
        long pixels = 0;
        foreach (var frame in decoder.Frames)
        {
            cancellation.ThrowIfCancellationRequested();
            long framePixels = ValidateSize(frame.PixelWidth, frame.PixelHeight);
            if (pictures.Count >= MaxFrames || pixels + framePixels > MaxDocumentPixels)
                break;

            var bitmap = DisplayColor(frame, out var color,deferred && pictures.Count>=2);
            bitmap = Orientation(bitmap, GetOrientation(frame));
            pictures.Add(new Picture(bitmap, TimeSpan.FromMilliseconds(100), color));
            pixels += framePixels;
        }

        if (pictures.Count == 0)
            throw new InvalidDataException("图像中没有可显示的帧。");

        return new Loaded(pictures, false, pictures.Count < decoder.Frames.Count);
    }

    private static Loaded ReadMagick(string path, MagickFormat format, CancellationToken cancellation)
    {
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var settings = new MagickReadSettings { Format = format };
        bool animated = format is MagickFormat.Gif or MagickFormat.WebP;
        if (!animated)
            settings.FrameCount = 1;

        var info = MagickImageInfo.ReadCollection(source, settings).Take(MaxFrames + 1).ToArray();
        if (info.Length == 0)
            throw new InvalidDataException("图像中没有可显示的帧。");

        long pixels = 0;
        int count = 0;
        long canvas = ValidateSize((int)info[0].Width, (int)info[0].Height);
        foreach (var frame in info.Take(MaxFrames))
        {
            var area = ValidateSize((int)frame.Width, (int)frame.Height);
            pixels += animated ? Math.Max(area, canvas) : area;
            if (pixels > MaxDocumentPixels)
                break;
            count++;
        }

        if (count == 0)
            throw new InvalidDataException("图像尺寸过大。");

        cancellation.ThrowIfCancellationRequested();
        source.Position = 0;
        settings.FrameCount = (uint)count;
        using var sequence = new MagickImageCollection(source, settings);
        if (animated && sequence.Count > 1)
            sequence.Coalesce();

        var pictures = new List<Picture>();
        foreach (var image in sequence)
        {
            cancellation.ThrowIfCancellationRequested();
            ValidateSize((int)image.Width, (int)image.Height);
            image.AutoOrient();
            var color = PhotoColor.Prepare(image, out var transform);
            int duration = Math.Clamp((int)image.AnimationDelay * 10, 25, 10_000);
            cancellation.ThrowIfCancellationRequested();
            using var pixelData = image.GetPixelsUnsafe();
            int width=(int)image.Width,height=(int)image.Height,stride=width*4;
            var bitmap=new WriteableBitmap(width,height,96,96,PixelFormats.Bgra32,null);
            // Translate bounded strips directly into the destination, including alpha.
            // The native decoder and a second full-size managed copy used to overlap.
            int rows=Math.Max(1,80_000/stride);
            bitmap.Lock();
            try{
                for(int y=0;y<height;y+=rows){
                    cancellation.ThrowIfCancellationRequested();
                    int take=Math.Min(rows,height-y);
                    var strip=pixelData.ToByteArray(0,y,(uint)width,(uint)take,PixelMapping.BGRA);
                    if(strip==null || strip.Length!=stride*take)throw new InvalidDataException("无法读取图像像素。");
                    transform?.ToSrgb(strip,cancellation);
                    System.Runtime.InteropServices.Marshal.Copy(strip,0,bitmap.BackBuffer+y*bitmap.BackBufferStride,strip.Length);
                }
                bitmap.AddDirtyRect(new Int32Rect(0,0,width,height));
            }finally{bitmap.Unlock();}
            pictures.Add(new Picture(Frozen(bitmap), TimeSpan.FromMilliseconds(duration), color));
        }

        if (pictures.Count == 0)
            throw new InvalidDataException("图像中没有可显示的帧。");

        return new Loaded(pictures, animated && pictures.Count > 1, count < info.Length);
    }

    private static Loaded ReadSvg(string path, CancellationToken cancellation)
    {
        using var file = File.OpenRead(path);
        using var reader = XmlReader.Create(file, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            MaxCharactersInDocument = 16_000_000
        });
        var document = XDocument.Load(reader);
        var root = document.Root;
        if (root is null || root.Name.LocalName != "svg")
            throw new InvalidDataException("无效的 SVG 图像。");

        cancellation.ThrowIfCancellationRequested();
        foreach (var instruction in document.DescendantNodes().OfType<XProcessingInstruction>().ToArray())
            instruction.Remove();

        foreach (var element in root.Descendants().ToArray())
        {
            if (element.Name.LocalName is "script" or "foreignObject" or "image" or "feImage")
                element.Remove();
            else if (element.Name.LocalName == "style" && !LocalStyle(element.Value))
                element.Remove();
        }

        foreach (var element in root.DescendantsAndSelf())
        foreach (var attribute in element.Attributes().ToArray())
        {
            if (attribute.IsNamespaceDeclaration)
                continue;

            string name = attribute.Name.LocalName;
            if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) || name == "base" ||
                (name is "href" or "src" && !attribute.Value.TrimStart().StartsWith('#')) ||
                !LocalStyle(attribute.Value))
            {
                attribute.Remove();
            }
        }

        var viewbox = ((string?)root.Attribute("viewBox") ?? "").Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries);
        double naturalWidth = viewbox.Length == 4 ? SvgLength(viewbox[2], 0) : 0;
        double naturalHeight = viewbox.Length == 4 ? SvgLength(viewbox[3], 0) : 0;
        double viewportWidth = SvgLength((string?)root.Attribute("width"), naturalWidth > 0 ? naturalWidth : 300);
        double viewportHeight = SvgLength((string?)root.Attribute("height"), naturalHeight > 0 ? naturalHeight : 150);
        if (viewportWidth > MaxDimension || viewportHeight > MaxDimension)
            throw new InvalidDataException("图像尺寸超出支持范围。");
        int width = (int)Math.Ceiling(viewportWidth);
        int height = (int)Math.Ceiling(viewportHeight);
        ValidateSize(width, height);

        using var cleaned = new MemoryStream();
        document.Save(cleaned);
        cleaned.Position = 0;
        using var converter = new FileSvgReader(new WpfDrawingSettings { IncludeRuntime = false });
        var drawing = converter.Read(cleaned) ?? throw new InvalidDataException("SVG 图像无法渲染。");
        cancellation.ThrowIfCancellationRequested();
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushClip(new RectangleGeometry(new Rect(0, 0, viewportWidth, viewportHeight)));
            context.DrawDrawing(drawing);
            context.Pop();
        }
        var bitmap = Copy(Render(visual, width, height), PixelFormats.Bgra32);
        return new Loaded([new Picture(bitmap, TimeSpan.FromMilliseconds(100))], false, false);
    }

    private static double SvgLength(string? text, double fallback)
    {
        var match = Regex.Match(text?.Trim() ?? "", @"^([+]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?)(px|cm|mm|in|pt|pc)?$");
        if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double size) ||
            !double.IsFinite(size) || size <= 0)
        {
            return fallback;
        }

        return size * (match.Groups[2].Value switch
        {
            "cm" => 96 / 2.54, "mm" => 96 / 25.4, "in" => 96,
            "pt" => 96 / 72.0, "pc" => 16, _ => 1
        });
    }

    private static bool LocalStyle(string value)
    {
        if (value.Contains("@", StringComparison.Ordinal) || value.Contains('\\'))
            return false;
        return Regex.Replace(value, "url\\(\\s*['\"]?#[^()'\"\\s]+['\"]?\\s*\\)", "",
            RegexOptions.IgnoreCase).IndexOf("url", StringComparison.OrdinalIgnoreCase) < 0;
    }

    private static bool CanScaleDirectly(BitmapFrame frame)
    {
        try{return frame.ColorContexts is not {Count:>0} && frame.Format!=PixelFormats.Cmyk32;}
        catch(Exception e) when(e is not OutOfMemoryException){return false;}
    }

    internal static Size? HeaderSize(string path,string format)
    {
        if(format is not (".jpg" or ".png" or ".gif" or ".bmp" or ".tiff" or ".ico"))return null;
        try{
            using var input=File.OpenRead(path);
            var frame=BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None).Frames[0];
            return GetOrientation(frame) is >=5 and <=8 ? new Size(frame.PixelHeight,frame.PixelWidth) : new Size(frame.PixelWidth,frame.PixelHeight);
        }catch(Exception e) when(e is not OutOfMemoryException){return null;}
    }

    private static int GetOrientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata data)
            {
                foreach (string key in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
                {
                    if (data.ContainsQuery(key))
                        return Convert.ToInt32(data.GetQuery(key), CultureInfo.InvariantCulture);
                }
            }
        }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException or FormatException)
        {
            // Frames without readable orientation still contain valid pixels.
        }

        return 1;
    }

    private static BitmapSource DisplayColor(BitmapFrame frame, out PhotoColor color,bool deferred)
    {
        color = PhotoColor.Untagged;
        try
        {
            if (frame.ColorContexts is { Count: > 0 } profiles)
            {
                var standard = new ColorContext(PixelFormats.Bgra32);
                var converted = new ColorConvertedBitmap(frame, profiles[0], standard, PixelFormats.Bgra32);
                BitmapSource bitmap = deferred ? Frozen(converted) : Copy(converted,PixelFormats.Bgra32);
                color = PhotoColor.Converted(PhotoColor.ProfileName(profiles[0]));
                return bitmap;
            }
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or FileFormatException
            or InvalidOperationException or IOException or System.Runtime.InteropServices.COMException)
        {
            color = PhotoColor.Invalid;
        }
        if(deferred)return frame.Format==PixelFormats.Bgra32 ? Frozen(frame) :
            Frozen(new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0));
        return Copy(frame, PixelFormats.Bgra32);
    }

    private static BitmapSource Orientation(BitmapSource source, int orientation) => orientation switch
    {
        2 => Transform(source, new ScaleTransform(-1, 1)),
        3 => Transform(source, new RotateTransform(180)),
        4 => Transform(source, new ScaleTransform(1, -1)),
        5 => Transform(source, new MatrixTransform(0, 1, 1, 0, 0, 0)),
        6 => Transform(source, new RotateTransform(90)),
        7 => Transform(source, new MatrixTransform(0, -1, -1, 0, 0, 0)),
        8 => Transform(source, new RotateTransform(-90)),
        _ => source
    };

    internal static long ValidateSize(int width, int height)
    {
        long area = (long)width * height;
        if (width < 1 || height < 1 || width > MaxDimension || height > MaxDimension || area > MaxPixels)
            throw new InvalidDataException("图像尺寸超出支持范围。");
        return area;
    }

    internal static BitmapSource Copy(BitmapSource source, PixelFormat format, double? dpiX = null, double? dpiY = null)
    {
        if (source.Format != format)
            source = new FormatConvertedBitmap(source, format, null, 0);

        // Cache decoded pixels once in WIC without allocating a full managed pixel buffer.
        if(dpiX==null && dpiY==null && source.DpiX>=1 && source.DpiY>=1)
            return Frozen(new CachedBitmap(source,BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad));
        var target=new WriteableBitmap(source.PixelWidth,source.PixelHeight,dpiX??ValidDpi(source.DpiX),
            dpiY??ValidDpi(source.DpiY),format,source.Palette);
        target.Lock();
        try{
            var bounds=new Int32Rect(0,0,source.PixelWidth,source.PixelHeight);
            source.CopyPixels(bounds,target.BackBuffer,checked(target.BackBufferStride*target.PixelHeight),target.BackBufferStride);
            target.AddDirtyRect(bounds);
        }finally{target.Unlock();}
        return Frozen(target);
    }

    private static double ValidDpi(double dpi) => double.IsFinite(dpi) && dpi >= 1 ? dpi : 96;

    internal static BitmapSource Transform(BitmapSource image, Transform transform)
    {
        var result = new TransformedBitmap(image, transform);
        return Copy(result, PixelFormats.Bgra32);
    }

    internal static BitmapSource Crop(BitmapSource image, Rect selection)
    {
        int left = Math.Clamp((int)Math.Floor(selection.Left), 0, image.PixelWidth - 1);
        int top = Math.Clamp((int)Math.Floor(selection.Top), 0, image.PixelHeight - 1);
        int right = Math.Clamp((int)Math.Ceiling(selection.Right), left + 1, image.PixelWidth);
        int bottom = Math.Clamp((int)Math.Ceiling(selection.Bottom), top + 1, image.PixelHeight);
        return Copy(new CroppedBitmap(image, new Int32Rect(left, top, right - left, bottom - top)), PixelFormats.Bgra32);
    }

    internal static BitmapSource Resize(BitmapSource source, int width, int height, double dpi)
    {
        ValidateSize(width, height);
        if (width == source.PixelWidth && height == source.PixelHeight)
            return Copy(source, PixelFormats.Bgra32, dpi, dpi);

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var context = visual.RenderOpen())
            context.DrawImage(source, new Rect(0, 0, width, height));
        return Copy(Render(visual, width, height), PixelFormats.Bgra32, dpi, dpi);
    }

    internal static BitmapSource Render(DrawingVisual visual, int width, int height)
    {
        ValidateSize(width, height);
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        return Frozen(target);
    }

    internal static BitmapSource Adjust(BitmapSource original, Adjustment settings, CancellationToken cancellation)
    {
        var source = original.Format == PixelFormats.Bgra32 ? original : new FormatConvertedBitmap(original, PixelFormats.Bgra32, null, 0);
        int stride = source.PixelWidth * 4;
        byte[] pixels = new byte[checked(stride * source.PixelHeight)];
        source.CopyPixels(pixels, stride, 0);

        var (black, white) = settings.AutoLevels ? Levels(pixels) : (0, 255);
        double expose = Math.Pow(2, settings.Exposure);
        double contrast = Math.Pow(2, settings.Contrast);
        double saturate = 1 + settings.Saturation;
        double warm = settings.Warmth * 36;
        double gamma = Math.Pow(2, -settings.Gamma);
        double[] lookup = new double[256];
        for (int i = 0; i < lookup.Length; i++)
        {
            double value = Math.Clamp((i - black) / (double)(white - black), 0, 1);
            value = Math.Clamp((value * expose - 0.5) * contrast + 0.5, 0, 1);
            lookup[i] = Math.Pow(value, gamma) * 255;
        }

        for (int row = 0; row < source.PixelHeight; row++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int i = row * stride; i < (row + 1) * stride; i += 4)
            {
                if (pixels[i + 3] == 0)
                    continue;

                double blue = lookup[pixels[i]];
                double green = lookup[pixels[i + 1]];
                double red = lookup[pixels[i + 2]];
                double luma = .2126 * red + .7152 * green + .0722 * blue;
                pixels[i] = Channel(luma + (blue - luma) * saturate - warm);
                pixels[i + 1] = Channel(luma + (green - luma) * saturate);
                pixels[i + 2] = Channel(luma + (red - luma) * saturate + warm);
            }
        }

        return Frozen(BitmapSource.Create(source.PixelWidth, source.PixelHeight, ValidDpi(source.DpiX),
            ValidDpi(source.DpiY), PixelFormats.Bgra32, null, pixels, stride));
    }

    private static (int Black, int White) Levels(byte[] pixels)
    {
        Span<int> bins = stackalloc int[256];
        int count = 0;
        int step = Math.Max(1, pixels.Length / 4 / 250_000) * 4;
        for (int i = 0; i < pixels.Length; i += step)
        {
            if (pixels[i + 3] < 16)
                continue;
            int light = (pixels[i] * 19 + pixels[i + 1] * 183 + pixels[i + 2] * 54) >> 8;
            bins[light]++;
            count++;
        }

        int limit = count / 100;
        int black = 0, white = 255, sum = 0;
        while (black < 255 && (sum += bins[black]) <= limit)
            black++;
        sum = 0;
        while (white > 0 && (sum += bins[white]) <= limit)
            white--;
        return white - black > 10 ? (black, white) : (0, 255);
    }

    private static byte Channel(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);

    internal static void Export(BitmapSource bitmap, string file, string extension, bool overwrite)
    {
        WriteExport(file, overwrite, stream =>
        {
            if (extension is ".webp" or ".avif")
            {
                using var png = new MemoryStream();
                Encode(new PngBitmapEncoder(), bitmap, png);
                png.Position = 0;
                using var image = new MagickImage(png, MagickFormat.Png);
                image.Quality = 92;
                image.Write(stream, extension == ".webp" ? MagickFormat.WebP : MagickFormat.Avif);
            }
            else
            {
                BitmapEncoder encoder = extension switch
                {
                    ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = 92 },
                    ".tif" or ".tiff" => new TiffBitmapEncoder { Compression = TiffCompressOption.Zip },
                    ".bmp" => new BmpBitmapEncoder(),
                    ".gif" => new GifBitmapEncoder(),
                    _ => new PngBitmapEncoder()
                };
                Encode(encoder, bitmap, stream);
            }
        });
    }

    internal static void ExportTiff(IReadOnlyList<BitmapSource> pages, string file, bool overwrite)
    {
        WriteExport(file, overwrite, stream =>
        {
            var encoder = new TiffBitmapEncoder { Compression = TiffCompressOption.Zip };
            foreach (var page in pages)
                encoder.Frames.Add(BitmapFrame.Create(page, null, null, null));
            encoder.Save(stream);
        });
    }

    private static void WriteExport(string file, bool overwrite, Action<Stream> write)
    {
        string directory = Path.GetDirectoryName(file)!;
        string work = Path.Combine(directory, $".ViewEverything-{Guid.NewGuid():N}.tmp");
        bool written = false;
        try
        {
            using (var stream = new FileStream(work, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                written = true;
                write(stream);
            }
            File.Move(work, file, overwrite);
            written = false;
        }
        finally
        {
            if (written)
                File.Delete(work);
        }
    }

    private static void Encode(BitmapEncoder encoder, BitmapSource bitmap, Stream stream)
    {
        encoder.Frames.Add(BitmapFrame.Create(bitmap, null, null, null));
        encoder.Save(stream);
    }

    internal static T Frozen<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }
}
