param([switch]$Install,[switch]$Offline)
$ErrorActionPreference='Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'ViewEverything.csproj'
$dotnet = 'dotnet'
if (-not (dotnet --list-sdks | Select-String '^10\.')) {
    $dotnet = Join-Path $env:LOCALAPPDATA 'ViewEverything-SDK\dotnet.exe'
    if (!(Test-Path -LiteralPath $dotnet)) { throw '构建需要 .NET 10 SDK' }
}
$restore = @('restore', $project, '--locked-mode','-p:SelfContained=true')
if ($Offline) { $restore += @('--source', $root, '-p:NuGetAudit=false') }
& $dotnet @restore
if ($LASTEXITCODE) { throw 'NuGet restore failed' }
$stage = Join-Path $root 'obj\native-package'
if (Test-Path -LiteralPath $stage) {
    $existing = Get-Item -LiteralPath $stage
    if ($existing.LinkType -or $existing.Parent.LinkType -or $existing.FullName -ne $stage) { throw 'Unexpected publish location' }
    Remove-Item -LiteralPath $stage -Recurse -Force
}
& $dotnet publish $project -c Release --self-contained true --no-restore -o $stage -p:DebugType=None -p:PublishDocumentationFile=false -warnaserror
if ($LASTEXITCODE) { throw 'Publish failed' }
$notice = Join-Path $stage 'licenses'
$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget\packages' }
$files = @{
    'AssimpNetter.txt'='assimpnetter\6.0.5\License.txt'
    'Magick.NET-NOTICE.txt'='magick.net-q8-x64\15.1.2\Notice.txt'
    'SharpVectors.txt'='sharpvectors\1.8.6\lib\License.txt'
    'Microsoft.Extensions.Logging.Abstractions.txt'='microsoft.extensions.logging.abstractions\8.0.3\LICENSE.TXT'
    'Microsoft.Extensions.DependencyInjection.Abstractions.txt'='microsoft.extensions.dependencyinjection.abstractions\8.0.2\LICENSE.TXT'
}
foreach ($item in $files.GetEnumerator()) {
    Copy-Item -LiteralPath (Join-Path $nuget $item.Value) -Destination (Join-Path $notice $item.Key)
}
foreach ($file in 'ViewEverything.exe','7z.dll','K4os.Compression.LZ4.Streams.dll','NAudio.WinMM.dll','licenses\7-Zip-LICENSE.txt','licenses\NAudio.txt','coreclr.dll','hostfxr.dll','PresentationFramework.dll','pdfium.dll','assimp.dll','Magick.Native-Q8-x64.dll','licenses\PDFium-162.0.8230-notices.zip','licenses\PDFsharp-6.2.4-LICENSE.txt','licenses\LiquidGlass.txt','licenses\OpenMcdf.txt','licenses\SharpCompress.txt') {
    if (!(Test-Path -LiteralPath (Join-Path $stage $file))) { throw "Missing $file" }
}
if ((Get-ChildItem -LiteralPath $stage -Recurse -Filter '*WebView2*') -or
    (Select-String -LiteralPath "$stage\ViewEverything.deps.json" -Pattern 'WebView2')) { throw 'Browser runtime found' }
$release = Join-Path $root 'release'
New-Item -ItemType Directory -Force $release | Out-Null
& "$root\..\packaging\MediaRuntime.ps1" -Destination "$stage\media" -SourceArchive "$release\FFmpeg-8.1.4-Source.zip" -Offline:$Offline
$zip = Join-Path $release 'ViewEverything-Portable-x64.zip'
$tmp = $zip + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
try {
    [IO.Compression.ZipFile]::CreateFromDirectory($stage,$tmp,[IO.Compression.CompressionLevel]::Optimal,$false)
    [IO.File]::Move($tmp,$zip,$true)
} finally { if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp } }
if ($Install) {
    $dest = Join-Path $env:LOCALAPPDATA 'Programs\ViewEverything'
    $exe = Join-Path $dest 'ViewEverything.exe'
    if (Get-Process ViewEverything -ErrorAction SilentlyContinue | Where-Object Path -eq $exe) { throw '请先从托盘退出 ViewEverything' }
    if (Test-Path -LiteralPath $dest) {
        $base = Get-Item -LiteralPath $dest
        if ($base.LinkType -or !(Test-Path -LiteralPath "$dest\ViewEverything.runtimeconfig.json")) { throw '目标目录不属于 ViewEverything' }
    }
    New-Item -ItemType Directory -Force $dest | Out-Null
    Copy-Item -Path "$stage\*" -Destination $dest -Recurse -Force
    Write-Output $exe
}
Write-Output $zip
