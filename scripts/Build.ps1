#requires -Version 7.2
param(
    [ValidateSet('x64','x86','ARM64')][string[]] $Platform = @('x64'),
    [ValidateSet('Release','Debug')][string] $Configuration = 'Release',
    [string] $OmlsRepository = (Join-Path $PSScriptRoot '../../OhMyLockScreen'),
    [string] $SdkFeed,
    [string] $SdkVersion = '0.2.8-arkspine.76ba2844',
    [switch] $Offline
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$folder = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts')).FullName
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$msbuild = & $vswhere -latest -prerelease -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\amd64\MSBuild.exe' | Select-Object -First 1
if (!$msbuild) { throw '需要安装 Visual Studio 的 MSBuild 和 UWP 构建工具。' }
if (!$SdkFeed) {
    $SdkFeed = Join-Path $folder 'sdk'
    if (!(Test-Path -LiteralPath "$SdkFeed/OhMyLockScreen.PluginSdk.$SdkVersion.nupkg") -or
        !(Test-Path -LiteralPath "$SdkFeed/OhMyLockScreen.PluginSdk.Core.$SdkVersion.nupkg")) {
        if ($Offline -and !(Test-Path -LiteralPath $OmlsRepository)) { throw '离线准备 SDK 需要本机 OMLS 源码。' }
        & "$PSScriptRoot/Prepare-Sdk.ps1" -OmlsRepository $OmlsRepository -Offline:$Offline
    }
}
$SdkFeed = (Resolve-Path -LiteralPath $SdkFeed).Path

function Test-ArkSpinePackage([string]$file, [string]$architecture) {
    $archive = [IO.Compression.ZipFile]::OpenRead($file)
    try {
        $required = @('manifest.yml','README.md','icon.png','OhMyLockScreen.ArkSpine.dll',
            'OhMyLockScreen.ArkSpine.pri','ArkSpine.Spine38.dll','ArkSpine.Core.dll','ArkSpine.Graphics.dll',
            'NVorbis.dll','StbImageSharp.dll','SharpDX.dll','SharpDX.Direct3D11.dll','SharpDX.DXGI.dll',
            'licenses/Spine-Runtimes.txt','licenses/spine-3.8.txt','licenses/NVorbis.txt','licenses/SharpDX.txt',
            'licenses/LGPL-3.0.txt','licenses/NOTICES.txt')
        foreach ($key in $required) {
            if ($archive.GetEntry($key).Length -le 0) { throw "包内缺少 $key" }
        }
        foreach ($entry in $archive.Entries) {
            if ($entry.FullName -notin $required -and $entry.FullName -notmatch '^licenses/[^/]+\.txt$') {
                throw "检测到未声明的打包内容 $($entry.FullName)"
            }
        }
        $expected = @{ x64 = 'Amd64'; x86 = 'I386'; ARM64 = 'Arm64' }[$architecture]
        foreach ($key in $required.Where({$_ -match 'ArkSpine.*\.dll$'})) {
            $stream = $archive.GetEntry($key).Open()
            $buffer = [IO.MemoryStream]::new()
            try {
                $stream.CopyTo($buffer)
                $buffer.Position = 0
                $reader = [Reflection.PortableExecutable.PEReader]::new($buffer)
                try {
                    $machine = $reader.PEHeaders.CoffHeader.Machine.ToString()
                    if ($machine -ne $expected) { throw "$key 平台错误，实际为 $machine，应为 $expected。" }
                } finally { $reader.Dispose() }
            } finally { $stream.Dispose(); $buffer.Dispose() }
        }
    } finally { $archive.Dispose() }
}

Push-Location $root
try {
    foreach ($arch in $Platform) {
        $rid = 'win-' + $arch.ToLowerInvariant()
        $arguments = @('/nologo','/restore','/m:1',"/p:Configuration=$Configuration","/p:Platform=$arch",
            '/p:UseSharedCompilation=false',"/p:OmlsFeed=$SdkFeed","/p:OmlsSdkVersion=$SdkVersion",
            '/clp:ErrorsOnly;Summary','/fl',"/flp:logfile=$folder/build-$arch.log;verbosity=normal;encoding=UTF-8")
        if ($Offline) { $arguments += '/p:NuGetAudit=false'; $arguments += "/p:RestoreSources=$SdkFeed" }
        & $msbuild 'ArkSpine.slnx' @arguments
        if ($LASTEXITCODE) { throw "构建 $arch 失败，详见 artifacts/build-$arch.log" }
        $path = Join-Path $root "src/OhMyLockScreen.ArkSpine/bin/$arch/$Configuration/net10.0-windows10.0.26100.0/$rid/OhMyLockScreen.ArkSpine.omls-plugin"
        Test-ArkSpinePackage $path $arch
        $output = Join-Path $folder "ArkSpine-$arch.omls-plugin"
        Copy-Item -LiteralPath $path -Destination $output -Force
        $sha = (Get-FileHash -LiteralPath $output).Hash.ToLowerInvariant()
        "$sha  $([IO.Path]::GetFileName($output))" | Set-Content -LiteralPath "$output.sha256" -Encoding ascii
        Write-Output "$output ($((Get-Item -LiteralPath $output).Length) bytes)"
    }
}
finally { Pop-Location }
