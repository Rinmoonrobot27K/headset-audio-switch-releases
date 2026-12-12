# 图标注入 + 部署 + 开机启动快捷方式
# 用法：powershell -ExecutionPolicy Bypass -File deploy.ps1
#       powershell -ExecutionPolicy Bypass -File deploy.ps1 -IconOnly          （只注入图标，不部署）
#       powershell -ExecutionPolicy Bypass -File deploy.ps1 -Target "D:\Apps\耳机"  （部署到别处）
param([switch]$IconOnly, [string]$Target = 'E:\电脑工具\自写脚本\耳机音频自动切换')

$ErrorActionPreference = 'Stop'

$srcDir   = Split-Path -Parent $MyInvocation.MyCommand.Path
$projRoot = Split-Path -Parent $srcDir
$exeName  = '耳机音频自动切换.exe'
$exeSrc   = Join-Path $projRoot $exeName
$targetDir = $Target
$exeDst    = Join-Path $targetDir $exeName
$lnkPath   = Join-Path ([Environment]::GetFolderPath('Startup')) '耳机音频自动切换.lnk'
$runKey    = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$appName   = 'HeadsetAudioSwitch'

if (-not (Test-Path $exeSrc)) { Write-Host "找不到 exe：$exeSrc" -ForegroundColor Red; exit 1 }

Add-Type -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public static class Deploy
{
    // ================= 图标绘制 =================
    static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
    {
        GraphicsPath p = new GraphicsPath();
        float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static Bitmap Render(int size)
    {
        Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            float s = size;
            float pad = s * 0.015f;

            using (GraphicsPath bg = RoundRect(pad, pad, s - pad * 2, s - pad * 2, s * 0.225f))
            using (LinearGradientBrush br = new LinearGradientBrush(
                new PointF(0, 0), new PointF(s, s),
                Color.FromArgb(0x4C, 0x8D, 0xFF), Color.FromArgb(0x5B, 0x3D, 0xD6)))
            {
                g.FillPath(br, bg);
            }

            // 头梁
            using (Pen p = new Pen(Color.White, s * 0.078f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawArc(p, s * 0.225f, s * 0.245f, s * 0.55f, s * 0.55f, 180, 180);
            }
            // 耳罩
            using (SolidBrush b = new SolidBrush(Color.White))
            {
                float cw = s * 0.155f, ch = s * 0.255f, cr = s * 0.077f;
                using (GraphicsPath p1 = RoundRect(s * 0.175f, s * 0.445f, cw, ch, cr))
                using (GraphicsPath p2 = RoundRect(s * 0.67f, s * 0.445f, cw, ch, cr))
                {
                    g.FillPath(b, p1);
                    g.FillPath(b, p2);
                }
            }
        }
        return bmp;
    }

    // ================= PE 资源写入 =================
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr BeginUpdateResource(string pFileName, bool bDeleteExistingResources);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool UpdateResource(IntPtr hUpdate, IntPtr lpType, IntPtr lpName, ushort wLanguage, byte[] lpData, uint cbData);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool EndUpdateResource(IntPtr hUpdate, bool fDiscard);

    public static string SetIcon(string exePath)
    {
        int[] sizes = new int[] { 256, 64, 48, 32, 16 };
        byte[][] pngs = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
        {
            using (Bitmap bmp = Render(sizes[i]))
            using (MemoryStream ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                pngs[i] = ms.ToArray();
            }
        }

        IntPtr h = BeginUpdateResource(exePath, false);
        if (h == IntPtr.Zero) return "BeginUpdateResource 失败 err=" + Marshal.GetLastWin32Error();
        try
        {
            for (int i = 0; i < pngs.Length; i++)
            {
                if (!UpdateResource(h, (IntPtr)3, (IntPtr)(i + 1), 0, pngs[i], (uint)pngs[i].Length))
                    return "RT_ICON 写入失败 err=" + Marshal.GetLastWin32Error();
            }

            MemoryStream ms2 = new MemoryStream();
            BinaryWriter bw = new BinaryWriter(ms2);
            bw.Write((ushort)0);
            bw.Write((ushort)1);
            bw.Write((ushort)pngs.Length);
            for (int i = 0; i < pngs.Length; i++)
            {
                int sz = sizes[i];
                bw.Write((byte)(sz >= 256 ? 0 : sz));
                bw.Write((byte)(sz >= 256 ? 0 : sz));
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((ushort)1);
                bw.Write((ushort)32);
                bw.Write((uint)pngs[i].Length);
                bw.Write((ushort)(i + 1));
            }
            bw.Flush();
            byte[] grp = ms2.ToArray();

            if (!UpdateResource(h, (IntPtr)14, (IntPtr)1, 0, grp, (uint)grp.Length))
                return "RT_GROUP_ICON 写入失败 err=" + Marshal.GetLastWin32Error();

            if (!EndUpdateResource(h, false))
                return "EndUpdateResource 失败 err=" + Marshal.GetLastWin32Error();
            return "OK";
        }
        catch (Exception ex)
        {
            try { EndUpdateResource(h, true); } catch { }
            return "异常: " + ex.Message;
        }
    }

    // ================= 快捷方式 =================
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    public static string CreateShortcut(string lnk, string target, string workDir, string desc)
    {
        try
        {
            object raw = new ShellLink();
            IShellLinkW link = (IShellLinkW)raw;
            link.SetPath(target);
            link.SetWorkingDirectory(workDir);
            link.SetDescription(desc);
            link.SetIconLocation(target, 0);
            IPersistFile pf = (IPersistFile)raw;
            pf.Save(lnk, true);
            Marshal.ReleaseComObject(raw);
            return "OK";
        }
        catch (Exception ex) { return "异常: " + ex.Message; }
    }

    public static void SavePreview(string path)
    {
        int[] sizes = new int[] { 256, 64, 48, 32, 16 };
        int W = 760, H = 320;
        Bitmap canvas = new Bitmap(W, H);
        using (Graphics g = Graphics.FromImage(canvas))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.FromArgb(245, 246, 248));
            int x = 20;
            for (int i = 0; i < sizes.Length; i++)
            {
                int sz = sizes[i];
                int draw = sz <= 16 ? 128 : (sz <= 32 ? 128 : (sz <= 48 ? 144 : (sz <= 64 ? 160 : 200)));
                using (Bitmap b = Render(sz))
                {
                    g.DrawImage(b, x, 30, draw, draw);
                }
                using (Font f = new Font("Microsoft YaHei UI", 8f))
                using (SolidBrush tb = new SolidBrush(Color.FromArgb(80, 80, 90)))
                {
                    g.DrawString(sz + "px", f, tb, (float)x, (float)(30 + draw + 8));
                }
                x += draw + 22;
            }
            using (Font f2 = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold))
            using (SolidBrush tb2 = new SolidBrush(Color.FromArgb(40, 40, 50)))
            {
                g.DrawString("耳机音频自动切换 · 应用图标", f2, tb2, 20f, 8f);
            }
        }
        canvas.Save(path, ImageFormat.Png);
        canvas.Dispose();
    }
}
'@ -ReferencedAssemblies @('System.Drawing', 'System.Windows.Forms', 'System.dll')

Write-Host "=== 1. 生成图标预览 ===" -ForegroundColor Cyan
$preview = Join-Path $srcDir 'app-icon-preview.png'
[Deploy]::SavePreview($preview)
Write-Host "  预览: $preview"

Write-Host "=== 2. 注入图标到 exe ===" -ForegroundColor Cyan
$backup = $exeSrc + '.bak'
Copy-Item $exeSrc $backup -Force
$r = [Deploy]::SetIcon($exeSrc)
Write-Host ("  " + $r)
if ($r -ne 'OK') {
    Copy-Item $backup $exeSrc -Force
    Write-Host "  已回滚" -ForegroundColor Red
    exit 1
}

Write-Host "=== 3. 检查没有实例在运行 ===" -ForegroundColor Cyan
if ($IconOnly) {
    Write-Host "  -IconOnly：跳过部署，只保留图标注入" -ForegroundColor Yellow
    exit 0
}
# 绝不能强杀本程序：被终止时未完成的 HID 读请求会被内核取消，
# 这台接收器的读管道会因此假死，只能靠拔插或重启系统恢复。
$running = Get-Process | Where-Object { $_.ProcessName -like '*耳机音频*' -or $_.ProcessName -like '*HeadsetAudioSwitch*' }
if ($running) {
    Write-Host ("  检测到实例仍在运行：" + (($running | ForEach-Object { $_.Id }) -join ',')) -ForegroundColor Yellow
    Write-Host "  发送正常退出命令（--exit，不杀进程）…" -ForegroundColor Yellow

    # 用已部署的 exe 带 --exit 启动，它会通过命名管道通知运行中的实例正常退出
    if (Test-Path $exeDst) {
        try { Start-Process -FilePath $exeDst -ArgumentList '--exit' -Wait -WindowStyle Hidden } catch { }
    }

    # 最多等 20 秒（worker 线程 Join 需要时间，还要排空 HID 读）
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
        $still = Get-Process | Where-Object { $_.ProcessName -like '*耳机音频*' -or $_.ProcessName -like '*HeadsetAudioSwitch*' }
        if (-not $still) { break }
    }

    $still = Get-Process | Where-Object { $_.ProcessName -like '*耳机音频*' -or $_.ProcessName -like '*HeadsetAudioSwitch*' }
    if ($still) {
        Write-Host "  实例未在 20 秒内退出。" -ForegroundColor Red
        Write-Host "  请手动在托盘右键 → 退出，然后重新运行本脚本。" -ForegroundColor Yellow
        Write-Host "  【不会强杀】强杀会导致接收器假死，只能拔插 USB 恢复。" -ForegroundColor DarkGray
        exit 1
    }
    Write-Host "  已正常退出" -ForegroundColor Green
}
Write-Host "  无实例在运行，继续" -ForegroundColor Green

Write-Host "=== 4. 部署到 $targetDir ===" -ForegroundColor Cyan
New-Item -ItemType Directory -Path $targetDir -Force | Out-Null
Copy-Item $exeSrc $exeDst -Force
$cfgSrc = Join-Path $projRoot 'config.ini'
if (Test-Path $cfgSrc) {
    Copy-Item $cfgSrc (Join-Path $targetDir 'config.ini') -Force
    Write-Host "  已复制 config.ini（保留现有设备选择）"
}
Get-ChildItem $targetDir | Select-Object Name, Length | Format-Table -AutoSize

Write-Host "=== 5. 移除旧的 Run 键 ===" -ForegroundColor Cyan
if ((Get-ItemProperty -Path $runKey -Name $appName -ErrorAction SilentlyContinue)) {
    Remove-ItemProperty -Path $runKey -Name $appName -Force
    Write-Host "  已移除 HKCU Run 键"
} else {
    Write-Host "  无 Run 键，跳过"
}

Write-Host "=== 6. 创建开机启动快捷方式 ===" -ForegroundColor Cyan
$r2 = [Deploy]::CreateShortcut($lnkPath, $exeDst, $targetDir, '耳机音频自动切换')
Write-Host ("  " + $r2)
if ($r2 -ne 'OK') { exit 1 }
Write-Host ("  " + $lnkPath)

Write-Host "=== 7. 启动正式版本 ===" -ForegroundColor Cyan
# 用 explorer 启动，让进程脱离本会话托管，否则会话结束会被连带清理
Start-Process -FilePath 'explorer.exe' -ArgumentList $exeDst
Start-Sleep -Seconds 6
$now = Get-Process | Where-Object { $_.ProcessName -like '*耳机音频*' }
if ($now) { Write-Host ("  运行中 PID " + (($now | ForEach-Object { $_.Id }) -join ',')) -ForegroundColor Green }
else { Write-Host "  未启动，请手动双击 exe" -ForegroundColor Red }
