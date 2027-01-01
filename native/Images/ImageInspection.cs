using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;

namespace ViewEverything.Native;

internal static class ImageInspection
{
    internal static (string Label, string Value)[] Metadata(string path, string detectedExtension)
    {
        var result = new List<(string Label, string Value)>();
        try
        {
            string extension = detectedExtension.TrimStart('.').ToUpperInvariant();
            result.Add(("格式", extension.Length > 0 ? extension : "图像"));
            result.Add(("文件大小", $"{new FileInfo(path).Length:N0} 字节"));
            using var file = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnDemand);
            var frame = decoder.Frames.FirstOrDefault();
            if (frame is null)
                return result.ToArray();

            result.Add(("原始色深", $"{frame.Format.BitsPerPixel} 位/像素"));
            var profiles = frame.ColorContexts;
            if (profiles?.Count > 0)
            {
                string label = "嵌入的色彩配置文件";
                try
                {
                    using var raw = profiles[0].OpenProfileStream();
                    if (raw is not null)
                    {
                        var profile = new ColorProfile(raw);
                        if (!string.IsNullOrWhiteSpace(profile.Description))
                            label = profile.Description;
                    }
                }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException or MagickException)
                {
                }
                result.Add(("色彩配置", label));
            }
            if (frame.Metadata is not BitmapMetadata data)
                return result.ToArray();

            Add("相机品牌", Query(data, "ifd", 271));
            Add("相机型号", Query(data, "ifd", 272));
            Add("镜头", Query(data, "exif", 42036));
            Add("拍摄时间", Query(data, "exif", 36867) ?? Query(data, "ifd", 306));
            Add("软件", Query(data, "ifd", 305));
            Add("曝光", Rational(Query(data, "exif", 33434)) is double exposure
                ? (exposure > 0 && exposure < 1 ? $"1/{Math.Round(1 / exposure):0} 秒" : $"{exposure:0.###} 秒") : null);
            Add("光圈", Rational(Query(data, "exif", 33437)) is double aperture ? $"f/{aperture:0.##}" : null);
            Add("ISO", Query(data, "exif", 34855));
            Add("焦距", Rational(Query(data, "exif", 37386)) is double length ? $"{length:0.##} mm" : null);
            double? latitude = Coordinate(Query(data, "gps", 2), Query(data, "gps", 1)?.ToString());
            double? longitude = Coordinate(Query(data, "gps", 4), Query(data, "gps", 3)?.ToString());
            if (latitude is not null && longitude is not null)
                Add("拍摄坐标", string.Create(CultureInfo.InvariantCulture, $"{latitude:F6}, {longitude:F6}"));
            if (Rational(Query(data, "gps", 6)) is double altitude)
            {
                var reference = Query(data, "gps", 5);
                if (reference is byte b && b == 1)
                    altitude = -altitude;
                Add("海拔", $"{altitude:0.##} 米");
            }
        }
        catch (Exception error) when (error is IOException or NotSupportedException or InvalidOperationException or ArgumentException
            or FileFormatException or System.Runtime.InteropServices.COMException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
        return result.ToArray();

        void Add(string title, object? value)
        {
            string? displayed = value switch
            {
                Array array => string.Join(", ", array.Cast<object>()),
                _ => Convert.ToString(value, CultureInfo.CurrentCulture)
            };
            displayed = displayed?.Trim().TrimEnd('\0');
            if (!string.IsNullOrWhiteSpace(displayed))
                result.Add((title, displayed));
        }
    }

    private static object? Query(BitmapMetadata data, string section, int id)
    {
        string[] roots = section == "ifd" ? ["/app1/ifd", "/ifd"] :
            [$"/app1/ifd/{section}", $"/ifd/{section}", $"/{section}"];
        foreach (var root in roots)
        {
            try
            {
                var value = data.GetQuery($"{root}/{{ushort={id}}}");
                if (value is not null)
                    return value;
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or InvalidOperationException)
            {
            }
        }
        return null;
    }

    private static double? Coordinate(object? encoded, string? direction)
    {
        if (encoded is not ulong[] { Length: >= 3 } data || direction is null)
            return null;
        double? degrees = Rational(data[0]), minutes = Rational(data[1]), seconds = Rational(data[2]);
        double? absolute = degrees + minutes / 60 + seconds / 3600;
        return direction.Trim().TrimEnd('\0').ToUpperInvariant() switch
        {
            "S" or "W" => -absolute,
            "N" or "E" => absolute,
            _ => null
        };
    }

    private static double? Rational(object? value) => value is ulong encoded && encoded >> 32 > 0
        ? (encoded & uint.MaxValue) / (double)(encoded >> 32) : null;

    internal static BitmapSource SoftProof(BitmapSource source, string path)
    {
        var file = new FileInfo(path);
        if (file.Length is < 128 or > 20 * 1024 * 1024)
            throw new InvalidDataException("无效的 ICC 色彩配置文件。");
        var target = new ColorProfile(path);
        var srgb = SrgbProfile();
        using var input = new MemoryStream();
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(source));
        png.Save(input);
        input.Position = 0;
        using var image = new MagickImage(input, MagickFormat.Png);
        if (!image.TransformColorSpace(srgb, target) || !image.TransformColorSpace(target, srgb))
            throw new InvalidDataException("色彩配置不支持图像转换。");
        using var output = new MemoryStream(image.ToByteArray(MagickFormat.Png32), writable: false);
        return ImageRaster.Copy(BitmapFrame.Create(output, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad), PixelFormats.Bgra32);
    }

    internal static ColorProfile SrgbProfile() => new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "System32", "spool", "drivers", "color", "sRGB Color Space Profile.icm"));
}
