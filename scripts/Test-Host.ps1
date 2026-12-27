#requires -Version 7.2
param([switch]$SkipBuild, [string]$OmlsRepository, [string]$OmlsBuild, [string]$BridgeBuild, [string]$PluginPackage)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = Join-Path $root 'tests/ArkSpine.HostProbe'
$artifacts = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts/host')).FullName
$identity = 'dev.hellowrc.ArkSpine.HostProbe'
if (!$SkipBuild) {
    $vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
    $build = & $vswhere -latest -prerelease -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\amd64\MSBuild.exe' | Select-Object -First 1
    $options = @('/nologo','/restore','/p:Configuration=Release','/p:Platform=x64','/p:UseSharedCompilation=false','/m:1','/v:minimal')
    foreach ($argument in 'OmlsRepository','OmlsBuild','BridgeBuild') {
        $value = Get-Variable -Name $argument -ValueOnly
        if ($value) { $options += "/p:$argument=$((Resolve-Path -LiteralPath $value).Path)" }
    }
    & $build "$project/ArkSpine.HostProbe.csproj" @options
    if ($LASTEXITCODE) { throw '测试宿主编译失败。' }
}

$recipePath = Join-Path $project 'bin/x64/Release/net10.0-windows10.0.26100.0/win-x64/ArkSpine.HostProbe.build.appxrecipe'
$recipe = [xml](Get-Content -LiteralPath $recipePath -Raw)
if ($recipe.Project.PropertyGroup.PackageIdentityName -ne $identity) { throw '测试包身份不符。' }
if (Get-AppxPackage -Name $identity) { throw '测试应用已注册，未覆盖现有安装。' }

$layout = [IO.Directory]::CreateDirectory((Join-Path $artifacts 'layout')).FullName
foreach ($entry in $recipe.SelectNodes("//*[local-name()='AppXManifest' or local-name()='AppxPackagedFile']")) {
    $file = [IO.Path]::GetFullPath((Join-Path $layout ([Uri]::UnescapeDataString($entry.PackagePath))))
    if (!$file.StartsWith("$layout\", [StringComparison]::OrdinalIgnoreCase)) { throw "非法测试包路径 $file" }
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
    $source = [Uri]::UnescapeDataString($entry.Include)
    if ($PluginPackage -and $entry.PackagePath -eq 'ArkSpine.omls-plugin') {
        $source = (Resolve-Path -LiteralPath $PluginPackage).Path
    }
    Copy-Item -LiteralPath $source -Destination $file -Force
}
$manifest = Join-Path $layout 'AppxManifest.xml'
if (([xml](Get-Content -Raw -LiteralPath $manifest)).Package.Identity.Name -ne $identity) { throw '拒绝注册未知应用。' }
Add-AppxPackage -Register $manifest
$installed = Get-AppxPackage -Name $identity
if (!$installed -or $installed.InstallLocation -ne $layout) { throw '无法核对临时安装目录。' }
try {
    $localState = Join-Path $env:LOCALAPPDATA "Packages/$($installed.PackageFamilyName)/LocalState"
    $report = Join-Path $localState 'report.txt'
    $start = Get-Date
    $log = ''
    Start-Process -FilePath explorer.exe -ArgumentList "shell:AppsFolder\$($installed.PackageFamilyName)!App" -WindowStyle Hidden
    do {
        Start-Sleep -Milliseconds 400
        if ((Test-Path -LiteralPath $report) -and (Get-Item -LiteralPath $report).LastWriteTime -ge $start) {
            $log = Get-Content -LiteralPath $report -Raw
            if ($log -match '(FAIL|PASS) ') { break }
        }
    } while (((Get-Date) - $start).TotalSeconds -lt 60)
    Set-Content -Path (Join-Path $artifacts 'report.txt') -Value $log -Encoding utf8
    foreach ($file in 'empty.png','settings.png','fixed.png','drawer.png','outfits.png','thumbnail.png','loading.png','dark.png','compact.png','frame-rates.png','frame-rates-compact.png','portrait-settings.png','portrait-overlay.png','portrait-thumbnail.png') {
        $path = Join-Path $localState $file
        if (Test-Path -LiteralPath $path) {
            # Copy just the test image bytes; app data attributes can't be replicated on all project volumes.
            [IO.File]::WriteAllBytes((Join-Path $artifacts $file), [IO.File]::ReadAllBytes($path))
        }
    }
    Write-Output $log
    if ($log -notmatch 'PASS ' -or $log -match 'FAIL ') { throw '隔离测试未通过，详情见 artifacts/host/report.txt。' }
}
finally {
    Start-Sleep -Milliseconds 750
    $current = Get-AppxPackage -Name $identity
    if ($current -and $current.PackageFullName -eq $installed.PackageFullName -and $current.InstallLocation -eq $layout) {
        Remove-AppxPackage -Package $installed.PackageFullName
    }
    if (Get-AppxPackage -Name $identity) { throw '测试应用仍处于注册状态。' }
    Write-Output '已移除隔离测试应用。'
}
