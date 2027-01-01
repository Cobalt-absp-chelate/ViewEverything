using System;
using System.Collections.Generic;
using ImageMagick;

namespace ViewEverything.Native;

internal static class PhotoFormats
{
    internal static readonly string[] Extensions =
    [
        ".heic", ".heif", ".hif",
        ".raw", ".dng", ".cr2", ".cr3", ".crw", ".nef", ".nrw", ".arw", ".srf", ".sr2",
        ".raf", ".rw2", ".orf", ".pef", ".srw", ".rwl", ".iiq", ".3fr", ".fff", ".x3f",
        ".dcr", ".kdc", ".erf", ".mef", ".mos", ".mrw"
    ];

    private static readonly HashSet<string> Known = new(Extensions, StringComparer.OrdinalIgnoreCase);

    internal static bool Contains(string extension) => Known.Contains(extension);

    // ImageMagick's DNG coder dispatches to LibRaw using the camera file header.
    internal static MagickFormat Decoder(string extension) =>
        extension.ToLowerInvariant() is ".heic" or ".heif" or ".hif" ? MagickFormat.Heic : MagickFormat.Dng;
}
