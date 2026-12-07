# 卸载：移除开机自启并停止 HeadsetAudioSwitch.exe
$ErrorActionPreference = 'Stop'
$srcDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$Root   = Split-Path -Parent $srcDir
$name = 'HeadsetAudioSwitch'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

$val = (Get-ItemProperty -Path $runKey -Name $name -ErrorAction SilentlyContinue).$name
if ($val) {
    Remove-ItemProperty -Path $runKey -Name $name -Force -ErrorAction SilentlyContinue
    Write-Host ("已移除开机自启: " + $name) -ForegroundColor Green
} else {
    Write-Host "开机自启未注册，跳过。"
}

# 兼容旧版快捷方式
$oldLnk = Join-Path ([Environment]::GetFolderPath('Startup')) 'HeadsetAudioSwitch.lnk'
if (Test-Path $oldLnk) {
    Remove-Item $oldLnk -Force -ErrorAction SilentlyContinue
    Write-Host "已移除旧版启动快捷方式" -ForegroundColor Green
}

Get-CimInstance Win32_Process -Filter "Name='HeadsetAudioSwitch.exe'" -ErrorAction SilentlyContinue |
    ForEach-Object {
        Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue
        Write-Host ("已结束进程 PID {0}" -f $_.ProcessId)
    }

Write-Host "完成。配置与日志保留在：$Root" -ForegroundColor Green
