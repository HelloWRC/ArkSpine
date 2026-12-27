#requires -Version 7.2
param([string] $OmlsRepository = (Join-Path $PSScriptRoot '../../OhMyLockScreen'), [switch] $Offline)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$work = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts')).FullName
$revision = '76ba2844a37d31415c063564e633eb002b6300f6'
$version = '0.2.8'
$suffix = 'arkspine.76ba2844'
$feed = [IO.Directory]::CreateDirectory((Join-Path $work 'sdk')).FullName
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$msbuild = & $vswhere -latest -prerelease -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\amd64\MSBuild.exe' | Select-Object -First 1
if (!$msbuild) { throw '需要安装 Visual Studio 的 MSBuild 和 UWP 工具。' }
$available = $false
if (Test-Path -LiteralPath $OmlsRepository) {
    git -C $OmlsRepository cat-file -e "$revision^{commit}" 2>$null
    $available = $LASTEXITCODE -eq 0
}
if (!$available) {
    if ($Offline) { throw "离线构建未找到本地提交 $revision。" }
    # Keep the caller's working tree, remotes and refs unchanged.
    $OmlsRepository = Join-Path $work 'omls-source.git'
    if (!(Test-Path -LiteralPath $OmlsRepository)) {
        git init --bare --quiet $OmlsRepository
        if ($LASTEXITCODE) { throw '初始化 SDK 源码缓存失败。' }
    }
    git -C $OmlsRepository fetch --depth=1 --no-tags https://github.com/HelloWRC/OhMyLockScreen.git $revision
    if ($LASTEXITCODE) { throw '无法读取固定版本的 OMLS 源码。' }
}
$src = Join-Path $work "sdk-$revision"
$archive = Join-Path $work 'sdk-source.zip'
$inputs = @('OhMyLockScreen.PluginSdk', 'OhMyLockScreen.PluginSdk.Core', 'OhMyLockScreen.Core',
            'OhMyLockScreen.Shared','OhMyLockScreen.VideoSurface','Directory.Build.targets',
            'LICENSE','LICENSING.md','COPYING.LESSER')
git -C $OmlsRepository archive --format=zip "--output=$archive" $revision -- @inputs
if ($LASTEXITCODE) { throw '无法导出 OMLS SDK 源码。' }
Expand-Archive -LiteralPath $archive -DestinationPath $src -Force
# Isolate the upstream projects from ArkSpine's Directory.Build.props.
Set-Content -LiteralPath (Join-Path $src 'Directory.Build.props') -Value '<Project />' -Encoding utf8
$buildArgs = @('/nologo','/restore','/t:Pack','/m:1','/p:Configuration=Release','/p:Platform=AnyCPU',
               '/p:UseSharedCompilation=false','/p:UseGitBuildVersion=false',"/p:GitCommitHash=$revision",
               "/p:Version=$version.0","/p:VersionSuffix=$suffix","/p:PackageOutputPath=$feed",
               '/p:WindowsSdkPackageVersion=10.0.26100.87','/p:DefaultLanguage=zh-CN','/clp:ErrorsOnly;Summary','/fl')
if ($Offline) { $buildArgs += '/p:NuGetAudit=false'; $buildArgs += "/p:RestoreSources=$feed" }
else { $buildArgs += '/p:RestoreSources=https://api.nuget.org/v3/index.json' }
Push-Location $root
try {
    foreach ($id in 'OhMyLockScreen.PluginSdk.Core','OhMyLockScreen.PluginSdk') {
        & $msbuild "$src/$id/$id.csproj" @buildArgs "/flp:logfile=$work/$id.log;verbosity=normal"
        if ($LASTEXITCODE) { throw "打包 $id 失败，详见 $work/$id.log" }
        $nupkg = Get-Item -LiteralPath "$feed/$id.$version-$suffix.nupkg"
        Write-Output $nupkg.FullName
    }
}
finally { Pop-Location }
