using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ViewEverything.Native;

internal sealed class MediaSubtitles
{
    private readonly record struct Cue(double Start, double End, string Text);
    private static readonly Regex Tags = new("<[^<>]{1,128}>", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Blocks = new("\n[ \t]*\n+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly Cue[] cues;
    private readonly double[] maxEnds;

    private MediaSubtitles(Cue[] cues)
    {
        this.cues = cues;
        maxEnds = new double[cues.Length];
        double end = 0;
        for (int i = 0; i < cues.Length; i++)
        {
            end = Math.Max(end, cues[i].End);
            maxEnds[i] = end;
        }
    }

    internal static async Task<MediaSubtitles> Read(string path, CancellationToken token)
    {
        const int subtitleSizeLimit = 8 * 1024 * 1024;
        if (new FileInfo(path).Length > subtitleSizeLimit) throw new IOException("字幕文件超过 8 MB。");
        string input = (await File.ReadAllTextAsync(path, token).ConfigureAwait(false))
            .Replace("\r\n", "\n").Replace('\r', '\n');
        var cues = new List<Cue>();
        foreach (string block in Blocks.Split(input))
        {
            token.ThrowIfCancellationRequested();
            string[] lines = block.Split('\n', StringSplitOptions.TrimEntries);
            if (lines.Length < 2 || lines[0].StartsWith("NOTE", StringComparison.Ordinal)) continue;
            int index = Array.FindIndex(lines, static line => line.Contains("-->", StringComparison.Ordinal));
            if (index < 0 || index + 1 >= lines.Length) continue;
            string[] times = lines[index].Split("-->", StringSplitOptions.TrimEntries);
            string end = times[1].Split(' ', '\t')[0];
            if (TrySeconds(times[0], out double start) && TrySeconds(end, out double finish) && finish > start)
            {
                string text = WebUtility.HtmlDecode(Tags.Replace(string.Join('\n', lines.Skip(index + 1)), "")).Trim();
                if (!string.IsNullOrWhiteSpace(text)) cues.Add(new Cue(start, finish, text));
            }
        }

        if (cues.Count == 0) throw new IOException("没有找到有效的 SRT 或 WebVTT 字幕。");
        return new MediaSubtitles(cues.OrderBy(cue => cue.Start).ToArray());
    }

    internal string At(double position)
    {
        int left = 0, right = cues.Length;
        while (left < right)
        {
            int middle = (left + right) / 2;
            if (cues[middle].Start <= position) left = middle + 1;
            else right = middle;
        }

        string result = "";
        for (int i = left - 1; i >= 0 && maxEnds[i] > position; i--)
        {
            if (cues[i].End > position)
                result = result.Length == 0 ? cues[i].Text : cues[i].Text + "\n" + result;
        }
        return result;
    }

    internal static bool TrySeconds(string input, out double seconds)
    {
        seconds = 0;
        input = input.Trim();
        if (input.Length == 0) return false;
        if (!input.Contains(':'))
            return double.TryParse(input, NumberStyles.Float, CultureInfo.CurrentCulture, out seconds) && double.IsFinite(seconds) && seconds >= 0
                || double.TryParse(input.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) && double.IsFinite(seconds) && seconds >= 0;

        string[] segments = input.Split(':');
        if (segments.Length is < 2 or > 3) return false;
        for (int i = 0; i < segments.Length; i++)
        {
            bool fractional = i == segments.Length - 1;
            if (!double.TryParse(segments[i].Trim().Replace(',', '.'),
                    fractional ? NumberStyles.AllowDecimalPoint : NumberStyles.None,
                    CultureInfo.InvariantCulture, out double component)
                || (i > 0 && component >= 60))
                return false;
            seconds = 60 * seconds + component;
        }
        return double.IsFinite(seconds) && seconds >= 0;
    }
}
