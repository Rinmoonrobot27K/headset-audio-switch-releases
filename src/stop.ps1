# 停止 HeadsetAudioSwitch.exe（兜底用；正常请用托盘菜单"退出"）
$procs = Get-CimInstance Win32_Process -Filter "Name='HeadsetAudioSwitch.exe'" -ErrorAction SilentlyContinue
if ($procs) {
    foreach ($p in $procs) {
        Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue
        Write-Host ("已结束进程 PID {0}" -f $p.ProcessId)
    }
} else {
    Write-Host "没有运行中的实例。"
}
