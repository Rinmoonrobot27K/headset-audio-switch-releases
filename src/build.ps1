# 把 HeadsetAudioSwitch.cs + WpfUi.cs 编译成独立的 exe
$ErrorActionPreference = 'Stop'
$srcDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$root   = Split-Path -Parent $srcDir
$src    = Join-Path $srcDir 'HeadsetAudioSwitch.cs'
$ui     = Join-Path $srcDir 'WpfUi.cs'
$out    = Join-Path $root '耳机音频自动切换.exe'

# 必须编译成 64 位：默认的 AnyCPU/Prefer32Bit 会以 32 位进程运行，
# 32 位进程读这台接收器的 HID 报告会一直超时（实测：64 位探针能读，32 位程序读不到）
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { Write-Host "找不到 csc.exe" -ForegroundColor Red; exit 1 }

$fwDir  = Split-Path -Parent $csc
$wpfDir = Join-Path $fwDir 'WPF'

# WPF 程序集：PresentationCore / PresentationFramework / WindowsBase 在 WPF 子目录，
# System.Xaml 在上一级
$wpfRefs = @(
    (Join-Path $wpfDir 'PresentationCore.dll'),
    (Join-Path $wpfDir 'PresentationFramework.dll'),
    (Join-Path $wpfDir 'WindowsBase.dll'),
    (Join-Path $fwDir  'System.Xaml.dll')
)

$sources = @($src)
$uiRefs = @()
if (Test-Path $ui) {
    foreach ($r in $wpfRefs) {
        if (-not (Test-Path $r)) { Write-Host ("缺少 WPF 程序集：" + $r) -ForegroundColor Red; exit 1 }
        $uiRefs += ('/r:' + $r)
    }
    $sources += $ui
}

# 注意：反引号续行链中间不能插注释行，会把命令截断（会导致 csc 收不到源文件）。
# 下面的输出处理同时显示 error 和 warning——以前只打印 error，警告被全部吞掉。
& $csc /nologo /target:winexe /platform:x64 /optimize+ "/out:$out" `
    "/win32manifest:$(Join-Path $srcDir 'app.manifest')" `
    /r:"$fwDir\System.Windows.Forms.dll" /r:"$fwDir\System.Drawing.dll" /r:"$fwDir\System.dll" `
    /r:"$fwDir\System.Core.dll" `
    $uiRefs `
    $sources 2>&1 | ForEach-Object {
        if ($_ -match ': error ') { Write-Host $_ -ForegroundColor Red }
        elseif ($_ -match 'warning') { Write-Host $_ -ForegroundColor Yellow }
    }

# 编译器退出码才是权威：编译失败时旧 exe 仍在，用 Test-Path 判断会假报"编译成功"
if ($LASTEXITCODE -ne 0) {
    Write-Host "编译失败（compiler exit $LASTEXITCODE）" -ForegroundColor Red
    exit 1
}

if (Test-Path $out) {
    $fi = Get-Item $out
    Write-Host ("编译成功：{0} ({1:N0} 字节)" -f $out, $fi.Length) -ForegroundColor Green
} else {
    Write-Host "编译失败：未生成 exe" -ForegroundColor Red
    exit 1
}
