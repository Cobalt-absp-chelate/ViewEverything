param([switch]$Install)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$d='dotnet'
if(-not (dotnet --list-sdks|Select-String '^10\.')){$d=Join-Path $env:LOCALAPPDATA 'ViewEverything-SDK\dotnet.exe'}
& $d restore --locked-mode
if($LASTEXITCODE){throw 'NuGet restore failed'}
$stage=Join-Path $PSScriptRoot 'obj\native-package'
if(Test-Path -LiteralPath $stage){Remove-Item -LiteralPath $stage -Recurse -Force}
& $d publish -c Release --no-restore -o $stage -p:DebugType=None -p:PublishDocumentationFile=false
if($LASTEXITCODE){throw 'Publish failed'}
$notice=Join-Path $stage 'licenses';New-Item -ItemType Directory -Force $notice|Out-Null
$files=@{
  'AssimpNetter.txt'=Join-Path $HOME '.nuget\packages\assimpnetter\6.0.5\License.txt'
  'Magick.NET.txt'=Join-Path $HOME '.nuget\packages\magick.net-q8-x64\15.1.2\Notice.txt'
  'SharpVectors.txt'=Join-Path $HOME '.nuget\packages\sharpvectors\1.8.6\lib\License.txt'
  'PDFsharp.txt'=Join-Path $HOME '.nuget\packages\pdfsharp\6.2.4\LICENSE.txt'
}
foreach($p in $files.GetEnumerator()){if(Test-Path -LiteralPath $p.Value){Copy-Item -LiteralPath $p.Value -Destination (Join-Path $notice $p.Key)}}
if(!(Test-Path -LiteralPath (Join-Path $stage 'licenses\PDFium-162.0.8230-notices.zip'))){throw 'PDFium notices missing'}
New-Item -ItemType Directory -Force (Join-Path $PSScriptRoot 'release')|Out-Null
$zip=Join-Path $PSScriptRoot 'release\ViewEverything-native.zip'
if(Test-Path -LiteralPath $zip){Remove-Item -LiteralPath $zip}
[IO.Compression.ZipFile]::CreateFromDirectory($stage,$zip,[IO.Compression.CompressionLevel]::Optimal,$false)
if($Install){
  $dest=Join-Path $env:LOCALAPPDATA 'Programs\ViewEverythingNative'
  if((Test-Path -LiteralPath $dest)-and !(Test-Path -LiteralPath (Join-Path $dest 'ViewEverything.runtimeconfig.json'))){throw 'Target contains another app'}
  New-Item -ItemType Directory -Force $dest|Out-Null
  Copy-Item -Path "$stage\*" -Destination $dest -Recurse -Force
  Write-Output (Join-Path $dest 'ViewEverything.exe')
}
Write-Output $zip
