# 一键发布：编译产物 + 源码 + 文档 同步到公开仓库
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File publish.ps1
#   powershell -ExecutionPolicy Bypass -File publish.ps1 -Notes "修了xxx"
#
# 前置：先跑 build.ps1；本机能访问 GitHub（需要已登录的 git 凭据）
#
# 发布内容（全部脱敏，不含本机设备 ID / 个人路径 / 诊断探针）：
#   HeadsetAudioSwitch.exe   预编译程序
#   version.json             版本清单（供程序自动更新）
#   src/*.cs *.ps1 *.cmd     源码与脚本
#   README.md CHANGELOG.md config.ini.example

param(
    [string]$Notes = "",
    [string]$RepoDir = ""
)

$ErrorActionPreference = 'Stop'

$srcDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$projRoot = Split-Path -Parent $srcDir
$exeName = '耳机音频自动切换.exe'
$exeSrc = Join-Path $projRoot $exeName
$repoUrl = 'https://github.com/Rinmoonrobot27K/headset-audio-switch-releases.git'

if (-not (Test-Path $exeSrc)) {
    Write-Host "找不到 exe，请先运行 build.ps1" -ForegroundColor Red
    exit 1
}

# 默认克隆到临时目录，避免把本机工作路径写进脚本
if (-not $RepoDir) { $RepoDir = Join-Path $env:TEMP 'headset-releases' }

# 从源码读版本号，避免手写版本与程序内不一致
$cs = Get-Content (Join-Path $srcDir 'HeadsetAudioSwitch.cs') -Raw
$m = [regex]::Match($cs, 'public const string Version\s*=\s*"([^"]+)"')
if (-not $m.Success) { Write-Host "源码里找不到版本号常量" -ForegroundColor Red; exit 1 }
$version = $m.Groups[1].Value

Write-Host "=== 发布 v$version ===" -ForegroundColor Cyan

if (-not (Test-Path (Join-Path $RepoDir '.git'))) {
    Write-Host "首次发布，克隆发布仓库到 $RepoDir"
    git clone $repoUrl $RepoDir
}
else {
    Push-Location $RepoDir
    git pull --ff-only 2>&1 | Out-Null
    Pop-Location
}

# 新克隆的仓库没有身份配置，commit 会直接失败（"unable to auto-detect email"）。
# 只在本仓库设置，不动全局配置。
Push-Location $RepoDir
git config user.name 'Kingsley'
git config user.email 'rinmoonrobot27k@users.noreply.github.com'
Pop-Location

# 1) 预编译程序：用纯 ASCII 文件名，方便直接链接下载
Copy-Item $exeSrc (Join-Path $RepoDir 'HeadsetAudioSwitch.exe') -Force

# 2) 源码与脚本（tools 探针属于开发期工具，不随发布走）
$srcFiles = @(
    'HeadsetAudioSwitch.cs',
    'WpfUi.cs',
    'app.manifest',
    'build.ps1', 'deploy.ps1', 'install.ps1', 'uninstall.ps1', 'publish.ps1', 'release.ps1',
    'start.cmd', 'stop.cmd', 'stop.ps1'
)
$dstSrc = Join-Path $RepoDir 'src'
if (-not (Test-Path $dstSrc)) { New-Item -ItemType Directory -Path $dstSrc | Out-Null }
foreach ($f in $srcFiles) {
    $p = Join-Path $srcDir $f
    if (Test-Path $p) { Copy-Item $p (Join-Path $dstSrc $f) -Force }
}

# 3) 文档
foreach ($f in @('README.md', 'CHANGELOG.md', 'config.ini.example')) {
    $p = Join-Path $projRoot $f
    if (Test-Path $p) { Copy-Item $p (Join-Path $RepoDir $f) -Force }
}

# 4) 版本清单
$manifest = [ordered]@{
    version = $version
    exe_url = 'https://raw.githubusercontent.com/Rinmoonrobot27K/headset-audio-switch-releases/main/HeadsetAudioSwitch.exe'
    notes   = if ($Notes) { $Notes } else { "版本 $version" }
    date    = (Get-Date -Format 'yyyy-MM-dd HH:mm')
    size    = (Get-Item (Join-Path $RepoDir 'HeadsetAudioSwitch.exe')).Length
}
[System.IO.File]::WriteAllText(
    (Join-Path $RepoDir 'version.json'),
    ($manifest | ConvertTo-Json -Depth 3),
    (New-Object System.Text.UTF8Encoding($false)))

# 5) 提交推送
Push-Location $RepoDir
try {
    git add -A
    if (-not (git status --short)) {
        Write-Host "没有变化，无需发布" -ForegroundColor Yellow
        return
    }
    git -c core.quotepath=false commit -q -m "发布 v$version"
    # 有 GITHUB_TOKEN 就走带 token 的地址推送，否则用默认凭据（可能弹窗）
    if ($env:GITHUB_TOKEN) {
        $pushUrl = 'https://x-access-token:' + $env:GITHUB_TOKEN + '@github.com/Rinmoonrobot27K/headset-audio-switch-releases.git'
        git push $pushUrl main
    }
    else {
        git push origin main
    }
    Write-Host ""
    Write-Host "=== 已发布 v$version ===" -ForegroundColor Green
    Write-Host "  程序下载: https://github.com/Rinmoonrobot27K/headset-audio-switch-releases/raw/main/HeadsetAudioSwitch.exe"
    Write-Host "  版本清单: https://raw.githubusercontent.com/Rinmoonrobot27K/headset-audio-switch-releases/main/version.json"
    Write-Host ""

    # 自动建/更新 Release（私有 + 公开两个仓库），保证两边 latest 一致。
    # 需要 GITHUB_TOKEN；没有就跳过，不影响文件发布。
    $relScript = Join-Path $srcDir 'release.ps1'
    if (Test-Path $relScript) {
        if ($env:GITHUB_TOKEN) {
            Write-Host "=== 创建/更新 Release ===" -ForegroundColor Cyan
            & powershell -NoProfile -ExecutionPolicy Bypass -File $relScript -Tag ('v' + $version) -Notes $manifest.notes
        }
        else {
            Write-Host "未设置 GITHUB_TOKEN，跳过 Release 创建" -ForegroundColor Yellow
        }
    }
}
finally {
    Pop-Location
}
