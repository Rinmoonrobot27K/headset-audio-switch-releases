# 把当前编译产物发布到 GitHub 发布仓库（供程序自动更新）
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File publish.ps1
#   powershell -ExecutionPolicy Bypass -File publish.ps1 -Notes "修了xxx"
#
# 前置：先跑 build.ps1 生成 exe；本地需能访问发布仓库（已 clone 或首次自动 clone）

param(
    [string]$Notes = "",
    [string]$RepoDir = "E:\ai工具\workbuddy\工作空间\耳机发布仓库"
)

$ErrorActionPreference = 'Stop'

$srcDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$projRoot = Split-Path -Parent $srcDir
$exeName = '耳机音频自动切换.exe'
$exeSrc = Join-Path $projRoot $exeName

if (-not (Test-Path $exeSrc)) {
    Write-Host "找不到 exe，请先运行 build.ps1" -ForegroundColor Red
    exit 1
}

# 从源码读版本号，避免手写版本与程序内不一致
$cs = Get-Content (Join-Path $srcDir 'HeadsetAudioSwitch.cs') -Raw
$m = [regex]::Match($cs, 'public const string Version\s*=\s*"([^"]+)"')
if (-not $m.Success) { Write-Host "源码里找不到版本号常量" -ForegroundColor Red; exit 1 }
$version = $m.Groups[1].Value

Write-Host "=== 发布 v$version ===" -ForegroundColor Cyan

# 准备发布仓库目录
$repoUrl = 'https://github.com/Rinmoonrobot27K/headset-audio-switch-releases.git'
if (-not (Test-Path $RepoDir)) {
    Write-Host "首次发布，克隆发布仓库..."
    git clone $repoUrl $RepoDir
}

# exe 用纯 ASCII 文件名，避免 raw 链接需要 URL 编码
$exeDst = Join-Path $RepoDir 'HeadsetAudioSwitch.exe'
Copy-Item $exeSrc $exeDst -Force

# 版本清单：程序启动时读这个文件比对版本
$manifest = [ordered]@{
    version = $version
    exe_url = 'https://raw.githubusercontent.com/Rinmoonrobot27K/headset-audio-switch-releases/main/HeadsetAudioSwitch.exe'
    notes   = if ($Notes) { $Notes } else { "版本 $version" }
    date    = (Get-Date -Format 'yyyy-MM-dd HH:mm')
    size    = (Get-Item $exeDst).Length
}
$json = $manifest | ConvertTo-Json -Depth 3
[System.IO.File]::WriteAllText((Join-Path $RepoDir 'version.json'), $json, (New-Object System.Text.UTF8Encoding($false)))

# 提交并推送
Push-Location $RepoDir
try {
    git add -A
    $pending = git status --short
    if (-not $pending) {
        Write-Host "没有变化，无需发布" -ForegroundColor Yellow
        return
    }
    git -c core.quotepath=false commit -q -m "发布 v$version"
    git push origin main
    Write-Host "=== 已推送 v$version ===" -ForegroundColor Green
    Write-Host "  版本清单: https://raw.githubusercontent.com/Rinmoonrobot27K/headset-audio-switch-releases/main/version.json"
}
finally {
    Pop-Location
}
