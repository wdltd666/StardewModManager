# 构建 ModManager 并把发布物暂存到 dist\Mods\ModManager\（Windows 一键构建）。
# 默认不碰真实游戏目录；确认代码没问题后手动拷进 <game>\Mods\ModManager\。
#
# 用法（在 mod\ 目录下）：
#   powershell -ExecutionPolicy Bypass -File .\build.ps1
#   powershell -ExecutionPolicy Bypass -File .\build.ps1 -Clean
#   powershell -ExecutionPolicy Bypass -File .\build.ps1 -GameDir "D:\Games\Stardew Valley"
#
# 游戏目录解析顺序：-GameDir > 环境变量 STARDEW_GAME_DIR > Directory.Build.props 的默认值。

[CmdletBinding()]
param(
    [switch]$Clean,
    [string]$GameDir
)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

$dist = Join-Path $PSScriptRoot 'dist\Mods\ModManager'

# 1) 找 dotnet：PATH 里优先，其次常见的按用户安装位置
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnet) {
    $dotnetExe = $dotnet.Source
} elseif (Test-Path (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe')) {
    $dotnetExe = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
} else {
    throw 'Build ERROR: 找不到 dotnet，请先安装 .NET 8 SDK（https://dotnet.microsoft.com/download）。'
}

$buildArgs = @('build', 'ModManager.sln', '-c', 'Release')
if ($GameDir) { $buildArgs += "-p:StardewGameDir=$GameDir" }

if ($Clean) {
    Write-Host '== 清理构建产物'
    & $dotnetExe clean ModManager.sln -c Release | Out-Null
    if (Test-Path (Join-Path $PSScriptRoot 'dist')) {
        Remove-Item -Recurse -Force (Join-Path $PSScriptRoot 'dist')
    }
}

Write-Host "== 构建 (dotnet: $dotnetExe)"
& $dotnetExe @buildArgs
if ($LASTEXITCODE -ne 0) { throw "Build ERROR: dotnet build 失败（退出码 $LASTEXITCODE）。" }

# 2) 暂存发布物
Write-Host "== 暂存到 $dist"
New-Item -ItemType Directory -Force -Path $dist | Out-Null
Copy-Item -Force 'Src\ModManager\bin\Release\ModManager.dll' $dist
Copy-Item -Force 'Src\ModManager\bin\Release\ModManager.Core.dll' $dist
Copy-Item -Force 'Src\ModManager\config.json' $dist

# 3) manifest 里写入作者 / UniqueID —— 取值只来自 Directory.Build.props
[xml]$props = Get-Content -Raw 'Directory.Build.props'
$author = ($props.SelectNodes('//ModAuthor') | Select-Object -First 1).InnerText
$uniqueId = ($props.SelectNodes('//ModUniqueId') | Select-Object -First 1).InnerText
if (-not $author) { $author = 'sdmods' }
if (-not $uniqueId) { $uniqueId = 'sdmods.ModManager' }

$manifest = Get-Content -Raw 'Src\ModManager\manifest.json'
$manifest = [regex]::Replace($manifest, '("Author"\s*:\s*")[^"]*(")', { param($m) $m.Groups[1].Value + $author + $m.Groups[2].Value })
$manifest = [regex]::Replace($manifest, '("UniqueID"\s*:\s*")[^"]*(")', { param($m) $m.Groups[1].Value + $uniqueId + $m.Groups[2].Value })
# 统一 UTF-8 无 BOM，避免 SMAPI 旧版本解析出 BOM
[System.IO.File]::WriteAllText((Join-Path $dist 'manifest.json'), $manifest, (New-Object System.Text.UTF8Encoding($false)))

Write-Host ''
Write-Host '== 发布物落点'
foreach ($f in @('ModManager.dll', 'ModManager.Core.dll', 'manifest.json', 'config.json')) {
    $p = Join-Path $dist $f
    Write-Host ("   {0}  ({1} bytes)" -f $p, (Get-Item -LiteralPath $p).Length)
}

Write-Host ''
Write-Host '装法：把整个目录拷到游戏 Mods 下（本脚本不会自动装）'
Write-Host ('   xcopy /E /I /Y "{0}" "<游戏目录>\Mods\ModManager"' -f $dist)
