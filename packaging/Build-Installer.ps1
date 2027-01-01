[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Source,

    [Parameter(Mandatory)]
    [string] $Output,

    [ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?$')]
    [string] $Version = '1.3.1',

    [string] $Compiler = $env:INNO_SETUP_COMPILER,

    [string] $ChineseMessages = $env:INNO_SETUP_CHINESE_MESSAGES
)

$ErrorActionPreference = 'Stop'

if (![IO.Path]::IsPathFullyQualified($Source) -or ![IO.Path]::IsPathFullyQualified($Output)) {
    throw 'Source and Output must be absolute filesystem paths.'
}

$sourcePath = (Resolve-Path -LiteralPath $Source).ProviderPath
$outputPath = [IO.Path]::GetFullPath($Output)
if (!(Test-Path -LiteralPath $sourcePath -PathType Container)) {
    throw 'Source must be a published application directory.'
}

$sourcePrefix = $sourcePath.TrimEnd('\', '/') + '\'
if ($outputPath.TrimEnd('\', '/').Equals($sourcePath.TrimEnd('\', '/'), [StringComparison]::OrdinalIgnoreCase) -or
    $outputPath.StartsWith($sourcePrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Output must be outside Source so the installer does not package its own files.'
}

if ($Version.Split('.') | Where-Object { [double]$_ -gt 65535 }) {
    throw 'Each version component must be between 0 and 65535.'
}

$appExe = Join-Path $sourcePath 'ViewEverything.exe'
if (!(Test-Path -LiteralPath $appExe -PathType Leaf)) {
    throw ('Published ViewEverything.exe was not found in ' + $sourcePath)
}

$reader = [IO.BinaryReader]::new([IO.File]::OpenRead($appExe))
try {
    if ($reader.BaseStream.Length -lt 64 -or $reader.ReadUInt16() -ne 0x5a4d) {
        throw 'ViewEverything.exe is not a Windows executable.'
    }

    $reader.BaseStream.Position = 60
    $header = $reader.ReadInt32()
    if ($header -lt 64 -or $header -gt $reader.BaseStream.Length - 6) {
        throw 'ViewEverything.exe has an invalid PE header.'
    }

    $reader.BaseStream.Position = $header
    if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) {
        throw 'ViewEverything.exe must be an x64 Windows executable.'
    }
}
finally {
    $reader.Dispose()
}

if (!$Compiler) {
    $fromPath = Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue
    $candidates = @(
        $fromPath.Source
        foreach ($base in @(
                (Join-Path $env:LOCALAPPDATA 'Programs'),
                [Environment]::GetEnvironmentVariable('ProgramFiles(x86)'),
                $env:ProgramFiles
            )) {
            if ($base) {
                Join-Path $base 'Inno Setup 6\ISCC.exe'
                Join-Path $base 'Inno Setup 7\ISCC.exe'
            }
        }
    )
    $Compiler = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
}

if (!$Compiler -or !(Test-Path -LiteralPath $Compiler -PathType Leaf)) {
    throw 'Install Inno Setup 6.7 or later or pass the absolute path to ISCC.exe via -Compiler.'
}

$isi = (Resolve-Path -LiteralPath $Compiler).ProviderPath
if (!$ChineseMessages) {
    $ChineseMessages = @(
        (Join-Path $PSScriptRoot 'ChineseSimplified.isl'),
        (Join-Path (Split-Path -Parent $isi) 'Languages\ChineseSimplified.isl')
    ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}

$argsForCompiler = @("/DPublishDir=$sourcePath", "/DAppVersion=$Version", "/O$outputPath", '/Q')
if ($ChineseMessages) {
    $languagePath = (Resolve-Path -LiteralPath $ChineseMessages).ProviderPath
    $argsForCompiler += "/DChineseMessages=$languagePath"
}

New-Item -ItemType Directory -Force -Path $outputPath | Out-Null
& $isi @argsForCompiler (Join-Path $PSScriptRoot 'ViewEverything.iss')
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compilation failed with exit code $LASTEXITCODE."
}

$installer = Join-Path $outputPath 'ViewEverything-Setup-x64.exe'
if (!(Test-Path -LiteralPath $installer -PathType Leaf)) {
    throw 'The compiler did not produce ViewEverything-Setup-x64.exe.'
}
Get-Item -LiteralPath $installer
