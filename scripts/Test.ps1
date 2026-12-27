#requires -Version 7.2
param([switch] $OnlineCatalog, [switch] $VerifyPaths, [switch] $SkipBuild, [switch] $MotionPreview, [switch] $CheckPortraitFormats)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$checks = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts/checks')).FullName
if (!$SkipBuild) { & "$PSScriptRoot/Build.ps1" -Platform x64 }
if ($OnlineCatalog -or $VerifyPaths) {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts/metadata')).FullName
    foreach ($part in 'Voice','Models') {
        $name = $part.ToLowerInvariant() + '_data.json'
        $path = Join-Path $dir $name
        $paths = Join-Path $dir "$part.files.json"
        $ref = 'main'
        if ($VerifyPaths) {
            try {
                $tree = Invoke-RestMethod "https://api.github.com/repos/isHarryh/Ark-$part/git/trees/main?recursive=1" -TimeoutSec 45
            } catch {
                if (!(Test-Path -LiteralPath $paths) -or !(Test-Path -LiteralPath $path)) { throw }
                $cached = Get-Content -Raw -LiteralPath $paths | ConvertFrom-Json
                $sha = ($cached | Where-Object path -eq $name | Select-Object -First 1).sha
                if (!$sha -or (git hash-object --no-filters $path) -ne $sha) { throw }
                Write-Warning "$part 目录暂时不可用，复用已匹配的快照 $sha"
                continue
            }
            if ($tree.truncated -or $tree.sha -notmatch '^[a-f0-9]{40}$') { throw "目录不完整 $part" }
            $ref = $tree.sha
        }
        $response = Invoke-WebRequest "https://raw.githubusercontent.com/isHarryh/Ark-$part/$ref/$name" -TimeoutSec 40
        $bytes = $response.RawContentStream.ToArray()
        $content = [Text.Encoding]::UTF8.GetString($bytes)
        $parsed = $content | ConvertFrom-Json -AsHashtable -Depth 40
        if (!$parsed.data.Count) { throw "索引异常 $name" }
        if ($VerifyPaths) {
            $tree.tree | Where-Object type -eq blob | Select-Object path,size,sha |
                ConvertTo-Json -Compress | Set-Content -LiteralPath $paths -Encoding utf8
        }
        [IO.File]::WriteAllBytes($path, $bytes)
    }
}
if (Get-Command ffmpeg -ErrorAction SilentlyContinue) {
    & ffmpeg -nostdin -v error -f lavfi -i 'anullsrc=channel_layout=mono:sample_rate=44100' -t 2 -acodec libvorbis -q:a 2 -y "$checks/silent.ogg"
    if ($LASTEXITCODE) { throw '无法生成用于解码检查的静音样本。' }
}
$options = @($checks)
if ($CheckPortraitFormats) {
    if (!(Test-Path -LiteralPath "$root/artifacts/metadata/models_data.json")) { throw '请配合 -OnlineCatalog 获取索引。' }
    $options += '--check-portrait-formats'
}
if ($MotionPreview) {
    if (!(Get-Command ffmpeg -ErrorAction SilentlyContinue)) { throw '输出动作预览需要 FFmpeg。' }
    $options += '--preview'
}
& dotnet "$root/tests/ArkSpine.Checks/bin/x64/Release/net10.0/ArkSpine.Checks.dll" @options |
    Tee-Object -FilePath "$checks/results.txt"
if ($LASTEXITCODE) { throw 'ArkSpine 检查失败。' }
