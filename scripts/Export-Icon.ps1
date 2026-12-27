#requires -Version 7.2
# Renders src/OhMyLockScreen.ArkSpine/icon.png (256x256 transparent PNG) from icon.svg.
$ErrorActionPreference = 'Stop'

$source = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../src/OhMyLockScreen.ArkSpine/icon.svg'))
$destination = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../src/OhMyLockScreen.ArkSpine/icon.png'))

if (!(Test-Path -LiteralPath $source)) {
    throw "未找到矢量源文件：$source"
}

$edgeCandidates = @(
    (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft/Edge/Application/msedge.exe'),
    (Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Microsoft/Edge/Application/msedge.exe')
)
$edge = $edgeCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (!$edge) {
    $cmd = Get-Command msedge -ErrorAction SilentlyContinue
    if ($cmd) { $edge = $cmd.Source }
}
if (!$edge) {
    throw '需要 Microsoft Edge 以将 icon.svg 栅格化为透明 PNG。'
}

$profile = Join-Path ([IO.Path]::GetTempPath()) ("arkspine-icon-" + [Guid]::NewGuid().ToString('N'))
$uri = [Uri]::new($source).AbsoluteUri
try {
    $arguments = @(
        '--headless=new',
        '--disable-gpu',
        '--no-first-run',
        '--default-background-color=00000000',
        '--force-device-scale-factor=1',
        '--window-size=256,256',
        '--hide-scrollbars',
        "--user-data-dir=$profile",
        "--screenshot=$destination",
        $uri
    )
    $process = Start-Process -FilePath $edge -ArgumentList $arguments -PassThru -Wait
    if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $destination)) {
        throw "导出图标失败（ExitCode=$($process.ExitCode)）。"
    }
}
finally {
    if (Test-Path -LiteralPath $profile) {
        Remove-Item -LiteralPath $profile -Recurse -Force -ErrorAction SilentlyContinue
    }
}
