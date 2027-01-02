using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using WinRT;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace ViewEverything.Native;

/// <summary>Runs locally installed Windows OCR recognizers and combines Chinese and Latin text by line.</summary>
public static class OcrReader
{
    private static readonly Regex TimeSeparator = new(@"(?<=\d)\s*[:：]\s*(?=\d)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ChineseDate = new(@"(?<!\d)(\d{4})\s*年\s*(\d(?:\s*\d)?)\s*月\s*(\d(?:\s*\d)?)\s*日",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private sealed record Word(string Text, Rect Bounds);
    private sealed record Line(IReadOnlyList<Word> Words, Rect Bounds)
    {
        internal string Text => JoinWords(Words);
        internal int Han => Words.Sum(word => HanCount(word.Text));
        internal int Latin => Words.Sum(word => LatinCount(word.Text));
    }

    private sealed record Recognition(string Language, IReadOnlyList<Line> Lines)
    {
        internal int Han => Lines.Sum(line => line.Han);
        internal int Latin => Lines.Sum(line => line.Latin);
        internal int Total => Lines.Sum(line => line.Text.Count(char.IsLetterOrDigit));
    }

    public static Task<string> ReadAsync(BitmapSource bitmap, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        token.ThrowIfCancellationRequested();

        // Frozen WPF bitmaps can be copied on the worker without touching the UI dispatcher.
        if (!bitmap.IsFrozen)
        {
            bitmap = bitmap.CloneCurrentValue();
            bitmap.Freeze();
        }
        return Task.Run(() => Recognize(bitmap, token), token);
    }

    private static async Task<string> Recognize(BitmapSource source, CancellationToken token)
    {
        var languages = ChooseLanguages(OcrEngine.AvailableRecognizerLanguages);
        if (languages.Count == 0)
            throw new InvalidOperationException("当前 Windows 没有可用的 OCR 语言。可在语言和区域设置中安装文字识别语言包。");

        var prepared = Resize(source, OcrEngine.MaxImageDimension);
        using var bitmap = new SoftwareBitmap(BitmapPixelFormat.Gray8,prepared.PixelWidth,prepared.PixelHeight,BitmapAlphaMode.Ignore);
        WriteLuminance(prepared,bitmap,token);

        var results = new List<Recognition>();
        Exception? failure = null;
        foreach (Language language in languages)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                OcrEngine? engine = OcrEngine.TryCreateFromLanguage(language);
                if (engine is null) continue;
                OcrResult result = await engine.RecognizeAsync(bitmap).AsTask(token).ConfigureAwait(false);
                results.Add(new Recognition(language.LanguageTag, GetLines(result)));
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                failure = error;
            }
        }

        token.ThrowIfCancellationRequested();
        if (results.Count == 0) throw new InvalidOperationException("Windows 无法启动 OCR 文字识别。", failure);
        return Merge(results);
    }

    private static IReadOnlyList<Language> ChooseLanguages(IReadOnlyList<Language> available)
    {
        var selected = new List<Language>();
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string profile in ApplicationLanguages.Languages)
        {
            Add(available.FirstOrDefault(language => language.LanguageTag.Equals(profile, StringComparison.OrdinalIgnoreCase))
                ?? available.FirstOrDefault(language => SameFamily(language.LanguageTag, profile)));
            if (selected.Count >= 3) break;
        }

        // Windows takes one language per OCR engine. Include both scripts when available.
        foreach (string script in new[] { "zh-Hans", "zh-Hant", "en" })
            Add(available.FirstOrDefault(language => HasPrefix(language.LanguageTag, script)));
        Add(available.FirstOrDefault());
        return selected;

        void Add(Language? language)
        {
            if (language is not null && tags.Add(language.LanguageTag)) selected.Add(language);
        }
    }

    private static bool SameFamily(string first, string second)
    {
        int dashA = first.IndexOf('-'), dashB = second.IndexOf('-');
        return first.AsSpan(0, dashA < 0 ? first.Length : dashA)
            .Equals(second.AsSpan(0, dashB < 0 ? second.Length : dashB), StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasPrefix(string language, string prefix)
        => language.Equals(prefix, StringComparison.OrdinalIgnoreCase) || language.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase);

    private static BitmapSource Resize(BitmapSource source, uint platformLimit)
    {
        const double maxPixels = 12_000_000;
        int longest = Math.Max(source.PixelWidth, source.PixelHeight);
        if (longest <= 0) throw new ArgumentException("图像为空。", nameof(source));
        double scale = Math.Min(1, Math.Min(platformLimit / (double)longest,
            Math.Sqrt(maxPixels / ((double)source.PixelWidth * source.PixelHeight))));
        if (scale >= 1) return source;
        var resized = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        resized.Freeze();
        return resized;
    }

    [ComImport,Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMemoryBufferByteAccess
    {
        void GetBuffer(out IntPtr data,out uint capacity);
    }

    private static unsafe void WriteLuminance(BitmapSource source,SoftwareBitmap target,CancellationToken token)
    {
        int width=source.PixelWidth,height=source.PixelHeight;
        using var buffer=target.LockBuffer(BitmapBufferAccessMode.Write);
        using var reference=buffer.CreateReference();
        var plane=buffer.GetPlaneDescription(0);
        reference.As<IMemoryBufferByteAccess>().GetBuffer(out var data,out uint capacity);
        long end=plane.StartIndex+(long)(height-1)*plane.Stride+width;
        if(data==IntPtr.Zero || plane.StartIndex<0 || plane.Stride<width || end>capacity)
            throw new InvalidOperationException("OCR 像素缓冲区无效。");
        var gray=new Span<byte>((void*)data,checked((int)end));
        if(source.Format==PixelFormats.Gray8){
            source.CopyPixels(new Int32Rect(0,0,width,height),data+plane.StartIndex,gray.Length-plane.StartIndex,plane.Stride);
            return;
        }

        // Keep only a bounded band of decoded rows, even for a full-size photo.
        var bgra=source.Format==PixelFormats.Bgra32?source:new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
        int stride=checked(width*4),rows=Math.Max(1,65536/stride);
        byte[] pixels=GC.AllocateUninitializedArray<byte>(rows*stride);
        for(int y=0;y<height;y+=rows){
            token.ThrowIfCancellationRequested();
            int count=Math.Min(rows,height-y);
            bgra.CopyPixels(new Int32Rect(0,y,width,count),pixels,stride,0);
            int at=0;
            for(int line=0;line<count;line++){
                var output=gray.Slice(plane.StartIndex+(y+line)*plane.Stride,width);
                for(int x=0;x<width;x++,at+=4){
                    int brightness=(29*pixels[at]+150*pixels[at+1]+77*pixels[at+2]+128)>>8;
                    output[x]=(byte)(255-(255-brightness)*pixels[at+3]/255);
                }
            }
        }
    }

    private static IReadOnlyList<Line> GetLines(OcrResult result)
    {
        var lines = new List<Line>(result.Lines.Count);
        foreach (OcrLine source in result.Lines)
        {
            var words = new List<Word>(source.Words.Count);
            var bounds = Rect.Empty;
            foreach (OcrWord word in source.Words)
            {
                string text = word.Text.Trim();
                var box = word.BoundingRect;
                if (text.Length == 0 || box.Width <= 0 || box.Height <= 0) continue;
                var rect = new Rect(box.X, box.Y, box.Width, box.Height);
                words.Add(new Word(text, rect));
                bounds.Union(rect);
            }
            if (words.Count > 0) lines.Add(new Line(words, bounds));
        }
        return lines;
    }

    private static string Merge(IReadOnlyList<Recognition> results)
    {
        Recognition? chinese = results.Where(result => HasPrefix(result.Language, "zh"))
            .OrderByDescending(result => result.Han).ThenByDescending(result => result.Total).FirstOrDefault();
        Recognition? english = results.Where(result => HasPrefix(result.Language, "en"))
            .OrderByDescending(result => result.Latin).FirstOrDefault();
        Recognition preferred = chinese is { Han: >= 2 } ? chinese
            : results.OrderByDescending(result => result.Total).First();

        if (english is null || ReferenceEquals(english, preferred))
            return string.Join(Environment.NewLine, preferred.Lines.Select(line => line.Text));

        var combined = new List<Line>();
        var usedEnglish = new HashSet<Line>();
        foreach (Line line in preferred.Lines)
        {
            Line? alternate = english.Lines.Where(candidate => Corresponds(line.Bounds, candidate.Bounds))
                .OrderByDescending(candidate => Overlap(line.Bounds, candidate.Bounds)).FirstOrDefault();
            if (alternate is not null)
            {
                usedEnglish.Add(alternate);
                if (line.Han == 0 && alternate.Latin >= 3
                    && alternate.Latin >= Math.Max(1, line.Latin * 0.9))
                {
                    combined.Add(alternate);
                    continue;
                }
            }
            combined.Add(line);
        }

        if (combined.Count == 0) combined.AddRange(english.Lines);
        else
        {
            foreach (Line added in english.Lines.Where(line => line.Latin >= 4 && !usedEnglish.Contains(line)))
            {
                if (combined.Any(line => Corresponds(line.Bounds, added.Bounds))) continue;
                int index = combined.FindIndex(line => line.Bounds.Top > added.Bounds.Bottom);
                if (index >= 0) combined.Insert(index, added);
                else combined.Add(added);
            }
        }
        return string.Join(Environment.NewLine, combined.Select(line => line.Text));
    }

    private static bool Corresponds(Rect first, Rect second)
    {
        Rect intersection = Rect.Intersect(first, second);
        return !intersection.IsEmpty && intersection.Height >= 0.52 * Math.Min(first.Height, second.Height)
            && intersection.Width >= 0.34 * Math.Min(first.Width, second.Width);
    }

    private static double Overlap(Rect first, Rect second)
    {
        Rect intersection = Rect.Intersect(first, second);
        return intersection.IsEmpty ? 0 : intersection.Height * intersection.Width;
    }

    private static string JoinWords(IReadOnlyList<Word> words)
    {
        var result = new StringBuilder();
        Word? previous = null;
        foreach (Word word in words)
        {
            if (previous is not null && !JoinWithoutSpace(previous, word)) result.Append(' ');
            result.Append(word.Text);
            previous = word;
        }
        string value = TimeSeparator.Replace(result.ToString(), ":");
        return ChineseDate.Replace(value, match => match.Groups[1].Value + "年"
            + string.Concat(match.Groups[2].Value.Where(char.IsDigit)) + "月"
            + string.Concat(match.Groups[3].Value.Where(char.IsDigit)) + "日");
    }

    private static bool JoinWithoutSpace(Word previous, Word next)
    {
        char before = previous.Text[^1], after = next.Text[0];
        if (IsHan(before) && IsHan(after) || "、。！？；：，）》」』】％".Contains(after) || "（《「『【".Contains(before))
            return true;

        double gap = next.Bounds.Left - previous.Bounds.Right;
        double height = Math.Min(previous.Bounds.Height, next.Bounds.Height);
        // OCR occasionally overlaps adjacent digit boxes. Preserve larger word gaps.
        // A solitary “1” has more side bearing than other digits.
        bool narrow = previous.Text == "1" || next.Text == "1";
        bool closeDigits = gap >= -.24 * height && gap < (narrow ? .37 : .26) * height;
        return closeDigits && (char.IsAsciiDigit(before) && (char.IsAsciiDigit(after) || IsHan(after))
            || IsHan(before) && char.IsAsciiDigit(after));
    }

    private static int HanCount(string text) => text.Count(IsHan);
    private static int LatinCount(string text) => text.Count(c => char.IsAsciiLetterOrDigit(c) || c is >= '\u00C0' and <= '\u024F');
    private static bool IsHan(char c) => c is >= '\u3400' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF';
}
