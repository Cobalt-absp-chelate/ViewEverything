using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Media;
using ImageMagick;

namespace ViewEverything.Native;

// Pixels handed to WPF and the editor always use the SDR sRGB canvas.
internal sealed record PhotoColor(string Source, string Display)
{
    internal static readonly PhotoColor Untagged = new("未标记", "按 sRGB 显示");
    internal static readonly PhotoColor Invalid = new("无效 ICC", "按 sRGB 显示");
    internal static PhotoColor Converted(string profile) => new(profile, "ICC → sRGB");

    internal static string ProfileName(ColorContext context)
    {
        try
        {
            using var input = context.OpenProfileStream();
            if (input is not null && input.Length is >=132 and <=4 * 1024 * 1024)
            {
                var bytes = new byte[(int)input.Length];
                input.ReadExactly(bytes);
                return ProfileName(bytes);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException
            or ArgumentException or System.Runtime.InteropServices.COMException) { }
        return "ICC";
    }

    // ICC v2 stores a 'desc' string, v4 uses a localized 'mluc' table.
    internal static string ProfileName(ReadOnlySpan<byte> icc)
    {
        static uint UInt(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);
        if (icc.Length < 132) return "ICC";
        int count = (int)Math.Min(UInt(icc[128..]), (icc.Length - 132) / 12);
        for (int i = 0; i < count; i++)
        {
            var entry = icc[(132 + i * 12)..];
            if (!entry.StartsWith("desc"u8)) continue;
            uint offset = UInt(entry[4..]), length = UInt(entry[8..]);
            if (length < 12 || offset > icc.Length - (long)length) break;
            var data = icc.Slice((int)offset, (int)length);
            string name;
            if (data.StartsWith("desc"u8))
            {
                name = Encoding.ASCII.GetString(data.Slice(12, (int)Math.Min(UInt(data[8..]), Math.Min(256, data.Length - 12))));
            }
            else if (data.Length >= 28 && data.StartsWith("mluc"u8))
            {
                uint bytes = UInt(data[20..]), start = UInt(data[24..]);
                if (start > data.Length - (long)bytes) break;
                name = Encoding.BigEndianUnicode.GetString(data.Slice((int)start, (int)Math.Min(bytes, 512)));
            }
            else break;
            name = name.TrimEnd('\0').Trim();
            return name switch
            {
                "sP3" or "uP3" => "Display P3", "A98C" => "Adobe RGB (1998)",
                "ROMM" => "ProPhoto RGB", "2020" => "BT.2020", "" => "ICC", _ => name
            };
        }
        return "ICC";
    }

    internal static PhotoColor Prepare(IMagickImage<byte> image, out Cicp? transform)
    {
        transform = null;
        PhotoColor? info = null;
        try
        {
            if (image.GetColorProfile() is {} profile)
            {
                string name = ProfileName(profile.ToByteArray());
                if (image.TransformColorSpace(ImageInspection.SrgbProfile()))
                    return Converted(name);
                info = Invalid;
            }
        }
        catch (Exception ex) when (ex is MagickException or IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            info = Invalid;
        }
        if (image.ColorSpace == ColorSpace.CMYK)
        {
            image.ColorSpace = ColorSpace.sRGB;
            return new("CMYK", "CMYK → sRGB");
        }
        if (image.GetAttribute("heic:cicp") is {} value && Cicp.Parse(value) is {} code)
        {
            if (code.Supported)
            {
                if (code is not { Primaries: 1, Transfer: 13 }) transform = code;
                return new(code.Name, code.Hdr ? "色调映射 → sRGB · SDR" : "NCLX → sRGB");
            }
            return new(code.Name, "按 sRGB 显示");
        }
        return info ?? Untagged;
    }
}

// H.273 colour primaries and transfers. libheif has already converted YCbCr
// into RGB using the matrix and range; apply transfer and primaries only once.
internal readonly record struct Cicp(int Primaries, int Transfer)
{
    internal bool Hdr => Transfer is 16 or 18;
    internal bool Supported => Primaries is 1 or 9 or 12 && Transfer is 1 or 4 or 5 or 6 or 8 or 13 or 14 or 15 or 16 or 18;
    internal string Name => (Primaries switch
    {
        1 => Transfer == 13 ? "sRGB" : "BT.709", 9 => "BT.2020", 12 => "Display P3", _ => $"CICP {Primaries}"
    }) + (Transfer switch { 16 => " · PQ", 18 => " · HLG", 8 => " · 线性", _ => "" });

    internal static Cicp? Parse(string value)
    {
        var parts = value.Split('/');
        if (parts.Length < 2 || !int.TryParse(parts[0], out int p) || !int.TryParse(parts[1], out int t) || p == 2)
            return null;
        return new Cicp(p,t);
    }

    static readonly byte[] Encode = OutputTable();
    static byte[] OutputTable()
    {
        var table = new byte[16385];
        for (int k = 0; k < table.Length; k++)
        {
            double x = k / 16384d;
            table[k] = (byte)Math.Round(255 * (x <= .0031308 ? 12.92*x : 1.055*Math.Pow(x,1/2.4)-.055));
        }
        return table;
    }
    static byte Srgb(float x) => Encode[(int)(Math.Clamp(x,0f,1f)*16384 + .5f)];

    // Matrix coefficients use the D65 reference white from CSS Color 4.
    internal void ToSrgb(byte[] bgra, CancellationToken token)
    {
        if (!Supported || this is {Primaries:1,Transfer:13})return;
        Span<float> linear = stackalloc float[256];
        for (int i=0; i<256; i++) linear[i]=(float)Decode(i/255d);
        bool hdr=Hdr;
        for (int i=0;i<bgra.Length;i+=4)
        {
            if ((i & 0x3ffff)==0)token.ThrowIfCancellationRequested();
            float b=linear[bgra[i]],g=linear[bgra[i+1]],r=linear[bgra[i+2]];
            (float red,float green,float blue)=Primaries switch
            {
                12 => (1.2249402f*r-.2249402f*g, -.04205695f*r+1.04205695f*g, -.01963755f*r-.07863605f*g+1.0982736f*b),
                9 => (1.660491f*r-.587641f*g-.072850f*b, -.124550f*r+1.132900f*g-.008350f*b, -.018151f*r-.100579f*g+1.118730f*b),
                _ => (r,g,b)
            };
            if (hdr)
            {
                // Use a smooth shoulder above mid-grey, preserving hue and neutral greys.
                float y=Math.Max(0,.2126f*red+.7152f*green+.0722f*blue);
                float gain=Transfer==18 ? 1000f/203*MathF.Pow(y,.2f) : 1;
                y*=gain;
                if (y>.5f)gain*=(1-.25f/y)/y;
                red*=gain;green*=gain;blue*=gain;
            }
            bgra[i]=Srgb(blue);bgra[i+1]=Srgb(green);bgra[i+2]=Srgb(red);
        }
    }

    double Decode(double value)
    {
        if (Transfer==16)
        {
            double p=Math.Pow(value,32d/2523);
            return 10000d/203 * Math.Pow(Math.Max(0,p-3424d/4096)/(2413d/128-2392d/128*p),16384d/2610);
        }
        return Transfer switch
        {
            18 => value<=.5 ? value*value/3 : (Math.Exp((value-.55991073)/.17883277)+.28466892)/12,
            13 => value<=.04045 ? value/12.92 : Math.Pow((value+.055)/1.055,2.4),
            8 => value,
            4 => Math.Pow(value,2.2),
            5 => Math.Pow(value,2.8),
            _ => value<.08145 ? value/4.5 : Math.Pow((value+.0992968268)/1.0992968268,1/.45)
        };
    }
}
