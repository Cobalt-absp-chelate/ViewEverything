[CmdletBinding()]
param([switch]$SkipInstall,[switch]$Offline,[switch]$Install)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$dotnet = 'dotnet'
if (-not (dotnet --list-sdks | Select-String '^10\.')) {
    $dotnet = Join-Path $env:LOCALAPPDATA 'ViewEverything-SDK\dotnet.exe'
    if (-not (Test-Path -LiteralPath $dotnet)) { throw '需要 .NET 10 SDK' }
}
if (-not $SkipInstall) {
    npm ci --no-fund --no-audit
    if ($LASTEXITCODE) { throw 'npm ci failed' }
}
npm run build
if ($LASTEXITCODE) { throw 'Web build failed' }
if (-not $Offline) {
    & $dotnet restore --locked-mode
    if ($LASTEXITCODE) { throw 'Restore failed' }
}
$stage = Join-Path $PSScriptRoot 'obj\package'
if (Test-Path -LiteralPath $stage) {
    if ((Resolve-Path -LiteralPath $stage).Path -ne [IO.Path]::GetFullPath($stage)) { throw 'Unexpected output path' }
    Remove-Item -LiteralPath $stage -Recurse -Force
}
& $dotnet publish -c Release --no-restore -o $stage -p:DebugType=None -p:PublishDocumentationFile=false
if ($LASTEXITCODE) { throw 'Publish failed' }
Get-ChildItem -LiteralPath $stage -Filter '*.xml' | Remove-Item
$notices = Join-Path $stage 'dist\third-party-licenses'
$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget\packages' }
$wv = (Get-Content packages.lock.json -Raw | ConvertFrom-Json).dependencies.'net10.0-windows7.0'.'Microsoft.Web.WebView2'.resolved
foreach ($file in 'LICENSE.txt','NOTICE.txt') {
    Copy-Item -LiteralPath (Join-Path $nuget "microsoft.web.webview2\$wv\$file") -Destination (Join-Path $notices "WebView2-$file")
}
foreach ($set in 'standard_fonts','cmaps','wasm') {
    Get-ChildItem -Path "node_modules\pdfjs-dist\$set\LICENSE*" | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $notices "pdfjs-$set-$($_.Name).txt")
    }
}
Copy-Item -LiteralPath 'node_modules\xlsx\LICENSE' -Destination (Join-Path $notices 'SheetJS.txt')
New-Item -ItemType Directory -Force release | Out-Null
$zip = Join-Path $PSScriptRoot 'release\ViewEverything.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($stage, "$stage.zip.tmp", [IO.Compression.CompressionLevel]::Optimal, $false)
Move-Item -LiteralPath "$stage.zip.tmp" -Destination $zip -Force
if ($Install) {
    $dest = Join-Path $env:LOCALAPPDATA 'Programs\ViewEverything'
    if (Get-Process ViewEverything -ErrorAction SilentlyContinue) { throw '请先从托盘退出 ViewEverything' }
    if ((Test-Path -LiteralPath $dest) -and -not (Test-Path -LiteralPath "$dest\ViewEverything.runtimeconfig.json")) { throw '目标文件夹包含其他内容' }
    New-Item -ItemType Directory -Force $dest | Out-Null
    if (Test-Path -LiteralPath "$dest\dist\assets") {
        Get-ChildItem -LiteralPath "$dest\dist\assets" -File | Where-Object { -not (Test-Path -LiteralPath "$stage\dist\assets\$($_.Name)") } | Remove-Item
    }
    Copy-Item -Path "$stage\*" -Destination $dest -Recurse -Force
    Write-Output "$dest\ViewEverything.exe"
}
Write-Output $zip
