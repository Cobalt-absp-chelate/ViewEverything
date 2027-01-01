#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$SourceArchive,
    [switch]$Offline
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$cache = Join-Path $env:LOCALAPPDATA 'ViewEverything-Tools\FFmpeg-8.1.4'
$tag = 'autobuild-2026-12-31-12-43'
$build = 'ffmpeg-n8.1.4-54-gc9f829d653-win64-lgpl-shared-8.1'
$revision = 'c9f829d6537c35a5754b54464cc884e3ad4b69ac'
$recipes = 'f9657781b2b015692f7de1cbb54cb5a8301eb323'
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$licenses = Join-Path $destination 'licenses'
[IO.Directory]::CreateDirectory($cache) | Out-Null
[IO.Directory]::CreateDirectory($licenses) | Out-Null

function Get-VerifiedMediaFile([string]$Name, [string]$Url, [string]$Sha256) {
    $file = Join-Path $cache $Name
    if ((Test-Path -LiteralPath $file -PathType Leaf) -and (Get-FileHash -LiteralPath $file).Hash -eq $Sha256) {
        return $file
    }
    if ($Offline) { throw "Missing or corrupt cached file: $file" }
    $temporary = $file + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        Invoke-WebRequest -Uri $Url -OutFile $temporary -MaximumRetryCount 2 -TimeoutSec 300
        if ((Get-FileHash -LiteralPath $temporary).Hash -ne $Sha256) { throw "Unexpected SHA-256: $Name" }
        [IO.File]::Move($temporary, $file, $true)
    } finally {
        if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
    }
    return $file
}

$archive = Get-VerifiedMediaFile "$build.zip" "https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/$tag/$build.zip" 'A861DE492CA5D21878357DACE93E3D7392E4F08E89277CD5A7DB07589914DCE8'
$gpl = Get-VerifiedMediaFile 'COPYING.GPLv3' "https://raw.githubusercontent.com/FFmpeg/FFmpeg/$revision/COPYING.GPLv3" '8CEB4B9EE5ADEDDE47B31E975C1D90C73AD27B6B165A1DCD80C7C545EB65B903'

$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    foreach ($name in 'avcodec-62.dll','avdevice-62.dll','avfilter-11.dll','avformat-62.dll','avutil-60.dll','swresample-6.dll','swscale-9.dll','ffmpeg.exe','ffprobe.exe') {
        $entry = $zip.GetEntry("$build/bin/$name")
        if (!$entry) { throw "Missing FFmpeg component: $name" }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $destination $name), $true)
    }
    [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("$build/LICENSE.txt"), (Join-Path $licenses 'COPYING.LGPLv3'), $true)
} finally { $zip.Dispose() }
Copy-Item -LiteralPath $gpl -Destination $licenses -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'MediaRuntime.md') -Destination $licenses -Force

$ffmpeg = Join-Path $destination 'ffmpeg.exe'
$ffprobe = Join-Path $destination 'ffprobe.exe'
$banner = & $ffmpeg -version 2>$null
if ($LASTEXITCODE -or $banner[0] -notlike 'ffmpeg version n8.1.4-54-gc9f829d653-*' -or
    $banner -match '--enable-(gpl|nonfree)\b' -or !($banner -match '--enable-shared\b')) { throw 'Unexpected FFmpeg configuration.' }
$probe = & $ffprobe -version 2>$null
if ($LASTEXITCODE -or $probe[0] -notlike 'ffprobe version n8.1.4-54-gc9f829d653-*') { throw 'Unexpected ffprobe build.' }
$banner | Set-Content -LiteralPath (Join-Path $licenses 'FFmpeg-build.txt') -Encoding utf8
foreach ($test in @(
    @{Option='-filters'; Names='zscale','tonemap'},
    @{Option='-decoders'; Names='hevc','h264','av1','libdav1d','vp9','aac'},
    @{Option='-encoders'; Names='libopenh264','aac'}
)) {
    $features = & $ffmpeg -hide_banner $test.Option 2>$null
    if ($LASTEXITCODE) { throw "FFmpeg query failed: $($test.Option)" }
    foreach ($name in $test.Names) {
        if (!($features -match "^\s*\S+\s+$name\s")) { throw "Missing FFmpeg feature: $name" }
    }
}
if ($SourceArchive) {
    $source = Get-VerifiedMediaFile 'source-1231.tar.gz' "https://codeload.github.com/FFmpeg/FFmpeg/tar.gz/$revision" '2E476B1B2322C98F0AED6B3115C57812E776719C53D2F8B590BB461A0F0747DE'
    $scripts = Get-VerifiedMediaFile 'build-scripts-1231.tar.gz' "https://codeload.github.com/FFmpeg-Builds/FFmpeg-Builds/tar.gz/$recipes" '0E78FD048D7018CC352FA817CDB02C82EEAA39AB58017F89C91E7D352F6AF289'
    $target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SourceArchive)
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
    $temporary = $target + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $zip = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($data in @(
                @($source, "FFmpeg-$revision.tar.gz"),
                @($scripts, "FFmpeg-Builds-$recipes.tar.gz"),
                @((Join-Path $licenses 'FFmpeg-build.txt'), 'FFmpeg-build.txt'),
                @((Join-Path $licenses 'MediaRuntime.md'), 'README.md'),
                @((Join-Path $licenses 'COPYING.LGPLv3'), 'COPYING.LGPLv3'),
                @($gpl, 'COPYING.GPLv3')
            )) {
                $entry = $zip.CreateEntry($data[1], [IO.Compression.CompressionLevel]::NoCompression)
                $entry.LastWriteTime = [DateTimeOffset]'2026-12-31T12:43:00+00:00'
                $inputStream = [IO.File]::OpenRead($data[0])
                try {
                    $outputStream = $entry.Open()
                    try { $inputStream.CopyTo($outputStream) } finally { $outputStream.Dispose() }
                } finally { $inputStream.Dispose() }
            }
        } finally { $zip.Dispose() }
        [IO.File]::Move($temporary, $target, $true)
    } finally {
        if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
    }
    Write-Output $target
}
Write-Output $ffmpeg
