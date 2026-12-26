param([string]$Fixtures)
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
if (Get-Process ViewEverything -ErrorAction SilentlyContinue) { throw '请先从托盘退出 ViewEverything' }
$dotnet='dotnet'
if (-not (dotnet --list-sdks | Select-String '^10\.')) { $dotnet="$env:LOCALAPPDATA\ViewEverything-SDK\dotnet.exe" }
$work=Join-Path $env:TEMP ('ViewEverything-test-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path "$work\fixtures" | Out-Null
if ($Fixtures) {
    Get-ChildItem -LiteralPath $Fixtures -File | Copy-Item -Destination "$work\fixtures"
} else {
    Set-Content -LiteralPath "$work\fixtures\01.md" -Value '# ViewEverything' -Encoding utf8
    Set-Content -LiteralPath "$work\fixtures\02.json" -Value '{"number":123}' -Encoding utf8
    Set-Content -LiteralPath "$work\fixtures\03.txt" -Value ('测试分段读取1234' * 500000) -Encoding utf8
    Copy-Item -LiteralPath public/folio.svg -Destination "$work\fixtures\04.svg"
    Compress-Archive -LiteralPath "$work\fixtures\01.md" -DestinationPath "$work\fixtures\05.zip"
}
try {
    $env:VIEW_TEST=$work
    & $dotnet build -c Debug --no-restore -o "$work\app"
    if ($LASTEXITCODE) { throw '调试版构建失败' }
    $process=Start-Process -FilePath "$work\app\ViewEverything.exe" -WindowStyle Hidden -PassThru
    if (-not $process.WaitForExit(120000)) {throw '查看器测试超时'}
    $log=Get-Content -LiteralPath "$work\result.txt" -Raw
    foreach ($marker in 'ready=True','dirty=True','roundtrip=True','dismissed=True','done') {
        if (-not $log.Contains($marker)) { throw "缺少测试结果 $marker" }
    }
    if(-not $Fixtures -and ($log -notmatch 'peek "01.md"' -or $log -notmatch 'step "02.json"' -or $log -match 'Failed to fetch|无法读取|无法解码')) {throw '查看或预览切换失败'}
    Write-Output '查看器与导出测试通过'
} finally {
    Remove-Item Env:VIEW_TEST -ErrorAction SilentlyContinue
    Write-Output $work
}
