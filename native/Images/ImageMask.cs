using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ViewEverything.Native;

internal static class ImageMask
{
    private const int WorkingSide = 1050;

    internal static BitmapSource Remove(BitmapSource source, Point? sample, bool global, int tolerance,
        double feather, CancellationToken cancellation)
    {
        var image = source.Format == PixelFormats.Bgra32 ? source : ImageRaster.Copy(source, PixelFormats.Bgra32);
        int width = image.PixelWidth, height = image.PixelHeight;
        int stride = width * 4;
        var pixels = new byte[checked(stride * height)];
        image.CopyPixels(pixels, stride, 0);
        int step = Math.Max(1, (Math.Max(width, height) + WorkingSide - 1) / WorkingSide);
        int maskWidth = (width + step - 1) / step, maskHeight = (height + step - 1) / step;
        var mask = new byte[maskWidth * maskHeight];
        var reduced = new Sample[mask.Length];
        for (int y = 0; y < maskHeight; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 0; x < maskWidth; x++)
                reduced[y * maskWidth + x] = Read(pixels, Math.Min(height - 1, y * step + step / 2) * stride +
                    Math.Min(width - 1, x * step + step / 2) * 4);
        }

        int selected = -1;
        Sample[] palette;
        if (sample is { } seed)
        {
            int x = Math.Clamp((int)seed.X, 0, width - 1), y = Math.Clamp((int)seed.Y, 0, height - 1);
            selected = y / step * maskWidth + x / step;
            palette = [Read(pixels, y * stride + x * 4)];
            reduced[selected] = palette[0];
        }
        else
        {
            palette = EdgePalette(reduced, maskWidth, maskHeight);
        }

        if (palette.Length == 0)
            return source;

        int limit = tolerance * tolerance * 3;
        if (global)
        {
            for (int index = 0; index < reduced.Length; index++)
            {
                if (Distance(reduced[index], palette) <= limit)
                    mask[index] = 255;
            }
        }
        else
        {
            var pending = new Queue<int>();
            if (selected >= 0)
            {
                Mark(selected, limit);
            }
            else
            {
                foreach (int edge in Outer(maskWidth, maskHeight))
                    Mark(edge, (int)(limit * .67));
            }
            int iterations = 0;
            while (pending.TryDequeue(out int index))
            {
                if ((iterations++ & 0x1ffff) == 0)
                    cancellation.ThrowIfCancellationRequested();
                int c = index % maskWidth, r = index / maskWidth;
                if (c > 0) Mark(index - 1, limit);
                if (c < maskWidth - 1) Mark(index + 1, limit);
                if (r > 0) Mark(index - maskWidth, limit);
                if (r < maskHeight - 1) Mark(index + maskWidth, limit);
            }

            void Mark(int index, int threshold)
            {
                if (mask[index] == 0 && Distance(reduced[index], palette) <= threshold)
                {
                    mask[index] = 255;
                    pending.Enqueue(index);
                }
            }
        }

        var output = new byte[mask.Length];
        for (int y = 0; y < maskHeight; y++)
        for (int x = 0; x < maskWidth; x++)
        {
            int i = y * maskWidth + x;
            int sum = 0, neighbors = 0;
            for (int row = Math.Max(0, y - 1); row <= Math.Min(maskHeight - 1, y + 1); row++)
            for (int column = Math.Max(0, x - 1); column <= Math.Min(maskWidth - 1, x + 1); column++)
            {
                sum += mask[row * maskWidth + column];
                neighbors++;
            }
            output[i] = (byte)Math.Round(mask[i] * (1 - feather) + (sum / (double)neighbors) * feather);
        }

        bool changed = false;
        for (int y = 0; y < height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            double scaledY = Math.Max(0, (y - step / 2.0) / step);
            int row = Math.Min(maskHeight - 1, (int)scaledY), nextRow = Math.Min(maskHeight - 1, row + 1);
            double fracY = scaledY - row;
            for (int x = 0; x < width; x++)
            {
                double scaledX = Math.Max(0, (x - step / 2.0) / step);
                int column = Math.Min(maskWidth - 1, (int)scaledX), nextColumn = Math.Min(maskWidth - 1, column + 1);
                double fracX = scaledX - column;
                int index = y * stride + x * 4;
                var color = Read(pixels, index);
                if (color.A == 0)
                    continue;
                double top = Blend(output[row * maskWidth + column], output[row * maskWidth + nextColumn], fracX);
                double bottom = Blend(output[nextRow * maskWidth + column], output[nextRow * maskWidth + nextColumn], fracX);
                double probability = Blend(top, bottom, fracY) / 255;
                if (probability < .002)
                    continue;
                // Re-evaluate boundary colors at full resolution to avoid cutting into dissimilar foreground detail.
                if (probability < .995)
                {
                    double proximity = Math.Clamp(1.7 - Distance(color, palette) / (double)Math.Max(1, limit), 0, 1);
                    probability *= proximity;
                }
                byte alpha = (byte)Math.Clamp(Math.Round(color.A * (1 - probability)), 0, 255);
                changed |= alpha != color.A;
                if (alpha == 0)
                    pixels[index] = pixels[index + 1] = pixels[index + 2] = 0;
                pixels[index + 3] = alpha;
            }
        }

        return !changed ? source : ImageRaster.Frozen(BitmapSource.Create(width, height, image.DpiX, image.DpiY,
            PixelFormats.Bgra32, null, pixels, stride));
    }

    private static Sample[] EdgePalette(Sample[] image, int width, int height)
    {
        var colors = new Dictionary<int, (int Count, int R, int G, int B)>();
        int borderCount = 0;
        foreach (int edge in Outer(width, height))
        {
            var color = image[edge];
            if (color.A < 20)
                continue;
            borderCount++;
            int key = (color.R >> 5) * 64 + (color.G >> 5) * 8 + (color.B >> 5);
            var count = colors.GetValueOrDefault(key);
            colors[key] = (count.Count + 1, count.R + color.R, count.G + color.G, count.B + color.B);
        }
        return colors.Values.OrderByDescending(value => value.Count).Take(5)
            .Where(value => value.Count >= Math.Max(1, borderCount * .035))
            .Select(value => new Sample(value.R / value.Count, value.G / value.Count, value.B / value.Count, 255))
            .ToArray();
    }

    private static IEnumerable<int> Outer(int width, int height)
    {
        for (int x = 0; x < width; x++)
        {
            yield return x;
            if (height > 1)
                yield return (height - 1) * width + x;
        }
        for (int y = 1; y + 1 < height; y++)
        {
            yield return y * width;
            if (width > 1)
                yield return y * width + width - 1;
        }
    }

    private static int Distance(Sample color, Sample[] palette)
    {
        if (color.A < 16)
            return 0;
        int nearest = int.MaxValue;
        foreach (var candidate in palette)
        {
            if (candidate.A < 16)
                continue;
            int r = color.R - candidate.R, g = color.G - candidate.G, b = color.B - candidate.B;
            int squared = (r * r * 2 + g * g * 4 + b * b) * 3 / 7;
            nearest = Math.Min(nearest, squared);
        }
        return nearest;
    }

    private static double Blend(double left, double right, double progress) => left + (right - left) * progress;
    private static Sample Read(byte[] bytes, int index) => new(bytes[index + 2], bytes[index + 1], bytes[index], bytes[index + 3]);
    private readonly record struct Sample(int R, int G, int B, int A);
}
