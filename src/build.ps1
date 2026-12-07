# 把 HeadsetAudioSwitch.cs 编译成独立的 exe
$ErrorActionPreference = 'Stop'
$srcDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$root   = Split-Path -Parent $srcDir
$src    = Join-Path $srcDir 'HeadsetAudioSwitch.cs'
$out    = Join-Path $root '耳机音频自动切换.exe'

# 必须编译成 64 位：默认的 AnyCPU/Prefer32Bit 会以 32 位进程运行，
# 32 位进程读这台接收器的 HID 报告会一直超时（实测：64 位探针能读，32 位程序读不到）
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { Write-Host "找不到 csc.exe" -ForegroundColor Red; exit 1 }

$fwDir = Split-Path -Parent $csc
& $csc /nologo /target:winexe /platform:x64 /optimize+ "/out:$out" `
    /r:"$fwDir\System.Windows.Forms.dll" /r:"$fwDir\System.Drawing.dll" /r:"$fwDir\System.dll" `
    $src 2>&1 | ForEach-Object { if ($_ -match 'error') { Write-Host $_ -ForegroundColor Red } }

if (Test-Path $out) {
    $fi = Get-Item $out
    Write-Host ("编译成功：{0} ({1:N0} 字节)" -f $out, $fi.Length) -ForegroundColor Green
} else {
    Write-Host "编译失败：未生成 exe" -ForegroundColor Red
    exit 1
}
