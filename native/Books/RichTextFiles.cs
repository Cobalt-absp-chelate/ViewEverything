using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Media.Imaging;

namespace ViewEverything.Native;

internal static class RichTextFiles
{
    internal const int TextLimit = 16 * 1024 * 1024;
    private static readonly Regex Charset = new(
        """(?:encoding|charset)\s*=\s*["']?([A-Za-z0-9_.-]+)""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && (bytes[0] == 255 && bytes[1] == 254 || bytes[0] == 254 && bytes[1] == 255)
            || bytes.Length >= 3 && bytes[0] == 239 && bytes[1] == 187 && bytes[2] == 191
            || bytes.Length >= 4 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 254 && bytes[3] == 255)
        {
            using var reader = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string header = Encoding.ASCII.GetString(bytes, 0, Math.Min(2500, bytes.Length));
        if (Charset.Match(header) is { Success: true } match)
        {
            try { return Encoding.GetEncoding(match.Groups[1].Value).GetString(bytes); }
            catch (ArgumentException) { }
        }
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(54936).GetString(bytes); }
    }

    internal static Dictionary<string, BitmapSource> HtmlImages(string documentPath, MarkupNode tree, CancellationToken token)
    {
        const int ImageLimit = 8 * 1024 * 1024;
        var images = new Dictionary<string, BitmapSource>(StringComparer.Ordinal);
        int total = 0;
        string folder = Path.GetDirectoryName(Path.GetFullPath(documentPath))!;
        foreach (string reference in tree.Descendants().Select(NativeMarkup.ImageReference).OfType<string>().Distinct().Take(32))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                byte[]? bytes = reference.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
                    ? DecodeInlineImage(reference)
                    : FindLocalImage(folder, reference);
                if (bytes is null) continue;
                if ((total += bytes.Length) > TextLimit) break;
                images[reference] = NativeMarkup.DecodeImage(bytes);
            }
            catch (Exception error) when (error is IOException or NotSupportedException or ArgumentException or FormatException
                or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        }
        return images;

        static byte[]? DecodeInlineImage(string uri)
        {
            if (uri.Length > ImageLimit) return null;
            int comma = uri.IndexOf(',');
            if (comma < 19 || !uri[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                || uri[11..(comma - 7)].ToLowerInvariant() is not ("png" or "jpeg" or "gif" or "bmp" or "webp"))
                return null;
            return Convert.FromBase64String(uri[(comma + 1)..]);
        }

        static byte[]? FindLocalImage(string folder, string reference)
        {
            if (BookPackage.Resolve("", reference) is not string relative || relative.Length > 1000
                || Path.GetExtension(relative).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp"))
                return null;

            string candidate = folder;
            foreach (string part in relative.Split('/'))
            {
                if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.EndsWith('.') || part.EndsWith(' ')) return null;
                candidate = Path.Combine(candidate, part);
                if ((File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0) return null;
            }

            using var stream = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is < 1 or > ImageLimit) return null;
            byte[] bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
    }
}
