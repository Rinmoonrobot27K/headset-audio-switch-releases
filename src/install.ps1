# 安装：把 HeadsetAudioSwitch.exe 注册为当前用户开机启动（HKCU Run 键，无需管理员权限）
$ErrorActionPreference = 'Stop'
$srcDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$Root   = Split-Path -Parent $srcDir
$exe    = Join-Path $Root 'HeadsetAudioSwitch.exe'
$name = 'HeadsetAudioSwitch'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

if (-not (Test-Path $exe)) {
    Write-Host "找不到 HeadsetAudioSwitch.exe，请先运行 build.ps1 编译。" -ForegroundColor Red
    exit 1
}

Set-ItemProperty -Path $runKey -Name $name -Value ('"' + $exe + '"') -Type String

# 清理可能存在的旧版快捷方式
$oldLnk = Join-Path ([Environment]::GetFolderPath('Startup')) 'HeadsetAudioSwitch.lnk'
if (Test-Path $oldLnk) { Remove-Item $oldLnk -Force -ErrorAction SilentlyContinue }

$check = (Get-ItemProperty -Path $runKey -Name $name -ErrorAction SilentlyContinue).$name

Write-Host "已注册开机自启：" -ForegroundColor Green
Write-Host ("  HKCU\Software\Microsoft\Windows\CurrentVersion\Run\" + $name)
Write-Host ("  值: " + $check)
Write-Host ""
Write-Host "现在启动一次…"
Start-Process -FilePath $exe
Start-Sleep -Seconds 4

Write-Host ""
Write-Host "首次使用会在窗口里让你选耳机和音响；选好后点「保存设置」即可。" -ForegroundColor Yellow
Write-Host "之后窗口可关闭，程序驻留托盘继续工作。" -ForegroundColor Yellow
Write-Host ""
Write-Host "日志：$Root\switch.log"
Write-Host "停止：托盘右键「退出」，或双击 stop.cmd"
Write-Host "卸载：用 PowerShell 运行 uninstall.ps1"
