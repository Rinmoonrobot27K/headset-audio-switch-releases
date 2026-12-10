using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Has
{
    // NoDongle = 枚举不到接收器（被拔掉/不存在）；NotResponding = 设备在但读不到回复
    public enum HeadsetState { Unknown, Online, Offline, NoDongle, NotResponding }

    public class Device
    {
        public string Id;
        public string Name;
        public bool IsUsb;
        public bool IsCapture;
        public override string ToString() { return Name; }
    }

    public class Config
    {
        public string HeadsetId;
        public string HeadsetName;
        public string SpeakerId;
        public string SpeakerName;

        public bool MicEnabled = false;
        public string HeadsetMicId;
        public string HeadsetMicName;
        public string SpeakerMicId;
        public string SpeakerMicName;

        public string Fingerprint;
        public int PollMs = 300;
        public int[] Roles = new int[] { 0, 2 };
        // 启动时是否把输出对齐到耳机状态；0=不切，只记录（等实际开关耳机才响应）
        public bool SyncOnStart = true;
        // 通话时是否保护麦克风：开启后检测到有人用麦克风就跳过切换。
        // 实测 oopz 通话中切麦克风已不会中断声音，默认关闭
        public bool MicGuard = false;

        // 见过的设备清单（含当前不在线的）：这样接收器被拔掉时，
        // 下拉框里仍能看到耳机/耳机麦的选项，而不是只剩在线的 Realtek
        public List<Device> KnownPlay = new List<Device>();
        public List<Device> KnownMic = new List<Device>();
        string root;

        public Config(string root) { this.root = root; }

        public void Load()
        {
            string path = Path.Combine(root, "config.ini");
            if (!File.Exists(path)) return;
            var kv = new Dictionary<string, string>();
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                string t = line.Trim();
                if (t.Length == 0 || t[0] == '#' || t[0] == ';' || t[0] == '[') continue;
                int i = t.IndexOf('=');
                if (i <= 0) continue;
                kv[t.Substring(0, i).Trim()] = t.Substring(i + 1).Trim();
            }
            if (kv.ContainsKey("headset_id")) HeadsetId = kv["headset_id"];
            if (kv.ContainsKey("headset_name")) HeadsetName = kv["headset_name"];
            if (kv.ContainsKey("speaker_id")) SpeakerId = kv["speaker_id"];
            if (kv.ContainsKey("speaker_name")) SpeakerName = kv["speaker_name"];
            if (kv.ContainsKey("mic_enabled")) MicEnabled = kv["mic_enabled"] == "1";
            if (kv.ContainsKey("headset_mic_id")) HeadsetMicId = kv["headset_mic_id"];
            if (kv.ContainsKey("headset_mic_name")) HeadsetMicName = kv["headset_mic_name"];
            if (kv.ContainsKey("speaker_mic_id")) SpeakerMicId = kv["speaker_mic_id"];
            if (kv.ContainsKey("speaker_mic_name")) SpeakerMicName = kv["speaker_mic_name"];
            if (kv.ContainsKey("fingerprint")) Fingerprint = kv["fingerprint"];
            if (kv.ContainsKey("poll_ms")) int.TryParse(kv["poll_ms"], out PollMs);
            if (kv.ContainsKey("sync_on_start")) SyncOnStart = kv["sync_on_start"] != "0";
            if (kv.ContainsKey("mic_guard")) MicGuard = kv["mic_guard"] == "1";
            LoadKnown("devices_play.txt", KnownPlay);
            LoadKnown("devices_mic.txt", KnownMic);
            if (kv.ContainsKey("roles"))
            {
                var list = new List<int>();
                foreach (string p in kv["roles"].Split(','))
                {
                    int x;
                    if (int.TryParse(p.Trim(), out x)) list.Add(x);
                }
                if (list.Count > 0) Roles = list.ToArray();
            }
        }

        public void Save()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# HeadsetAudioSwitch config");
            sb.AppendLine("headset_id=" + (HeadsetId ?? ""));
            sb.AppendLine("headset_name=" + (HeadsetName ?? ""));
            sb.AppendLine("speaker_id=" + (SpeakerId ?? ""));
            sb.AppendLine("speaker_name=" + (SpeakerName ?? ""));
            sb.AppendLine("mic_enabled=" + (MicEnabled ? "1" : "0"));
            sb.AppendLine("headset_mic_id=" + (HeadsetMicId ?? ""));
            sb.AppendLine("headset_mic_name=" + (HeadsetMicName ?? ""));
            sb.AppendLine("speaker_mic_id=" + (SpeakerMicId ?? ""));
            sb.AppendLine("speaker_mic_name=" + (SpeakerMicName ?? ""));
            sb.AppendLine("poll_ms=" + PollMs);
            sb.AppendLine("sync_on_start=" + (SyncOnStart ? "1" : "0"));
            sb.AppendLine("mic_guard=" + (MicGuard ? "1" : "0"));
            sb.AppendLine("roles=" + string.Join(",", Roles));
            sb.AppendLine("fingerprint=" + (Fingerprint ?? ""));
            File.WriteAllText(Path.Combine(root, "config.ini"), sb.ToString(), Encoding.UTF8);
            SaveKnown("devices_play.txt", KnownPlay);
            SaveKnown("devices_mic.txt", KnownMic);
        }

        void LoadKnown(string file, List<Device> list)
        {
            try
            {
                string p = Path.Combine(root, file);
                if (!File.Exists(p)) return;
                foreach (string line in File.ReadAllLines(p, Encoding.UTF8))
                {
                    int i = line.IndexOf('|');
                    if (i <= 0) continue;
                    string id = line.Substring(0, i).Trim();
                    string nm = line.Substring(i + 1).Trim();
                    if (id.Length == 0 || nm.Length == 0) continue;
                    if (list.Exists(d => d.Id == id)) continue;
                    // 旧清单里可能已经积累了一批同名的历史 ID，加载时顺手压成一条
                    var dup = list.Find(d => d.Name == nm);
                    if (dup != null) { dup.Id = id; continue; }
                    list.Add(new Device { Id = id, Name = nm });
                }
            }
            catch { }
        }

        void SaveKnown(string file, List<Device> list)
        {
            try
            {
                var sb2 = new StringBuilder();
                // 只保留最近出现过的若干项，避免清单无限增长
                int skip = list.Count > 40 ? list.Count - 40 : 0;
                for (int i = skip; i < list.Count; i++)
                    sb2.AppendLine(list[i].Id + "|" + list[i].Name);
                File.WriteAllText(Path.Combine(root, file), sb2.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        // 只把设备清单落盘（刷新设备时调用，不动 config.ini）
        public void SaveKnownOnly()
        {
            SaveKnown("devices_play.txt", KnownPlay);
            SaveKnown("devices_mic.txt", KnownMic);
        }

        public static Device FindDevice(string id, string name, List<Device> devs)
        {
            if (devs == null) return null;
            foreach (Device d in devs) if (d.Id == id) return d;
            foreach (Device d in devs) if (d.Name == name) return d;
            if (!string.IsNullOrEmpty(name))
                foreach (Device d in devs) if (d.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) return d;
            return null;
        }

        public static string CalcFingerprint(List<Device> devs)
        {
            var ids = new List<string>();
            foreach (Device d in devs) if (d.IsUsb) ids.Add(d.Id);
            ids.Sort();
            return string.Join("|", ids.ToArray());
        }
    }

    public static class Audio
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMEnum { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int flow, int mask, out IntPtr coll);
            int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice dev);
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice dev);
            int RegisterEndpointNotificationCallback(IntPtr cb);
            int UnregisterEndpointNotificationCallback(IntPtr cb);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
            int OpenPropertyStore(int access, out IntPtr store);
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            int GetState(out int state);
        }

        [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
        class PolCfg { }

        [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string n, IntPtr p);
            [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string n, bool d, IntPtr p);
            [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string n);
            [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string n, IntPtr f, IntPtr m);
            [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string n, bool d, IntPtr a, IntPtr b);
            [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string n, IntPtr p);
            [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string n, IntPtr p);
            [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string n, IntPtr p);
            [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string n, bool f, IntPtr k, IntPtr v);
            [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string n, bool f, IntPtr k, IntPtr v);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string n, int r);
            [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string n, bool v);
        }

        public static string GetDefault(int role, bool capture)
        {
            try
            {
                var en = (IMMDeviceEnumerator)(new MMEnum());
                IMMDevice dev;
                if (en.GetDefaultAudioEndpoint(capture ? 1 : 0, role, out dev) != 0) return null;
                string id;
                dev.GetId(out id);
                return id;
            }
            catch { return null; }
        }

        public static int SetDefault(string id, int role)
        {
            try
            {
                var pc = (IPolicyConfig)(new PolCfg());
                return pc.SetDefaultEndpoint(id, role);
            }
            catch { return -999; }
        }

        // ===== 录音会话检测：判断麦克风是否正被某个应用使用 =====
        // oopz 这类语音软件把播放和录音绑在同一条音频链上，通话中切录音设备会让它整条断掉，
        // 表现就是“切完之后没声音，必须重启软件”。所以通话中要跳过麦克风切换。
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionManager2
        {
            int GetAudioSessionControl(IntPtr audioSessionGuid, int streamFlags, out IntPtr sessionControl);
            int GetSimpleAudioVolume(IntPtr audioSessionGuid, int streamFlags, out IntPtr audioVolume);
            int GetSessionEnumerator(out IAudioSessionEnumerator enumerator);
            int RegisterSessionNotification(IntPtr notification);
            int UnregisterSessionNotification(IntPtr notification);
            int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr cb);
            int UnregisterDuckNotification(IntPtr cb);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionEnumerator
        {
            int GetCount(out int count);
            int GetSession(int index, out IAudioSessionControl session);
        }

        [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl
        {
            int GetState(out int state);   // 0=Inactive 1=Active 2=Expired
            int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr guid);
            int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
            int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr guid);
            int GetGroupingParam(out Guid guid);
            int SetGroupingParam(ref Guid guid, IntPtr ctx);
            int RegisterAudioSessionNotification(IntPtr cb);
            int UnregisterAudioSessionNotification(IntPtr cb);
        }

        // 默认录音设备上是否有正在活动（通话中）的会话
        public static bool IsMicInUse()
        {
            return ActiveSessionCount() >= 2;
        }

        // 默认录音设备上处于 Active 状态的会话数。
        // 实测：没有通话时就有 1 个常驻 Active 会话（系统/虚拟会话），
        // oopz 进语音后会变成 2 个。所以 >=2 可视为“确实有人在用麦克风”。
        // 这条判断不依赖峰值，也不会被底噪误触发
        public static int ActiveSessionCount()
        {
            try
            {
                var en = (IMMDeviceEnumerator)(new MMEnum());
                IMMDevice dev;
                if (en.GetDefaultAudioEndpoint(1, 0, out dev) != 0) return 0;   // eCapture, eConsole
                Guid iid = typeof(IAudioSessionManager2).GUID;
                object o;
                if (dev.Activate(ref iid, 1, IntPtr.Zero, out o) != 0 || o == null) return 0;
                var mgr = (IAudioSessionManager2)o;
                IAudioSessionEnumerator sessions;
                if (mgr.GetSessionEnumerator(out sessions) != 0 || sessions == null) return 0;
                int count;
                if (sessions.GetCount(out count) != 0) return 0;
                int active = 0;
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl ctl;
                    if (sessions.GetSession(i, out ctl) != 0 || ctl == null) continue;
                    int state;
                    if (ctl.GetState(out state) != 0) continue;
                    if (state == 1) active++;
                }
                return active;
            }
            catch { return 0; }
        }

        // 默认录音设备的当前输入峰值（0~1）。用来判断是否真的在收音
        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioMeterInformation
        {
            int GetPeakValue(out float peak);
            int GetMeteringChannelCount(out int count);
            int GetChannelsPeakValues(int count, [Out] float[] peaks);
            int QueryHardwareSupport(out int mask);
        }

        public static float MicPeak()
        {
            try
            {
                var en = (IMMDeviceEnumerator)(new MMEnum());
                IMMDevice dev;
                if (en.GetDefaultAudioEndpoint(1, 0, out dev) != 0) return -1f;
                Guid iid = typeof(IAudioMeterInformation).GUID;
                object o;
                if (dev.Activate(ref iid, 1, IntPtr.Zero, out o) != 0 || o == null) return -1f;
                float peak;
                if (((IAudioMeterInformation)o).GetPeakValue(out peak) != 0) return -1f;
                return peak;
            }
            catch { return -1f; }
        }

        // 统计活动会话数（用于日志）
        public static int ActiveMicSessions()
        {
            int n = 0;
            try
            {
                var en = (IMMDeviceEnumerator)(new MMEnum());
                IMMDevice dev;
                if (en.GetDefaultAudioEndpoint(1, 0, out dev) != 0) return 0;
                Guid iid = typeof(IAudioSessionManager2).GUID;
                object o;
                if (dev.Activate(ref iid, 1, IntPtr.Zero, out o) != 0 || o == null) return 0;
                var mgr = (IAudioSessionManager2)o;
                IAudioSessionEnumerator sessions;
                if (mgr.GetSessionEnumerator(out sessions) != 0 || sessions == null) return 0;
                int count;
                if (sessions.GetCount(out count) != 0) return 0;
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl ctl;
                    if (sessions.GetSession(i, out ctl) != 0 || ctl == null) continue;
                    int state;
                    if (ctl.GetState(out state) == 0 && state == 1) n++;
                }
            }
            catch { }
            return n;
        }

        public static List<Device> EnumDevices(bool capture)
        {
            var list = new List<Device>();
            string subKey = capture
                ? @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture"
                : @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";
            string prefix = capture ? "{0.0.1.00000000}." : "{0.0.0.00000000}.";
            try
            {
                using (RegistryKey rk = Registry.LocalMachine.OpenSubKey(subKey))
                {
                    if (rk == null) return list;
                    foreach (string sub in rk.GetSubKeyNames())
                    {
                        using (RegistryKey k = rk.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            object st = k.GetValue("DeviceState");
                            if (st == null || (int)st != 1) continue;
                            using (RegistryKey props = k.OpenSubKey("Properties"))
                            {
                                string name = props == null ? null : (props.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6") as string);
                                string devPath = props == null ? null : (props.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},2") as string);
                                if (string.IsNullOrEmpty(name)) continue;
                                list.Add(new Device
                                {
                                    Id = prefix + sub,
                                    Name = name,
                                    IsUsb = devPath != null && devPath.Contains("USB\\"),
                                    IsCapture = capture
                                });
                            }
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        public static bool SwitchTo(Device target, int[] roles)
        {
            if (target == null) return false;
            string cur = GetDefault(0, target.IsCapture);
            if (cur == target.Id) return true;
            foreach (int r in roles) SetDefault(target.Id, r);
            // 轮询确认，切换生效就立刻返回（通常 10~40ms），不必固定死等
            for (int i = 0; i < 30; i++)
            {
                if (GetDefault(0, target.IsCapture) == target.Id) return true;
                Thread.Sleep(10);
            }
            return GetDefault(0, target.IsCapture) == target.Id;
        }
    }

    public static class Dongle
    {
        const uint GENERIC_READ = 0x80000000;
        const uint GENERIC_WRITE = 0x40000000;
        const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        const uint OPEN_EXISTING = 3;
        const int ERROR_IO_PENDING = 997;

        [StructLayout(LayoutKind.Sequential)]
        struct OVERLAPPED
        {
            public IntPtr Internal;
            public IntPtr InternalHigh;
            public int Offset;
            public int OffsetHigh;
            public IntPtr hEvent;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDP_CAPS
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort a, b, c, d, e, f, g, h, i, j, k;
        }

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr p, int f);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr h, IntPtr di, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA d);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr h, ref SP_DEVICE_INTERFACE_DATA d, IntPtr det, int sz, out int req, IntPtr info);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiDestroyDeviceInfoList(IntPtr h);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, ref HIDP_CAPS c);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFile(string n, uint a, uint s, IntPtr sec, uint d, uint f, IntPtr t);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateEvent(IntPtr s, bool m, bool i, string n);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ResetEvent(IntPtr e);
        [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        // 读写各用独立 event：共用一个 event 时，“写完成”会误唤醒“读等待”，导致假超时
        // 缓冲区一律用非托管内存：P/Invoke 对托管数组的固定只覆盖调用期间，
        // 而 OVERLAPPED 异步 I/O 会在调用返回之后才真正读写。
        // 那段空窗里 GC 一旦移动托管数组，内核就会写进已失效的地址，
        // 造成托管堆损坏（CLR 内部错误 80131506 / 堆损坏 0xc0000374）
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(IntPtr h, IntPtr b, int l, out int r, IntPtr o);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(IntPtr h, IntPtr b, int l, out int w, IntPtr o);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetOverlappedResult(IntPtr h, IntPtr o, out int t, bool w);

        static IntPtr H = IntPtr.Zero;
        static IntPtr EvR = IntPtr.Zero, EvW = IntPtr.Zero;
        static IntPtr OvR = IntPtr.Zero, OvW = IntPtr.Zero;
        // 异步 I/O 的缓冲区必须是非托管内存，原因见上面 ReadFile 的注释
        static IntPtr RBufRaw = IntPtr.Zero;
        static IntPtr WBufRaw = IntPtr.Zero;
        static readonly byte[] RBuf = new byte[64];   // 托管副本，供业务逻辑读取
        static bool RPending = false;
        static int RLen = 0;
        static int Seq = 0;
        static string Path = null;
        public static string CurrentPath { get { return Path; } }

        // I/O 完成后把非托管缓冲同步到托管副本
        static void SyncRBuf(int n)
        {
            if (n > 0 && RBufRaw != IntPtr.Zero)
                Marshal.Copy(RBufRaw, RBuf, 0, n > 64 ? 64 : n);
        }

        // 返回所有候选路径：幽灵/半死接口也会被枚举出来，必须逐个试到能通为止
        public static string LastEnumInfo = "";
        public static List<string> FindAll(uint vid, uint pid, uint usagePage, uint usage)
        {
            var exact = new List<string>();
            var loose = new List<string>();
            int totalHid = 0, vidPidHit = 0;
            Guid hidGuid; HidD_GetHidGuid(out hidGuid);
            IntPtr set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, 0x12);
            if (set == (IntPtr)(-1)) { LastEnumInfo = "SetupDiGetClassDevs 失败"; return exact; }
            var did = new SP_DEVICE_INTERFACE_DATA();
            did.cbSize = Marshal.SizeOf(did);
            bool x64 = IntPtr.Size == 8;
            for (int i = 0; ; i++)
            {
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref did)) break;
                totalHid++;
                int req = 0;
                SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out req, IntPtr.Zero);
                if (req <= 0) continue;
                IntPtr buf = Marshal.AllocHGlobal(req);
                Marshal.WriteInt32(buf, x64 ? 8 : 6);
                bool ok = SetupDiGetDeviceInterfaceDetail(set, ref did, buf, req, out req, IntPtr.Zero);
                string p = ok ? Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4)) : null;
                Marshal.FreeHGlobal(buf);
                if (p == null) continue;
                if (p.ToLowerInvariant().IndexOf(string.Format("vid_{0:x4}&pid_{1:x4}", vid, pid)) < 0) continue;
                vidPidHit++;
                IntPtr h = CreateFile(p, GENERIC_READ | GENERIC_WRITE, 3, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (h == (IntPtr)(-1)) h = CreateFile(p, GENERIC_READ, 3, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (h == (IntPtr)(-1)) continue;
                var caps = new HIDP_CAPS();
                IntPtr pp;
                bool gotCaps = false;
                if (HidD_GetPreparsedData(h, out pp))
                {
                    gotCaps = HidP_GetCaps(pp, ref caps) >= 0;
                    HidD_FreePreparsedData(pp);
                }
                CloseHandle(h);
                if (gotCaps && caps.UsagePage == usagePage && caps.Usage == usage) exact.Add(p);
                // 开机自启时驱动可能还没就绪，取不到描述符（caps 全是 0）。
                // 这种情况也纳入候选，交给 Open 之后的实际通信去验证，
                // 否则会一直「未枚举到接收器」
                else if (!gotCaps || caps.UsagePage == 0) loose.Add(p);
            }
            SetupDiDestroyDeviceInfoList(set);
            LastEnumInfo = "HID接口=" + totalHid + " 同VID/PID=" + vidPidHit
                         + " 精确=" + exact.Count + " 待验证=" + loose.Count;
            exact.AddRange(loose);
            return exact;
        }

        public static bool Open(string path)
        {
            Close();
            if (path == null) return false;
            Path = path;
            IntPtr h = CreateFile(Path, GENERIC_READ | GENERIC_WRITE, 3, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (h == (IntPtr)(-1)) h = CreateFile(Path, GENERIC_READ, 3, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (h == (IntPtr)(-1)) { Path = null; return false; }
            H = h;
            EvR = CreateEvent(IntPtr.Zero, true, false, null);
            EvW = CreateEvent(IntPtr.Zero, true, false, null);
            OvR = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(OVERLAPPED)));
            OvW = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(OVERLAPPED)));
            RBufRaw = Marshal.AllocHGlobal(64);
            WBufRaw = Marshal.AllocHGlobal(64);
            RPending = false;
            RLen = 0;
            if (EvR == IntPtr.Zero || EvW == IntPtr.Zero) { Close(); return false; }
            return true;
        }

        public static void Close()
        {
            // 直接关句柄即可作废挂起的 I/O；绝不能 CancelIo，那会让接收器的读管道假死
            if (H != IntPtr.Zero) { try { CloseHandle(H); } catch { } H = IntPtr.Zero; }
            if (EvR != IntPtr.Zero) { try { CloseHandle(EvR); } catch { } EvR = IntPtr.Zero; }
            if (EvW != IntPtr.Zero) { try { CloseHandle(EvW); } catch { } EvW = IntPtr.Zero; }
            // 这里绝不 FreeHGlobal 释放 OVERLAPPED 和 I/O 缓冲。
            // 内核可能仍会回写这些内存，提前释放会造成堆损坏(0xc0000374)或
            // CLR 内部错误(80131506)。每次泄漏约 192 字节，可忽略
            OvR = IntPtr.Zero;
            OvW = IntPtr.Zero;
            RBufRaw = IntPtr.Zero;
            WBufRaw = IntPtr.Zero;
            RPending = false;
            RLen = 0;
        }

        // 关闭前排空一次：有挂起读时不做任何事（排空本身就要发查询，只会添乱）
        public static void Drain(int ms)
        {
            if (H == IntPtr.Zero) return;
            QueryLink(ms);
        }

        // 持久挂起读：超时时不取消 I/O，让这次读继续挂着等下一个报文
        static void ArmRead()
        {
            if (RPending || H == IntPtr.Zero || OvR == IntPtr.Zero || EvR == IntPtr.Zero || RBufRaw == IntPtr.Zero) return;
            var ov = new OVERLAPPED();
            ov.hEvent = EvR;
            Marshal.StructureToPtr(ov, OvR, false);
            ResetEvent(EvR);
            RLen = 0;
            int r;
            if (!ReadFile(H, RBufRaw, 64, out r, OvR))
            {
                if (Marshal.GetLastWin32Error() == ERROR_IO_PENDING) { RPending = true; return; }
                RLen = -1;
                return;
            }
            SyncRBuf(r);
            RLen = r;
        }

        static bool ReadRaw(int ms)
        {
            if (H == IntPtr.Zero || EvR == IntPtr.Zero || OvR == IntPtr.Zero) return false;
            ArmRead();
            if (RPending)
            {
                if (WaitForSingleObject(EvR, (uint)ms) != 0) return false;
                int n;
                if (!GetOverlappedResult(H, OvR, out n, false)) { RPending = false; RLen = -1; return false; }
                RPending = false;
                SyncRBuf(n);
                RLen = n;
            }
            return RLen > 0;
        }

        static ushort Crc16(byte[] d)
        {
            ushort c = 0;
            for (int i = 0; i < d.Length; i++)
            {
                c ^= (ushort)(d[i] << 8);
                for (int b = 0; b < 8; b++)
                {
                    if ((c & 0x8000) != 0) c = (ushort)((c << 1) ^ 0x1021);
                    else c = (ushort)(c << 1);
                }
            }
            return c;
        }

        static bool WriteFrame(byte[] f, int timeoutMs)
        {
            if (H == IntPtr.Zero || EvW == IntPtr.Zero || OvW == IntPtr.Zero || WBufRaw == IntPtr.Zero) return false;
            byte[] buf = new byte[64];
            Array.Copy(f, buf, 64);
            Marshal.Copy(buf, 0, WBufRaw, 64);   // 写入非托管缓冲，避免异步期间被 GC 移动
            var ov = new OVERLAPPED(); ov.hEvent = EvW;
            Marshal.StructureToPtr(ov, OvW, false);
            ResetEvent(EvW);
            int w;
            if (!WriteFile(H, WBufRaw, 64, out w, OvW))
            {
                int err = Marshal.GetLastWin32Error();
                if (err != ERROR_IO_PENDING) return false;
                if (WaitForSingleObject(EvW, (uint)timeoutMs) != 0)
                {
                    // 写挂起未完成。OVERLAPPED 和缓冲都不能再用：内核稍后还会读写它们，
                    // 若下次复用会互相踩踏。弃用旧块（不释放），换新的
                    OvW = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(OVERLAPPED)));
                    WBufRaw = Marshal.AllocHGlobal(64);
                    return false;
                }
                if (!GetOverlappedResult(H, OvW, out w, false)) return false;
            }
            return true;
        }

        // 链路值在回包 d[26]，命令回显 0xE6 在 d[25]；bit 0x08 = 耳机在线
        public static string LastDiag = "尚未查询";
        public static bool WriteFailed = false;   // 写失败通常意味着设备真的不在了

        public static bool HasPendingRead { get { return RPending; } }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA did, StringBuilder id, int size, out int req);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA did);
        [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsByEnum(ref Guid g, string enumerator, IntPtr parent, int flags);
        // 只让 PnP 重新枚举这个节点，比 pnputil 的“先停后启”轻得多
        [DllImport("cfgmgr32.dll", SetLastError = true)]
        static extern int CM_Reenumerate_DevNode(uint dnDevInst, uint ulFlags);

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }

        // 必须是父级复合设备（USB\VID_1532&PID_0555\<实例>），
        // 带 &MI_ 的是子接口，重启它不会让接收器重新枚举
        public static bool FindUsbDevice(out string instanceId, out uint devInst)
        {
            instanceId = null;
            devInst = 0;
            Guid anyClass = Guid.Empty;
            IntPtr set = SetupDiGetClassDevsByEnum(ref anyClass, "USB", IntPtr.Zero, 0x2 | 0x4);  // PRESENT | ALLCLASSES
            if (set == (IntPtr)(-1)) return false;
            var did = new SP_DEVINFO_DATA();
            did.cbSize = Marshal.SizeOf(did);
            for (int i = 0; ; i++)
            {
                if (!SetupDiEnumDeviceInfo(set, i, ref did)) break;
                var sb = new StringBuilder(512);
                int req;
                if (!SetupDiGetDeviceInstanceId(set, ref did, sb, 512, out req)) continue;
                string id = sb.ToString();
                if (id.StartsWith("USB\\VID_1532&PID_0555\\", StringComparison.OrdinalIgnoreCase))
                {
                    instanceId = id;
                    devInst = (uint)did.DevInst;
                    break;
                }
            }
            SetupDiDestroyDeviceInfoList(set);
            return instanceId != null;
        }

        // 以管理员身份重新拉起本程序（GUI 进程没有控制台，不会闪黑窗）
        public static bool RestartDevice()
        {
            try
            {
                string exe = Application.ExecutablePath;
                var psi = new System.Diagnostics.ProcessStartInfo(exe, "--restart-dongle");
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                psi.WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden;
                System.Diagnostics.Process.Start(psi);
                return true;
            }
            catch { return false; }
        }

        // 被提权拉起后的实际动作
        public static string RestartDeviceNow()
        {
            string id;
            uint devInst;
            if (!FindUsbDevice(out id, out devInst)) return "没找到接收器实例";

            // 必须用 CM_REENUMERATE_NORMAL(0)：SYNCHRONOUS(1) 会同步等待重新枚举完成，
            // 设备不响应时会永久阻塞（实测把提权进程卡死，只能重启系统）
            int cr = CM_Reenumerate_DevNode(devInst, 0);
            if (cr == 0) return "OK 已发起重新枚举 " + id;

            // 退一步再试 pnputil（这台机器上通常要求重启系统，仅作兜底）
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("pnputil.exe", "/restart-device \"" + id + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                var p = System.Diagnostics.Process.Start(psi);
                string outp = p.StandardOutput.ReadToEnd();
                p.WaitForExit(10000);
                return "CM_Reenumerate 失败(0x" + cr.ToString("X") + ")，pnputil: " + outp.Trim();
            }
            catch (Exception ex)
            {
                return "CM_Reenumerate 失败(0x" + cr.ToString("X") + ")，pnputil 也失败：" + ex.Message;
            }
        }

        static string Hex8()
        {
            int n = RLen > 0 && RLen < 8 ? RLen : 8;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < n; i++) sb.Append(RBuf[i].ToString("X2")).Append(' ');
            return sb.ToString().Trim();
        }

        // ===== 单事务查询状态机 =====
        // 一次查询最多对应一个待读响应。只要读还挂着，就绝不发新查询：
        // 之前的实现每 500ms 调一次 QueryLink 都先 WriteFile，读挂起时会不断
        // 往设备的 Set_Report 队列塞新查询，导致响应错位/积压。
        public static int QueryLink(int timeoutMs)
        {
            Seq = (Seq % 127) + 1;
            byte seq = (byte)Seq;
            byte[] f = new byte[64];
            f[0] = 0x02; f[1] = 0x80; f[2] = 6;
            f[5] = 0x50; f[6] = 0x41; f[7] = 0x0E; f[8] = seq; f[9] = 1; f[10] = 0xE6;
            ushort crc = Crc16(f);
            f[3] = (byte)(crc & 0xFF);
            f[4] = (byte)(crc >> 8);
            if (!WriteFrame(f, 900)) { WriteFailed = true; LastDiag = "写帧失败"; return -1; }
            WriteFailed = false;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int loops = 0, lastLen = -1;
            string firstOdd = null;
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                int remain = (int)(timeoutMs - sw.ElapsedMilliseconds);
                if (remain < 20) break;
                loops++;
                if (!ReadRaw(Math.Min(remain, 300))) { lastLen = RLen; continue; }
                lastLen = RLen;
                // 只认“命令回声 0xE6”，不再校验序号：一旦有一条响应迟到，序号就会永久错位
                if (RLen >= 28 && RBuf[0] == 0x02 && RBuf[12] == 0x0E && RBuf[25] == 0xE6)
                {
                    LastDiag = "正常 len=" + RLen;
                    return RBuf[26];
                }
                if (firstOdd == null) firstOdd = "len=" + RLen + " head=" + Hex8();
            }
            LastDiag = "超时 loops=" + loops + " lastLen=" + lastLen + (RPending ? " 读仍挂起" : " 读未挂起")
                     + (firstOdd != null ? " 首包" + firstOdd : "");
            return -1;
        }
    }

    public class Worker
    {
        public volatile bool Running = true;
        public volatile bool Paused = false;
        public HeadsetState State = HeadsetState.Unknown;
        public volatile HeadsetState Forced = HeadsetState.Unknown;
        public bool IsHeadsetOutput = false;
        // 当前麦克风设备「空闲时」的 Active 会话数基线，-1 表示还没学到
        int micBaseline = -1;

        Config cfg;
        public Action<HeadsetState, string> OnStateChanged;
        public Action<string> OnLog;
        public Action<bool> OnOutputChanged;
        public Action<string, string> OnObserve;   // (category, data) 观测数据回调

        public Worker(Config c) { cfg = c; }

        void Observe(string category, string data)
        {
            if (OnObserve != null)
                try { OnObserve(category, data); } catch { }
        }

        public void Run()
        {
            bool dongle = false;
            int lastRaw = -1, fail = 0;
            int lastObservedLink = -1;
            DateTime noReplySince = DateTime.MinValue;
            HeadsetState applied = HeadsetState.Unknown;
            bool firstSync = true;   // 启动后是否还没做过首次同步
            bool everRead = false;   // 本进程是否成功读到过数据
            int coldRetry = 0;       // 冷启动阶段的重连次数
            DateTime lastColdRetry = DateTime.MinValue;
            while (Running)
            {
                try
                {
                    if (Paused) { Thread.Sleep(300); continue; }

                    if (!dongle)
                    {
                        dongle = Connect();
                        if (!dongle)
                        {
                            SetState(HeadsetState.NoDongle, "未检测到接收器：请确认 USB 已插好（仍在重试）");
                            Thread.Sleep(3000);
                            continue;
                        }
                        fail = 0; lastRaw = -1; lastObservedLink = -1;
                        // 刚打开句柄时设备可能还在上一次关闭的恢复期，
                        // 立刻查询容易读空，留一点时间给它归位
                        Thread.Sleep(600);
                    }

                    int v = Dongle.QueryLink(600);
                    if (v < 0)
                    {
                        if (fail == 0) noReplySince = DateTime.Now;
                        fail++;
                        if (Dongle.WriteFailed)
                        {
                            // 写都写不进去，说明设备真的不在了，重建连接才有意义
                            Log("写入失败，接收器可能已拔出，重建连接");
                            Dongle.Close();
                            dongle = false;
                            fail = 0;
                        }
                        else
                        {
                            // 读超时一般不重连：实测运行中重连无效，而且频繁 Close/Open 会把内核的
                            // HID 读写队列搞卡，之后新句柄也接不上。保持句柄继续读，
                            // 等设备事件（耳机开关机 / 拔插）自然唤醒。
                            //
                            // 但「冷启动」是例外：开机自启时打开的句柄常常是无效的，
                            // 表现就是从进程启动起一次都没读到过。这种情况重连有效。
                            // 最多试 3 次（间隔 10/15/20 秒，总计约 45 秒），之后交给设备事件。
                            // 间隔不宜太长：开机后要尽快把声音放出来，不能让人干等一分半
                            if (!everRead && coldRetry < 3)
                            {
                                double waitSec = coldRetry == 0 ? 10 : (coldRetry == 1 ? 15 : 20);
                                if ((DateTime.Now - lastColdRetry).TotalSeconds >= waitSec)
                                {
                                    coldRetry++;
                                    lastColdRetry = DateTime.Now;
                                    Log("启动后一直读不到数据，重建连接（第 " + coldRetry + " 次）");
                                    Dongle.Close();
                                    dongle = false;
                                    fail = 0;
                                    lastRaw = -1;
                                }
                            }
                            if ((DateTime.Now - noReplySince).TotalSeconds >= 30)
                            {
                                // 冷启动阶段，重连 3 次都没救回来：
                                // 按「耳机未开机」处理，切到音响。
                                // 理由：开机后接收器固件不响应时，耳机大概率还没开，
                                // 让声音先走音响是对的；戴上耳机开关一次就会恢复识别。
                                // 运行中失联（曾读到过）不走这条路，避免正在听的时候声音被抢走
                                if (!everRead && coldRetry >= 3)
                                {
                                    SetState(HeadsetState.Offline, "接收器已插，读不到耳机状态（按未开机处理）：开关一次耳机即可恢复识别");
                                    if (Forced == HeadsetState.Unknown && applied != HeadsetState.Offline)
                                    {
                                        applied = HeadsetState.Offline;
                                        if (firstSync && !cfg.SyncOnStart)
                                            Log("启动时不切换（sync_on_start=0），仅记录状态：耳机离线（按未开机处理）");
                                        else
                                            ApplyGroup(HeadsetState.Offline);
                                        firstSync = false;
                                    }
                                }
                                else
                                    SetState(HeadsetState.NotResponding, "接收器已插好，但读不到耳机状态：开关一次耳机或拔插接收器");
                            }
                            else
                                SetState(HeadsetState.NotResponding, "接收器无回包，正在继续尝试…");
                        }
                        Thread.Sleep(cfg.PollMs);
                        continue;
                    }
                    fail = 0;
                    noReplySince = DateTime.MinValue;
                    everRead = true;   // 句柄有效，以后失联就交给设备事件唤醒
                    int r = (v & 8) != 0 ? 1 : 0;
                    // 链路值变化时才记录原始值，避免每 500ms 刷屏（用于观察设备状态稳定性）
                    if (v != lastObservedLink)
                    {
                        lastObservedLink = v;
                        Observe("link", v.ToString());
                    }

                    if (r != lastRaw)
                    {
                        // 疑似变化：100ms 后立即复核一次，挡住开关机瞬间的抖动
                        Thread.Sleep(100);
                        int v2 = Dongle.QueryLink(600);
                        if (v2 >= 0 && ((v2 & 8) != 0 ? 1 : 0) == r)
                        {
                            lastRaw = r;
                            HeadsetState st = r == 1 ? HeadsetState.Online : HeadsetState.Offline;
                            SetState(st, "链路值 0x" + v.ToString("X2") + "（已复核）");
                            if (Forced == HeadsetState.Unknown && applied != st)
                            {
                                applied = st;
                                if (firstSync && !cfg.SyncOnStart)
                                {
                                    // 启动时不打断当前输出，只把状态记下来，等真正开关耳机再响应
                                    Log("启动时不切换（sync_on_start=0），仅记录状态："
                                        + (st == HeadsetState.Online ? "耳机在线" : "耳机离线"));
                                }
                                else
                                {
                                    ApplyGroup(st);
                                    // 注意：切换后不要关句柄重连。接收器重配期间关句柄是把它推向不响应期的
                                    // 主要诱因之一，保持句柄、继续查询反而更容易恢复
                                }
                                firstSync = false;
                            }
                        }
                    }
                    else
                    {
                        SetState(r == 1 ? HeadsetState.Online : HeadsetState.Offline,
                                 "链路值 0x" + v.ToString("X2"));
                    }

                    TrackOutput();
                    Thread.Sleep(cfg.PollMs);
                }
                catch (Exception ex)
                {
                    // 轮询线程绝不能死：出任何异常都重建连接继续跑
                    try { Log("轮询异常：" + ex.Message); } catch { }
                    try { Dongle.Drain(600); } catch { }
                    try { Dongle.Close(); } catch { }
                    dongle = false;
                    fail = 0;
                    Thread.Sleep(2000);
                }
            }
            // 退出前先排空挂起读再关句柄，否则取消 I/O 会让接收器假死。
            // 排空两次、中间留间隔：接收器是「发完回复等主机读」的状态机，
            // 只做一次容易在它正要发下一包时关句柄，导致它停在等主机读的状态
            try { Dongle.Drain(800); } catch { }
            Thread.Sleep(400);
            try { Dongle.Drain(800); } catch { }
            Thread.Sleep(200);
            Dongle.Close();
        }

        void TrackOutput()
        {
            string def = Audio.GetDefault(0, false);
            bool isHead = (def != null && def == cfg.HeadsetId);
            if (isHead != IsHeadsetOutput)
            {
                IsHeadsetOutput = isHead;
                if (OnOutputChanged != null) OnOutputChanged(isHead);
            }
        }

        string lastDetail = null;
        void SetState(HeadsetState st, string d)
        {
            if (st != State || d != lastDetail)
            {
                State = st;
                lastDetail = d;
                if (OnStateChanged != null) OnStateChanged(st, d);
            }
        }

        public void Force(HeadsetState group)
        {
            Forced = group;
            ApplyPlayback(group);
            ApplyMic(group, true);   // 手动固定：麦克风也强制生效
            if (OnLog != null) OnLog("手动固定到" + (group == HeadsetState.Online ? "耳机组" : "音响组"));
        }

        // 临时切换一次：执行切换，但不改变自动跟随模式（Forced 保持不变）
        public void SwitchOnce(HeadsetState group)
        {
            ApplyPlayback(group);
            ApplyMic(group, true);   // 手动整体切换：麦克风也强制生效
            if (OnLog != null) OnLog("临时切到" + (group == HeadsetState.Online ? "耳机组" : "音响组") + "（自动跟随保持）");
        }

        // 只切播放
        public void SwitchPlaybackOnce(HeadsetState group)
        {
            ApplyPlayback(group);
            if (OnLog != null) OnLog("临时切播放到" + (group == HeadsetState.Online ? "耳机" : "音响") + "（自动跟随保持）");
        }

        // 只切麦克风
        public void SwitchMicOnce(HeadsetState group)
        {
            ApplyMic(group, true);   // 手动切换强制生效，不做通话检测
            if (OnLog != null) OnLog("临时切麦克风到" + (group == HeadsetState.Online ? "耳机麦" : "备用麦") + "（自动跟随保持）");
        }

        public void ResumeAuto()
        {
            Forced = HeadsetState.Unknown;
            if (OnLog != null) OnLog("已恢复自动跟随");
            if (State == HeadsetState.Online || State == HeadsetState.Offline) ApplyGroup(State);
        }

        public void ApplyNow()
        {
            HeadsetState g = Forced != HeadsetState.Unknown ? Forced : State;
            if (g == HeadsetState.Online || g == HeadsetState.Offline) ApplyGroup(g);
            else if (OnLog != null) OnLog("当前状态未知，无法切换");
        }

        void ApplyGroup(HeadsetState group)
        {
            ApplyPlayback(group);
            ApplyMic(group, false);   // 自动切换时保留通话保护
        }

        // 只负责播放输出
        void ApplyPlayback(HeadsetState group)
        {
            if (string.IsNullOrEmpty(cfg.HeadsetId) || string.IsNullOrEmpty(cfg.SpeakerId)) return;
            bool on = group == HeadsetState.Online;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var devs = Audio.EnumDevices(false);
            Device target = on
                ? Config.FindDevice(cfg.HeadsetId, cfg.HeadsetName, devs)
                : Config.FindDevice(cfg.SpeakerId, cfg.SpeakerName, devs);
            if (target == null) { Log("播放目标未找到，跳过"); return; }
            bool ok = Audio.SwitchTo(target, cfg.Roles);
            Log((ok ? "OK  播放 -> " : "FAIL 播放 -> ") + target.Name
                + " (" + sw.ElapsedMilliseconds + "ms)");
            Observe("切换", (on ? "耳机" : "音响") + "," + sw.ElapsedMilliseconds);
        }

        // 只负责麦克风输入。force=true 用于手动切换：跳过通话检测强制生效
        void ApplyMic(HeadsetState group, bool force)
        {
            if (!cfg.MicEnabled) return;
            bool on = group == HeadsetState.Online;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            int activeBefore = Audio.ActiveSessionCount();
            Observe("sessions", activeBefore.ToString());

            if (!force && cfg.MicGuard)
            {
                // 保护开启才做通话检测：会话判断 + 每设备自适应基线。
                // 实测不同设备空闲基线不同（Realtek 1 个、雷蛇麦 2 个），不能用固定阈值
                if (micBaseline >= 0 && activeBefore > micBaseline)
                {
                    // 复核一次：切换设备会让会话短暂重建，避免把抖动当成通话
                    Thread.Sleep(500);
                    int again = Audio.ActiveSessionCount();
                    Observe("sessions2", again.ToString());
                    if (again > micBaseline)
                    {
                        Log("保护生效：麦克风会话数 " + again + " 高于基线 " + micBaseline + "（通话中），跳过切换");
                        return;
                    }
                    Log("会话数瞬时升高（" + activeBefore + "→" + again + "），判定为抖动，继续切换");
                }
                // 基线还没建立时，用峰值兜底挡住明显强信号
                if (micBaseline < 0)
                {
                    float peak0 = 0f;
                    for (int i = 0; i < 5; i++)
                    {
                        float v = Audio.MicPeak();
                        if (v > peak0) peak0 = v;
                        Thread.Sleep(60);
                    }
                    Observe("peak", peak0.ToString("F3"));
                    if (peak0 > 0.3f)
                    {
                        Log("保护生效：麦克风峰值过高（" + peak0.ToString("F2") + "），跳过麦克风切换");
                        return;
                    }
                }
            }
            else if (force)
            {
                Log("手动切换麦克风：跳过通话检测");
            }

            var mics = Audio.EnumDevices(true);
            Device mic = on
                ? Config.FindDevice(cfg.HeadsetMicId, cfg.HeadsetMicName, mics)
                : Config.FindDevice(cfg.SpeakerMicId, cfg.SpeakerMicName, mics);
            if (mic == null) { Log("麦克风目标未找到，保持当前"); return; }
            bool ok = Audio.SwitchTo(mic, cfg.Roles);
            long cost = sw.ElapsedMilliseconds;
            int activeAfter = Audio.ActiveSessionCount();
            Log((ok ? "OK  麦克风 -> " : "FAIL 麦克风 -> ") + mic.Name
                + " (" + cost + "ms, 会话 " + activeBefore + "→" + activeAfter + ")");
            // 会话数减少说明有应用停止了使用麦克风：可能被这次切换打断，值得留意
            if (activeBefore >= 0 && activeAfter < activeBefore)
                Log("注意：切换后麦克风会话从 " + activeBefore + " 降到 " + activeAfter + "，可能有应用被中断");
            if (ok)
            {
                // 设备换了，空闲基线也可能不同（雷蛇麦空闲 2 个会话，Realtek 只有 1 个）。
                // 雷蛇驱动建立会话有延迟：切换后 400ms 可能只看到 1 个，十几秒后才变 2 个。
                // 所以采样 5 秒取最大值，避免把"驱动还没建好"的中间态当成基线
                int b = 0;
                for (int i = 0; i < 5; i++)
                {
                    Thread.Sleep(900);
                    int v = Audio.ActiveSessionCount();
                    if (v > b) b = v;
                }
                micBaseline = b;
                Log("麦克风会话基线更新为 " + micBaseline);
            }
        }

        void Log(string msg) { if (OnLog != null) OnLog(msg); }

        // 只负责把句柄打开；能不能回包交给主循环持续查询。
        // 绝不能因为“暂时没回包”就关掉重开：反复开关句柄会一直踩在设备的恢复期上。
        bool Connect()
        {
            List<string> cands = Dongle.FindAll(0x1532, 0x0555, 0xFF00, 0x0001);
            if (cands.Count == 0)
            {
                Log("未枚举到接收器接口（VID_1532&PID_0555）：" + Dongle.LastEnumInfo);
                return false;
            }
            for (int i = 0; i < cands.Count; i++)
            {
                string p = cands[i];
                if (!Dongle.Open(p))
                {
                    Log("接口打开失败 " + Short(p));
                    continue;
                }
                Log("已打开接收器 " + Short(p) + "（共 " + cands.Count + " 个候选）");
                return true;
            }
            Log("所有候选接口均打开失败（共 " + cands.Count + " 个）");
            return false;
        }

        static string Short(string path)
        {
            if (path == null) return "(null)";
            int i = path.IndexOf("#", StringComparison.Ordinal);
            if (i > 0 && i + 24 <= path.Length) return path.Substring(i + 1, 24);
            return path.Length <= 32 ? path : path.Substring(path.Length - 32);
        }
    }

    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(0xF5, 0xF6, 0xF8);
        public static readonly Color Card = Color.White;
        public static readonly Color Fg = Color.FromArgb(0x1B, 0x1B, 0x1B);
        public static readonly Color Sub = Color.FromArgb(0x5A, 0x5A, 0x5A);
        public static readonly Color Border = Color.FromArgb(0xE5, 0xE7, 0xEB);
        public static readonly Color Green = Color.FromArgb(0x16, 0xA3, 0x4A);
        public static readonly Color Gray = Color.FromArgb(0x9C, 0xA3, 0xAF);
        public static readonly Color Orange = Color.FromArgb(0xF5, 0x9E, 0x0B);
        public static readonly Color Blue = Color.FromArgb(0x3B, 0x82, 0xF6);
        public static readonly Font Body = new Font("Microsoft YaHei UI", 9F);
        public static readonly Font Title = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold);
        public static readonly Font Small = new Font("Microsoft YaHei UI", 8F);
    }

    class CardPanel : Panel
    {
        public CardPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            GraphicsPath gp = new GraphicsPath();
            int r = 10, d = r * 2;
            gp.AddArc(0, 0, d, d, 180, 90);
            gp.AddArc(Width - 1 - d, 0, d, d, 270, 90);
            gp.AddArc(Width - 1 - d, Height - 1 - d, d, d, 0, 90);
            gp.AddArc(0, Height - 1 - d, d, d, 90, 90);
            gp.CloseFigure();
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush b = new SolidBrush(Theme.Card)) e.Graphics.FillPath(b, gp);
            using (Pen p = new Pen(Theme.Border)) e.Graphics.DrawPath(p, gp);
        }
    }

    // 深色圆角卡片（托盘小窗用）
    class DarkCard : Panel
    {
        public Color Fill = Color.FromArgb(0x25, 0x29, 0x33);
        public Color Base = Color.FromArgb(0x1A, 0x1D, 0x24);
        public DarkCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Base;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            GraphicsPath gp = new GraphicsPath();
            int r = 12, d = r * 2;
            gp.AddArc(0, 0, d, d, 180, 90);
            gp.AddArc(Width - 1 - d, 0, d, d, 270, 90);
            gp.AddArc(Width - 1 - d, Height - 1 - d, d, d, 0, 90);
            gp.AddArc(0, Height - 1 - d, d, d, 90, 90);
            gp.CloseFigure();
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush b = new SolidBrush(Fill)) e.Graphics.FillPath(b, gp);
            gp.Dispose();
        }
    }

    // 圆角普通按钮（自绘，带 hover）
    class RoundButton : Control
    {
        public Color Fill = Color.FromArgb(0x30, 0x35, 0x42);
        public Color HoverFill = Color.FromArgb(0x3C, 0x43, 0x52);
        public Color TextColor = Color.FromArgb(0x8E, 0x95, 0xA5);
        public int Radius = 9;
        bool hover;

        public RoundButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                   | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var gp = RoundRect(0, 0, Width - 1, Height - 1, Radius))
            using (var b = new SolidBrush(hover ? HoverFill : Fill))
                g.FillPath(b, gp);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, TextColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        internal static GraphicsPath RoundRect(int x, int y, int w, int h, int r)
        {
            var gp = new GraphicsPath();
            int d = r * 2;
            gp.AddArc(x, y, d, d, 180, 90);
            gp.AddArc(x + w - d, y, d, d, 270, 90);
            gp.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            gp.AddArc(x, y + h - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }
    }

    // 图标按钮（自绘矢量图标：齿轮 / 退出）
    class IconButton : Control
    {
        public enum Kind { Gear, Exit }
        public Kind IconKind = Kind.Gear;
        public Color IconColor = Color.FromArgb(0xE8, 0xEA, 0xF0);
        public Color Fill = Color.FromArgb(0x2C, 0x31, 0x3D);
        public Color HoverFill = Color.FromArgb(0x3C, 0x43, 0x52);
        bool hover;

        public IconButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                   | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(38, 38);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var gp = RoundButton.RoundRect(0, 0, Width - 1, Height - 1, 10))
            using (var b = new SolidBrush(hover ? HoverFill : Fill))
                g.FillPath(b, gp);

            using (var pen = new Pen(IconColor, 1.7f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                if (IconKind == Kind.Gear) DrawGear(g, pen);
                else DrawExit(g, pen);
            }
        }

        void DrawGear(Graphics g, Pen pen)
        {
            float cx = Width / 2f, cy = Height / 2f;
            float rIn = 5.4f, rOut = 9.2f;
            // 8 根齿
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4.0;
                float x1 = cx + (float)(Math.Cos(a) * (rIn + 0.6));
                float y1 = cy + (float)(Math.Sin(a) * (rIn + 0.6));
                float x2 = cx + (float)(Math.Cos(a) * rOut);
                float y2 = cy + (float)(Math.Sin(a) * rOut);
                g.DrawLine(pen, x1, y1, x2, y2);
            }
            // 内圈
            g.DrawEllipse(pen, cx - rIn, cy - rIn, rIn * 2, rIn * 2);
        }

        void DrawExit(Graphics g, Pen pen)
        {
            float cx = Width / 2f, cy = Height / 2f;
            // 门框（左侧，开口朝右）
            float left = cx - 8f, top = cy - 7f, right = cx - 2f, bottom = cy + 7f;
            g.DrawLine(pen, left, top, left, bottom);
            g.DrawLine(pen, left, top, right, top);
            g.DrawLine(pen, left, bottom, right, bottom);
            // 向右箭头
            g.DrawLine(pen, cx - 3f, cy, cx + 8f, cy);
            g.DrawLine(pen, cx + 3.5f, cy - 4.5f, cx + 8f, cy);
            g.DrawLine(pen, cx + 3.5f, cy + 4.5f, cx + 8f, cy);
        }
    }

    class Dot : Control
    {
        public Color Fill = Theme.Gray;
        public Dot()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            Size = new Size(14, 14);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush b = new SolidBrush(Fill)) e.Graphics.FillEllipse(b, 1, 1, 12, 12);
        }
    }

    // 禁用滚轮切换：鼠标悬停滚动会误改选中设备
    // OnMouseWheel 拦不住所有路径，这里用 WndProc 拦截 WM_MOUSEWHEEL 消息更彻底
    class NoWheelCombo : ComboBox
    {
        const int WM_MOUSEWHEEL = 0x020A;
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEWHEEL)
            {
                // 吞掉滚轮消息，不让它改变选中项
                return;
            }
            base.WndProc(ref m);
        }
    }

    public class MainForm : Form
    {
        Dot dot;
        Label lblState, lblDetail, lblSub2, lblMode, lblDirty;
        ComboBox cbHead, cbSpk, cbHeadMic, cbSpkMic;
        CheckBox chkMic, chkGuard, chkSyncOnStart;
        NumericUpDown numPoll;
        Button btnSave, btnRefresh, btnUpdate, btnModeAuto, btnModeFixHead, btnModeFixSpk;
        Config cfg;
        List<Device> playDevs, micDevs;
        public bool allowClose = false;
        bool dirty = false;            // 控件被改过但还没保存
        bool suppressDirty = false;    // 回填控件时抑制「脏」标记
        public Func<bool> SaveNow;     // 由 App 注入：执行保存，返回是否成功

        public void MarkClean() { dirty = false; }
        void MarkDirty() { if (!suppressDirty) dirty = true; }

        void HookDirty()
        {
            EventHandler h = delegate { MarkDirty(); };
            cbHead.SelectedIndexChanged += h;
            cbSpk.SelectedIndexChanged += h;
            cbHeadMic.SelectedIndexChanged += h;
            cbSpkMic.SelectedIndexChanged += h;
            chkMic.CheckedChanged += h;
            chkGuard.CheckedChanged += h;
            chkSyncOnStart.CheckedChanged += h;
            numPoll.ValueChanged += h;
        }

        public Action OnSave;
        public Action OnRefresh;
        public Action OnCheckUpdate;
        public Action<int> OnModeChanged;
        public Action<int> OnHotkey;

        const int HOTKEY_TOGGLE = 1;
        const int HOTKEY_AUTO = 2;
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public MainForm(Config cfg, List<Device> devices, List<Device> mics)
        {
            this.cfg = cfg;
            this.playDevs = devices;
            this.micDevs = mics;
            BuildUi();
            HookDirty();
        }

        public Device SelectedHeadset { get { return cbHead.SelectedItem as Device; } }
        public Device SelectedSpeaker { get { return cbSpk.SelectedItem as Device; } }
        public Device SelectedHeadsetMic { get { return cbHeadMic.SelectedItem as Device; } }
        public Device SelectedSpeakerMic { get { return cbSpkMic.SelectedItem as Device; } }
        public bool MicEnabled { get { return chkMic.Checked; } }
        public int PollMs { get { return (int)numPoll.Value; } }
        public bool SyncOnStart { get { return chkSyncOnStart.Checked; } }
        public bool MicGuardEnabled { get { return chkGuard.Checked; } }

        // 切换模式固定为「普通 + 通信」：覆盖日常应用与语音软件
        public int[] Roles { get { return new int[] { 0, 2 }; } }

        // 操作反馈提示行
        public void SetDirty(string msg, bool warn)
        {
            lblDirty.Text = msg;
            lblDirty.ForeColor = warn ? Theme.Orange : Theme.Green;
        }

        // 由外部（App）同步当前模式，更新按钮高亮
        public void SetModeIndex(int mode)
        {
            SetModeBtn(btnModeAuto, mode == 0);
            SetModeBtn(btnModeFixHead, mode == 1);
            SetModeBtn(btnModeFixSpk, mode == 2);
        }

        void SetModeBtn(Button b, bool active)
        {
            if (b == null) return;
            b.UseVisualStyleBackColor = false;
            b.BackColor = active ? Theme.Blue : Color.White;
            b.ForeColor = active ? Color.White : Theme.Sub;
            b.FlatAppearance.MouseOverBackColor = active ? Theme.Blue : Theme.Bg;
            b.FlatAppearance.MouseDownBackColor = active ? Theme.Blue : Theme.Bg;
        }

        void BuildUi()
        {
            Text = "耳机音频自动切换 v" + AppInfo.Version;
            ClientSize = new Size(520, 648);
            BackColor = Theme.Bg;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            // 用程序自身图标（exe 已注入），而不是系统默认图标
            try
            {
                Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (appIcon != null) Icon = appIcon;
            }
            catch { }

            var cardStatus = new CardPanel();
            cardStatus.Location = new Point(12, 12);
            cardStatus.Size = new Size(496, 92);
            Controls.Add(cardStatus);

            dot = new Dot();
            dot.Location = new Point(24, 38);
            cardStatus.Controls.Add(dot);

            lblState = new Label();
            lblState.Text = "初始化…";
            lblState.Font = Theme.Title;
            lblState.ForeColor = Theme.Fg;
            lblState.BackColor = Theme.Card;
            lblState.Location = new Point(48, 20);
            lblState.Size = new Size(280, 26);
            cardStatus.Controls.Add(lblState);

            lblMode = new Label();
            lblMode.Text = "自动跟随";
            lblMode.ForeColor = Theme.Green;
            lblMode.BackColor = Theme.Card;
            lblMode.Font = Theme.Small;
            lblMode.TextAlign = ContentAlignment.MiddleRight;
            lblMode.Location = new Point(330, 24);
            lblMode.Size = new Size(148, 20);
            cardStatus.Controls.Add(lblMode);

            lblDetail = new Label();
            lblDetail.ForeColor = Theme.Sub;
            lblDetail.BackColor = Theme.Card;
            lblDetail.Location = new Point(48, 48);
            lblDetail.Size = new Size(430, 18);
            cardStatus.Controls.Add(lblDetail);

            lblSub2 = new Label();
            lblSub2.ForeColor = Theme.Sub;
            lblSub2.BackColor = Theme.Card;
            lblSub2.Location = new Point(48, 67);
            lblSub2.Size = new Size(430, 18);
            cardStatus.Controls.Add(lblSub2);

            var cardPlay = new CardPanel();
            cardPlay.Location = new Point(12, 114);
            cardPlay.Size = new Size(496, 138);
            Controls.Add(cardPlay);

            MkLabel("播放 · 耳机（开机时切到这里）", new Point(24, 14), cardPlay);
            cbHead = MkCombo(new Point(24, 36), cardPlay);

            MkLabel("播放 · 音响（耳机关机时切回这里）", new Point(24, 74), cardPlay);
            cbSpk = MkCombo(new Point(24, 96), cardPlay);

            var cardMic = new CardPanel();
            cardMic.Location = new Point(12, 262);
            cardMic.Size = new Size(496, 184);
            Controls.Add(cardMic);

            chkMic = new CheckBox();
            chkMic.Text = "麦克风跟随（与播放独立处理）";
            chkMic.ForeColor = Theme.Fg;
            chkMic.BackColor = Theme.Card;
            chkMic.Location = new Point(24, 12);
            chkMic.Size = new Size(320, 22);
            chkMic.CheckedChanged += delegate { UpdateMicEnabled(); };
            cardMic.Controls.Add(chkMic);

            chkGuard = new CheckBox();
            chkGuard.Text = "通话时保护麦克风（检测到有人用麦克风就暂时不切）";
            chkGuard.ForeColor = Theme.Sub;
            chkGuard.BackColor = Theme.Card;
            chkGuard.Location = new Point(24, 34);
            chkGuard.Size = new Size(420, 22);
            chkGuard.Checked = cfg.MicGuard;
            cardMic.Controls.Add(chkGuard);

            MkLabel("麦克风 · 耳机", new Point(24, 64), cardMic);
            cbHeadMic = MkCombo(new Point(24, 86), cardMic);

            MkLabel("麦克风 · 备用", new Point(24, 124), cardMic);
            cbSpkMic = MkCombo(new Point(24, 146), cardMic);

            var cardAction = new CardPanel();
            cardAction.Location = new Point(12, 456);
            cardAction.Size = new Size(496, 180);
            Controls.Add(cardAction);

            MkLabel("轮询间隔", new Point(24, 16), cardAction);
            numPoll = new NumericUpDown();
            numPoll.Minimum = 200;
            numPoll.Maximum = 10000;
            numPoll.Increment = 100;
            int pm = cfg.PollMs;
            if (pm < 200) pm = 200;
            if (pm > 10000) pm = 10000;
            numPoll.Value = pm;
            numPoll.Location = new Point(96, 12);
            numPoll.Size = new Size(80, 26);
            cardAction.Controls.Add(numPoll);

            chkSyncOnStart = new CheckBox();
            chkSyncOnStart.Text = "启动时对齐设备";
            chkSyncOnStart.ForeColor = Theme.Fg;
            chkSyncOnStart.BackColor = Theme.Card;
            chkSyncOnStart.Location = new Point(200, 14);
            chkSyncOnStart.AutoSize = true;
            chkSyncOnStart.Checked = cfg.SyncOnStart;
            cardAction.Controls.Add(chkSyncOnStart);

            btnRefresh = MkButton("重新扫描设备", new Point(24, 52), new Size(150, 30), cardAction);
            btnRefresh.Click += delegate { if (OnRefresh != null) OnRefresh(); };

            btnSave = MkButton("保存全部设置", new Point(182, 52), new Size(150, 30), cardAction);
            btnSave.FlatAppearance.BorderSize = 0;
            btnSave.UseVisualStyleBackColor = false;
            btnSave.BackColor = Theme.Blue;
            btnSave.ForeColor = Color.White;
            btnSave.Click += delegate { if (OnSave != null) OnSave(); };

            // 检查更新：从 GitHub 发布仓库读取版本清单
            btnUpdate = MkButton("检查更新", new Point(340, 52), new Size(130, 30), cardAction);
            btnUpdate.Click += delegate { if (OnCheckUpdate != null) OnCheckUpdate(); };

            MkLabel("切换模式", new Point(24, 98), cardAction);

            btnModeAuto = MkButton("自动跟随", new Point(110, 94), new Size(96, 28), cardAction);
            btnModeAuto.Click += delegate { if (OnModeChanged != null) OnModeChanged(0); };

            btnModeFixHead = MkButton("固定耳机", new Point(210, 94), new Size(96, 28), cardAction);
            btnModeFixHead.Click += delegate { if (OnModeChanged != null) OnModeChanged(1); };

            btnModeFixSpk = MkButton("固定音响", new Point(310, 94), new Size(96, 28), cardAction);
            btnModeFixSpk.Click += delegate { if (OnModeChanged != null) OnModeChanged(2); };

            lblDirty = new Label();
            lblDirty.Text = "";
            lblDirty.ForeColor = Theme.Sub;
            lblDirty.BackColor = Theme.Card;
            lblDirty.Font = Theme.Small;
            lblDirty.Location = new Point(24, 132);
            lblDirty.Size = new Size(452, 18);
            cardAction.Controls.Add(lblDirty);

            Label sc = MkLabel("快捷键：Ctrl+Alt+F10 手动切组 · Ctrl+Alt+F11 回到自动跟随", new Point(24, 156), cardAction);
            sc.ForeColor = Theme.Sub;
            sc.Font = Theme.Small;

            RefreshDevices();
            chkMic.Checked = cfg.MicEnabled;
            UpdateMicEnabled();
        }

        Label MkLabel(string text, Point p, Control parent)
        {
            Label l = new Label();
            l.Text = text;
            l.ForeColor = Theme.Fg;
            l.BackColor = Theme.Card;
            l.Location = p;
            l.AutoSize = true;
            parent.Controls.Add(l);
            return l;
        }

        ComboBox MkCombo(Point p, Control parent)
        {
            ComboBox cb = new NoWheelCombo();
            cb.DropDownStyle = ComboBoxStyle.DropDownList;
            cb.Location = p;
            cb.Size = new Size(448, 26);
            parent.Controls.Add(cb);
            return cb;
        }

        Button MkButton(string text, Point p, Size s, Control parent)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = p;
            b.Size = s;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Theme.Border;
            parent.Controls.Add(b);
            return b;
        }

        void UpdateMicEnabled()
        {
            cbHeadMic.Enabled = chkMic.Checked;
            cbSpkMic.Enabled = chkMic.Checked;
            chkGuard.Enabled = chkMic.Checked;   // 不跟随麦克风就没必要做保护
        }

        public void RefreshDevices()
        {
            suppressDirty = true;   // 回填控件不算用户修改
            try
            {
                playDevs = Audio.EnumDevices(false);
            micDevs = Audio.EnumDevices(true);
            // 把本次枚举到的设备并入历史清单，之后即便离线也能出现在下拉框里
            MergeKnown(playDevs, cfg.KnownPlay);
            MergeKnown(micDevs, cfg.KnownMic);
            cfg.SaveKnownOnly();   // 立刻落盘，下次拔掉接收器也能列出这些设备

            Fill(cbHead, playDevs, cfg.KnownPlay, cfg.HeadsetId, cfg.HeadsetName);
            Fill(cbSpk, playDevs, cfg.KnownPlay, cfg.SpeakerId, cfg.SpeakerName);
            Fill(cbHeadMic, micDevs, cfg.KnownMic, cfg.HeadsetMicId, cfg.HeadsetMicName);
            Fill(cbSpkMic, micDevs, cfg.KnownMic, cfg.SpeakerMicId, cfg.SpeakerMicName);

            SelectCombo(cbHead, cfg.HeadsetId, cfg.HeadsetName);
            SelectCombo(cbSpk, cfg.SpeakerId, cfg.SpeakerName);
            SelectCombo(cbHeadMic, cfg.HeadsetMicId, cfg.HeadsetMicName);
            SelectCombo(cbSpkMic, cfg.SpeakerMicId, cfg.SpeakerMicName);
            // 复选框/数值也按配置回填，这样「丢弃修改」才能真正恢复原样
            chkMic.Checked = cfg.MicEnabled;
            chkGuard.Checked = cfg.MicGuard;
            chkSyncOnStart.Checked = cfg.SyncOnStart;
            try { numPoll.Value = cfg.PollMs; } catch { }
            UpdateMicEnabled();
            AutoSelect();
            }
            finally { suppressDirty = false; dirty = false; }
        }

        static void MergeKnown(List<Device> current, List<Device> known)
        {
            foreach (var d in current)
            {
                // 先按 ID 精确匹配
                var same = known.Find(k => k.Id == d.Id);
                if (same != null) { same.Name = d.Name; continue; }

                // 同名但 ID 不同：说明端点被系统重建了（驱动重载、拔插、
                // 设备重装都会分配新的 GUID）。用新 ID 顶掉旧的，
                // 否则同名设备会在下拉框里越积越多
                same = known.Find(k => k.Name == d.Name);
                if (same != null) { same.Id = d.Id; same.Name = d.Name; same.IsUsb = d.IsUsb; same.IsCapture = d.IsCapture; continue; }

                known.Add(new Device { Id = d.Id, Name = d.Name, IsUsb = d.IsUsb, IsCapture = d.IsCapture });
            }
        }

        static string CleanName(string n)
        {
            if (n == null) return null;
            return n.Replace("（未连接）", "").Replace("(未连接)", "").Trim();
        }

        // 判断两个名字是否指向同一台设备。
        // 在线枚举出来的名字常带设备类别前缀（如「扬声器 (...)」「麦克风阵列 (...)」），
        // 而历史清单里存的是纯名字，所以用双向包含来判断。
        // 太短的名字不做包含匹配，避免误判
        static bool SameDevice(string a, string b)
        {
            string x = CleanName(a), y = CleanName(b);
            if (string.IsNullOrEmpty(x) || string.IsNullOrEmpty(y)) return false;
            if (x == y) return true;
            if (x.Length >= 4 && y.Length >= 4)
                return x.Contains(y) || y.Contains(x);
            return false;
        }

        void Fill(ComboBox cb, List<Device> current, List<Device> known, string cfgId, string cfgName)
        {
            cb.Items.Clear();
            var seen = new HashSet<string>();
            foreach (var d in current) { cb.Items.Add(d); seen.Add(d.Id); }
            // 历史清单里离线的那部分也列出来，标注「未连接」。
            // 这样接收器拔掉时耳机/耳机麦仍能看到，配置不会像丢了
            foreach (var d in known)
            {
                if (string.IsNullOrEmpty(d.Id) || seen.Contains(d.Id)) continue;
                // 关键：如果这个离线项和某个在线设备同名，说明它是同一设备的历史 ID
                // （端点被系统重建过），不该再单独列一条「未连接」。
                // 注意在线设备的名字可能带「扬声器 (…)」前缀，清单里存的是纯名字，
                // 所以这里用包含匹配而不是全等
                if (current.Exists(c => SameDevice(c.Name, d.Name))) continue;
                cb.Items.Add(new Device
                {
                    Id = d.Id,
                    Name = CleanName(d.Name) + "（未连接）",
                    IsUsb = d.IsUsb,
                    IsCapture = d.IsCapture
                });
                seen.Add(d.Id);
            }
            // 兜底：配置里存过、但两个清单都没有的。
            // 同样要排除「同名设备已在线」的情况，否则配置里那个旧 ID 会
            // 一直挂一条「未连接」在列表底部
            if (!string.IsNullOrEmpty(cfgId) && !seen.Contains(cfgId))
            {
                string nm = CleanName(string.IsNullOrEmpty(cfgName) ? cfgId : cfgName);
                bool sameNameOnline = current.Exists(c => SameDevice(c.Name, nm));
                if (!sameNameOnline)
                    cb.Items.Add(new Device { Id = cfgId, Name = nm + "（未连接）", IsUsb = true });
            }
        }

        // 在整个下拉框里按 id 找（包括「（未连接）」的离线项）。
        // 如果只在在线设备里找，接收器被拔掉后配置的设备永远选不中，
        // 会被重置成第一个在线设备，看起来像「保存没生效」
        void SelectCombo(ComboBox cb, string id, string name)
        {
            foreach (object o in cb.Items)
            {
                Device d = o as Device;
                if (d == null) continue;
                if ((!string.IsNullOrEmpty(id) && d.Id == id)
                    || (!string.IsNullOrEmpty(name) && CleanName(d.Name) == name))
                {
                    cb.SelectedItem = d;
                    return;
                }
            }
            if (cb.Items.Count > 0) cb.SelectedIndex = 0;
        }

        void AutoSelect()
        {
            bool hasPlay = !string.IsNullOrEmpty(cfg.HeadsetId) && !string.IsNullOrEmpty(cfg.SpeakerId);
            if (!hasPlay)
            {
                Device head = null, spk = null;
                foreach (Device d in playDevs)
                {
                    string n = d.Name;
                    if (n.IndexOf("Razer", StringComparison.OrdinalIgnoreCase) >= 0
                        || n.IndexOf("BlackShark", StringComparison.OrdinalIgnoreCase) >= 0
                        || n.IndexOf("Headset", StringComparison.OrdinalIgnoreCase) >= 0
                        || n.IndexOf("耳机", StringComparison.OrdinalIgnoreCase) >= 0)
                    { head = d; break; }
                }
                string def = Audio.GetDefault(0, false);
                foreach (Device d in playDevs)
                {
                    if (head != null && d.Id == head.Id) continue;
                    if (d.Id == def) { spk = d; break; }
                }
                if (spk == null) foreach (Device d in playDevs) if (head == null || d.Id != head.Id) { spk = d; break; }
                if (head != null) cbHead.SelectedItem = head;
                if (spk != null) cbSpk.SelectedItem = spk;
            }

            bool hasMic = !string.IsNullOrEmpty(cfg.HeadsetMicId) && !string.IsNullOrEmpty(cfg.SpeakerMicId);
            if (!hasMic && micDevs.Count > 0)
            {
                Device hm = null, sm = null;
                foreach (Device d in micDevs)
                {
                    string n = d.Name;
                    if (n.IndexOf("Razer", StringComparison.OrdinalIgnoreCase) >= 0
                        || n.IndexOf("BlackShark", StringComparison.OrdinalIgnoreCase) >= 0
                        || n.IndexOf("Headset", StringComparison.OrdinalIgnoreCase) >= 0
                        || n.IndexOf("耳机", StringComparison.OrdinalIgnoreCase) >= 0)
                    { hm = d; break; }
                }
                string defm = Audio.GetDefault(0, true);
                foreach (Device d in micDevs)
                {
                    if (hm != null && d.Id == hm.Id) continue;
                    if (d.Id == defm) { sm = d; break; }
                }
                if (sm == null) foreach (Device d in micDevs) if (hm == null || d.Id != hm.Id) { sm = d; break; }
                if (hm != null) cbHeadMic.SelectedItem = hm;
                if (sm != null) cbSpkMic.SelectedItem = sm;
            }
        }

        public void SetState(HeadsetState st, string detail)
        {
            Color c; string t;
            switch (st)
            {
                case HeadsetState.Online: c = Theme.Green; t = "耳机在线"; break;
                case HeadsetState.Offline: c = Theme.Gray; t = "耳机离线"; break;
                case HeadsetState.NoDongle: c = Theme.Gray; t = "未检测到接收器"; break;
                case HeadsetState.NotResponding: c = Theme.Orange; t = "接收器已插·无响应"; break;
                default: c = Theme.Blue; t = "未知"; break;
            }
            dot.Fill = c;
            dot.Invalidate();
            lblState.Text = t;
            lblState.ForeColor = c;
            lblDetail.Text = "当前输出：" + (NameOf(Audio.GetDefault(0, false), playDevs) ?? "(未知)");
            lblSub2.Text = detail;
        }

        public void SetMode(string text, Color color)
        {
            lblMode.Text = text;
            lblMode.ForeColor = color;
        }

        public void SetAction(string msg)
        {
            lblSub2.Text = msg + "   " + DateTime.Now.ToString("HH:mm:ss");
        }

        string NameOf(string id, List<Device> list)
        {
            if (id == null) return null;
            foreach (Device d in list) if (d.Id == id) return d.Name;
            return null;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Ctrl+Alt+F10 = 0x79, Ctrl+Alt+F11 = 0x7A
            bool ok1 = RegisterHotKey(Handle, HOTKEY_TOGGLE, 0x0002 | 0x0001, 0x79);
            bool ok2 = RegisterHotKey(Handle, HOTKEY_AUTO, 0x0002 | 0x0001, 0x7A);
            if ((!ok1 || !ok2) && OnHotkey != null) OnHotkey(-1);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            UnregisterHotKey(Handle, HOTKEY_TOGGLE);
            UnregisterHotKey(Handle, HOTKEY_AUTO);
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_HOTKEY = 0x0312;
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (OnHotkey != null) OnHotkey(id);
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!allowClose)
            {
                // 点 X 只是隐藏窗口，控件不会销毁。如果带着未保存的修改直接隐藏，
                // 下次打开看起来像「改过并保存了」，其实磁盘配置没变
                if (dirty)
                {
                    var r = MessageBox.Show(this,
                        "有未保存的修改，是否保存？\n\n选「否」将丢弃这次修改。",
                        "耳机音频切换", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (r == DialogResult.Cancel) { e.Cancel = true; return; }
                    if (r == DialogResult.Yes)
                    {
                        bool ok = false;
                        try { if (SaveNow != null) ok = SaveNow(); } catch { ok = false; }
                        if (!ok) { e.Cancel = true; return; }   // 保存失败就留在窗口里
                        dirty = false;
                    }
                    else
                    {
                        // 选「否」：把控件恢复成当前生效的配置，
                        // 否则窗口里还留着改过的值，下次打开又像「已经保存了」
                        try { RefreshDevices(); } catch { }
                        dirty = false;
                    }
                }
                e.Cancel = true;
                Hide();
            }
            base.OnFormClosing(e);
        }
    }

    // 托盘左键单击弹出的小窗：状态 + 快捷操作（现代扁平风格）
    class MiniForm : Form
    {
        Label lblStatus, lblPlayCur, lblMicCur;
        RoundButton btnPlayHead, btnPlaySpk;
        RoundButton btnMicHead, btnMicSpk;
        RoundButton btnAllHead, btnAllSpk;
        RoundButton btnModeAuto, btnModeFixHead, btnModeFixSpk;
        IconButton btnGear, btnQuit;

        public Action<bool> OnSwitchPlayback;   // true=耳机
        public Action<bool> OnSwitchMic;        // true=耳机麦
        public Action<bool> OnSwitchAll;        // true=耳机组
        public Action<int> OnModeChanged;       // 0=自动 1=固定耳机 2=固定音响
        public Action OnOpenSettings;
        public Action OnExitApp;

        static readonly Color Bg = Color.FromArgb(0x1A, 0x1D, 0x24);
        static readonly Color CardBg = Color.FromArgb(0x25, 0x29, 0x33);
        static readonly Color FgBright = Color.FromArgb(0xE8, 0xEA, 0xF0);
        static readonly Color FgDim = Color.FromArgb(0x8E, 0x95, 0xA5);
        static readonly Color Accent = Color.FromArgb(0x3B, 0x82, 0xF6);
        static readonly Color BtnIdle = Color.FromArgb(0x30, 0x35, 0x42);

        const int WS_EX_TOOLWINDOW = 0x00000080;
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW;   // 不在任务栏显示
                return cp;
            }
        }

        public MiniForm() { BuildUi(); }

        void BuildUi()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Bg;
            Size = new Size(420, 566);
            Font = new Font("Microsoft YaHei UI", 9F);

            // ===== 顶部：标题 + 右上角图标按钮 =====
            var lblTitle = new Label();
            lblTitle.Text = "耳机音频切换";
            lblTitle.ForeColor = FgBright;
            lblTitle.BackColor = Bg;
            lblTitle.Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold);
            lblTitle.Location = new Point(24, 24);
            lblTitle.AutoSize = true;
            Controls.Add(lblTitle);

            btnGear = MkIconBtn(IconButton.Kind.Gear, 312, 20);
            btnGear.Click += delegate { if (OnOpenSettings != null) OnOpenSettings(); };
            Controls.Add(btnGear);

            btnQuit = MkIconBtn(IconButton.Kind.Exit, 358, 20);
            btnQuit.IconColor = Color.FromArgb(0xF0, 0x8A, 0x8A);
            btnQuit.Click += delegate { if (OnExitApp != null) OnExitApp(); };
            Controls.Add(btnQuit);

            // ===== 状态卡片 =====
            var cardStatus = MkCard(20, 76, 380, 76);
            lblStatus = new Label();
            lblStatus.Text = "\u25CF 未知";
            lblStatus.ForeColor = Color.FromArgb(0x4A, 0xD3, 0x95);
            lblStatus.BackColor = CardBg;
            lblStatus.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold);
            lblStatus.Location = new Point(18, 24);
            lblStatus.AutoSize = true;
            cardStatus.Controls.Add(lblStatus);

            // ===== 播放输出 =====
            var cardPlay = MkCard(20, 164, 380, 88);
            cardPlay.Controls.Add(MkCardTitle("播放输出", 18, 14));
            lblPlayCur = MkCardCur(80, 13, 284, cardPlay);
            btnPlayHead = MkCardBtn("切到耳机", 16, 42, 168);
            btnPlayHead.Click += delegate { if (OnSwitchPlayback != null) OnSwitchPlayback(true); };
            cardPlay.Controls.Add(btnPlayHead);
            btnPlaySpk = MkCardBtn("切到音响", 196, 42, 168);
            btnPlaySpk.Click += delegate { if (OnSwitchPlayback != null) OnSwitchPlayback(false); };
            cardPlay.Controls.Add(btnPlaySpk);

            // ===== 麦克风输入 =====
            var cardMic = MkCard(20, 264, 380, 88);
            cardMic.Controls.Add(MkCardTitle("麦克风输入", 18, 14));
            lblMicCur = MkCardCur(80, 13, 284, cardMic);
            btnMicHead = MkCardBtn("切到耳机麦", 16, 42, 168);
            btnMicHead.Click += delegate { if (OnSwitchMic != null) OnSwitchMic(true); };
            cardMic.Controls.Add(btnMicHead);
            btnMicSpk = MkCardBtn("切到备用麦", 196, 42, 168);
            btnMicSpk.Click += delegate { if (OnSwitchMic != null) OnSwitchMic(false); };
            cardMic.Controls.Add(btnMicSpk);

            // ===== 整体切换 =====
            var cardAll = MkCard(20, 364, 380, 88);
            cardAll.Controls.Add(MkCardTitle("整体切换（播放 + 麦克风）", 18, 14));
            btnAllHead = MkCardBtn("整体切耳机", 16, 42, 168);
            btnAllHead.Click += delegate { if (OnSwitchAll != null) OnSwitchAll(true); };
            cardAll.Controls.Add(btnAllHead);
            btnAllSpk = MkCardBtn("整体切音响", 196, 42, 168);
            btnAllSpk.Click += delegate { if (OnSwitchAll != null) OnSwitchAll(false); };
            cardAll.Controls.Add(btnAllSpk);

            // ===== 切换模式 =====
            var lblMode = new Label();
            lblMode.Text = "切换模式";
            lblMode.ForeColor = FgDim;
            lblMode.BackColor = Bg;
            lblMode.Font = new Font("Microsoft YaHei UI", 9F);
            lblMode.Location = new Point(22, 468);
            lblMode.AutoSize = true;
            Controls.Add(lblMode);

            btnModeAuto = MkModeBtn("自动跟随", 20, 492, 120);
            btnModeAuto.Click += delegate { if (OnModeChanged != null) OnModeChanged(0); };
            Controls.Add(btnModeAuto);
            btnModeFixHead = MkModeBtn("固定耳机", 148, 492, 120);
            btnModeFixHead.Click += delegate { if (OnModeChanged != null) OnModeChanged(1); };
            Controls.Add(btnModeFixHead);
            btnModeFixSpk = MkModeBtn("固定音响", 276, 492, 120);
            btnModeFixSpk.Click += delegate { if (OnModeChanged != null) OnModeChanged(2); };
            Controls.Add(btnModeFixSpk);

            // 拖动
            this.MouseDown += DragStart;
            lblTitle.MouseDown += DragStart;
            lblMode.MouseDown += DragStart;
        }

        DarkCard MkCard(int x, int y, int w, int h)
        {
            var c = new DarkCard();
            c.Base = Bg;
            c.Fill = CardBg;
            c.Location = new Point(x, y);
            c.Size = new Size(w, h);
            Controls.Add(c);
            return c;
        }

        Label MkCardTitle(string text, int x, int y)
        {
            var l = new Label();
            l.Text = text;
            l.ForeColor = FgDim;
            l.BackColor = CardBg;
            l.Font = new Font("Microsoft YaHei UI", 8.5F);
            l.Location = new Point(x, y);
            l.AutoSize = true;
            return l;
        }

        Label MkCardCur(int x, int y, int w, Control parent)
        {
            var l = new Label();
            l.Text = "—";
            l.ForeColor = FgBright;
            l.BackColor = CardBg;
            l.Font = new Font("Microsoft YaHei UI", 8.5F);
            l.TextAlign = ContentAlignment.MiddleRight;
            l.Location = new Point(x, y);
            l.Size = new Size(w, 18);
            parent.Controls.Add(l);
            return l;
        }

        RoundButton MkCardBtn(string text, int x, int y, int w)
        {
            var b = new RoundButton();
            b.Text = text;
            b.Font = new Font("Microsoft YaHei UI", 9F);
            b.Fill = BtnIdle;
            b.HoverFill = Color.FromArgb(0x3C, 0x43, 0x52);
            b.TextColor = FgDim;
            b.Location = new Point(x, y);
            b.Size = new Size(w, 36);
            return b;
        }

        RoundButton MkModeBtn(string text, int x, int y, int w)
        {
            var b = new RoundButton();
            b.Text = text;
            b.Font = new Font("Microsoft YaHei UI", 9F);
            b.Fill = BtnIdle;
            b.HoverFill = Color.FromArgb(0x3C, 0x43, 0x52);
            b.TextColor = FgDim;
            b.Location = new Point(x, y);
            b.Size = new Size(w, 34);
            return b;
        }

        IconButton MkIconBtn(IconButton.Kind kind, int x, int y)
        {
            var b = new IconButton();
            b.IconKind = kind;
            b.Location = new Point(x, y);
            b.Size = new Size(38, 38);
            return b;
        }

        Point dragOffset;
        bool dragging;
        void DragStart(object s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                dragOffset = e.Location;
            }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging)
            {
                Point p = PointToScreen(e.Location);
                Location = new Point(p.X - dragOffset.X, p.Y - dragOffset.Y);
            }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            dragging = false;
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Hide();   // 失去焦点自动关闭
        }

        // 高亮一对互斥按钮（播放 / 麦克风）
        void SetActiveButton(RoundButton active, RoundButton inactive)
        {
            active.Fill = Accent;
            active.HoverFill = Accent;
            active.TextColor = Color.White;
            active.Invalidate();
            inactive.Fill = BtnIdle;
            inactive.HoverFill = Color.FromArgb(0x3C, 0x43, 0x52);
            inactive.TextColor = FgDim;
            inactive.Invalidate();
        }

        void SetModeButton(RoundButton b, bool active)
        {
            if (b == null) return;
            b.Fill = active ? Accent : BtnIdle;
            b.HoverFill = b.Fill;
            b.TextColor = active ? Color.White : FgDim;
            b.Invalidate();
        }

        public void SetStatus(string text, Color color)
        {
            lblStatus.Text = text;
            lblStatus.ForeColor = color;
        }

        public void SetPlaybackOutput(string name, bool isHeadset)
        {
            lblPlayCur.Text = name ?? "—";
            if (isHeadset) SetActiveButton(btnPlayHead, btnPlaySpk);
            else SetActiveButton(btnPlaySpk, btnPlayHead);
        }

        public void SetMicOutput(string name, bool isHeadset)
        {
            lblMicCur.Text = name ?? "—";
            if (isHeadset) SetActiveButton(btnMicHead, btnMicSpk);
            else SetActiveButton(btnMicSpk, btnMicHead);
        }

        public void SetModeIndex(int mode)
        {
            SetModeButton(btnModeAuto, mode == 0);
            SetModeButton(btnModeFixHead, mode == 1);
            SetModeButton(btnModeFixSpk, mode == 2);
        }

        // 定位到托盘图标附近（右上角）
        public void PositionNearTray()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 8, wa.Bottom - Height - 8);
        }
    }

    public class App : ApplicationContext
    {
        string root;
        Config cfg;
        List<Device> devices;
        MainForm form;
        MiniForm mini;
        NotifyIcon tray;
        Worker worker;
        Thread workerThread;
        ToolStripMenuItem miStatus, miForceHead, miForceSpk, miAuto;
        Dictionary<string, Icon> iconCache = new Dictionary<string, Icon>();

        public App(string root)
        {
            this.root = root;
            cfg = new Config(root);
            cfg.Load();

            // 先把 HID 读起来，再去做音频枚举和 UI 初始化。
            // 实测独立进程（只读 HID）能稳定读到，而完整程序读不到，
            // 所以把 HID 连接提到其它初始化之前，避开可能的影响
            worker = new Worker(cfg);
            worker.OnStateChanged = OnState;
            worker.OnLog = Log;
            worker.OnOutputChanged = delegate(bool isHead) { RefreshTrayAsync(); RefreshMiniAsync(); };
            worker.OnObserve = Observe;
            workerThread = new Thread(worker.Run);
            workerThread.IsBackground = true;
            workerThread.Start();

            devices = Audio.EnumDevices(false);
            List<Device> mics = Audio.EnumDevices(true);

            form = new MainForm(cfg, devices, mics);
            form.OnSave = delegate { if (SaveFromForm()) form.MarkClean(); };
            form.OnCheckUpdate = delegate { CheckUpdate(false); };
            // 关闭窗口时若提示保存，走这里；返回 false 时窗口不关
            form.SaveNow = delegate
            {
                bool ok = SaveFromForm();
                if (ok) form.MarkClean();
                return ok;
            };
            form.OnRefresh = delegate { form.RefreshDevices(); form.SetDirty("设备列表已重新扫描", false); };
            form.OnModeChanged = ApplyMode;
            form.OnHotkey = OnHotkey;
            IntPtr forceHandle = form.Handle;   // 提前创建句柄，保证快捷键可用

            // 托盘左键单击弹出的小窗
            mini = new MiniForm();
            // 小窗按钮 = 临时切换（不改自动跟随，保持到耳机状态下次变化）
            // 全部放后台线程执行，避免麦克风采样（2 秒）阻塞 UI
            mini.OnSwitchPlayback = delegate(bool isHead)
            {
                Thread t = new Thread(() =>
                {
                    worker.SwitchPlaybackOnce(isHead ? HeadsetState.Online : HeadsetState.Offline);
                    try { mini.BeginInvoke(new Action(() => { UpdateMode(); RefreshMini(); })); } catch { }
                });
                t.IsBackground = true;
                t.Start();
            };
            mini.OnSwitchMic = delegate(bool isHead)
            {
                Thread t = new Thread(() =>
                {
                    worker.SwitchMicOnce(isHead ? HeadsetState.Online : HeadsetState.Offline);
                    try { mini.BeginInvoke(new Action(() => { UpdateMode(); RefreshMini(); })); } catch { }
                });
                t.IsBackground = true;
                t.Start();
            };
            mini.OnSwitchAll = delegate(bool isHead)
            {
                Thread t = new Thread(() =>
                {
                    worker.SwitchOnce(isHead ? HeadsetState.Online : HeadsetState.Offline);
                    try { mini.BeginInvoke(new Action(() => { UpdateMode(); RefreshMini(); })); } catch { }
                });
                t.IsBackground = true;
                t.Start();
            };
            mini.OnOpenSettings = delegate { mini.Hide(); ShowForm(); };
            mini.OnModeChanged = ApplyMode;
            mini.OnExitApp = delegate { Exit(); };

            tray = new NotifyIcon();
            tray.Icon = GetIcon(HeadsetState.Unknown, false);
            tray.Text = "耳机音频自动切换 v" + AppInfo.Version;
            tray.Visible = true;
            // 左键单击弹出小窗；主界面从右上角齿轮进入（不再用双击）
            tray.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) ToggleMini();
            };
            tray.ContextMenuStrip = BuildMenu();

            bool needConfig = cfg.HeadsetId == null || cfg.SpeakerId == null
                || Config.FindDevice(cfg.HeadsetId, cfg.HeadsetName, devices) == null
                || Config.FindDevice(cfg.SpeakerId, cfg.SpeakerName, devices) == null;
            if (needConfig)
            {
                form.Show();
                form.Activate();
            }
            else
            {
                tray.ShowBalloonTip(2500, "耳机音频自动切换", "已在后台运行，单击托盘图标可打开窗口。", ToolTipIcon.Info);
            }
            UpdateMode();
        }

        // 每次打开都重新枚举设备：接收器可能是开机后才插回的，
        // 启动时枚举的列表里没有耳机，不刷新就会「找不到耳机输出选项」
        void ShowForm()
        {
            try { form.RefreshDevices(); } catch { }
            form.Show();
            form.Activate();
        }

        void ToggleMini()
        {
            if (mini == null) return;
            if (mini.Visible) { mini.Hide(); return; }
            RefreshMini();
            mini.PositionNearTray();
            mini.Show();
            mini.Activate();
        }

        void RefreshMini()
        {
            if (mini == null) return;
            // 状态
            HeadsetState st = worker.State;
            switch (st)
            {
                case HeadsetState.Online: mini.SetStatus("● 耳机在线", Color.FromArgb(0x4A, 0xD3, 0x95)); break;
                case HeadsetState.Offline: mini.SetStatus("● 耳机离线", Color.FromArgb(0x9A, 0x9A, 0xA0)); break;
                case HeadsetState.NoDongle: mini.SetStatus("● 未检测到接收器", Color.FromArgb(0x9A, 0x9A, 0xA0)); break;
                case HeadsetState.NotResponding: mini.SetStatus("● 接收器已插·无响应", Color.FromArgb(0xF5, 0x9E, 0x0B)); break;
                default: mini.SetStatus("● 未知", Color.FromArgb(0x3B, 0x82, 0xF6)); break;
            }
            // 播放输出：设备列表必须实时枚举。用启动时的 devices 会漏掉
            // 「开机后才插回」的接收器，导致这里解析不出名字、显示空白
            string def = Audio.GetDefault(0, false);
            var plays = Audio.EnumDevices(false);
            mini.SetPlaybackOutput(NameOf(def, plays), def != null && def == cfg.HeadsetId);
            // 麦克风输入
            var mics = Audio.EnumDevices(true);
            string defm = Audio.GetDefault(0, true);
            mini.SetMicOutput(NameOf(defm, mics), defm != null && defm == cfg.HeadsetMicId);
            // 当前切换模式
            mini.SetModeIndex(CurrentModeIndex());
        }

        // 0=自动跟随 1=固定耳机 2=固定音响
        int CurrentModeIndex()
        {
            if (worker.Forced == HeadsetState.Online) return 1;
            if (worker.Forced == HeadsetState.Offline) return 2;
            return 0;
        }

        // 统一切换模式入口（主界面与小窗共用），放后台线程避免麦克风采样卡 UI
        void ApplyMode(int mode)
        {
            Thread t = new Thread(() =>
            {
                try
                {
                    if (mode == 1) worker.Force(HeadsetState.Online);
                    else if (mode == 2) worker.Force(HeadsetState.Offline);
                    else worker.ResumeAuto();
                }
                catch { }
                try
                {
                    form.BeginInvoke(new Action(() =>
                    {
                        UpdateMode();
                        if (mini != null && mini.Visible) RefreshMini();
                    }));
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        static string NameOf(string id, List<Device> list)
        {
            if (id == null || list == null) return null;
            foreach (Device d in list) if (d.Id == id) return d.Name;
            return null;
        }

        ContextMenuStrip BuildMenu()
        {
            var m = new ContextMenuStrip();
            miStatus = new ToolStripMenuItem("状态：初始化"); miStatus.Enabled = false;
            m.Items.Add(miStatus);
            m.Items.Add(new ToolStripSeparator());

            miForceHead = new ToolStripMenuItem("手动固定：耳机组");
            miForceHead.Click += delegate { worker.Force(HeadsetState.Online); UpdateMode(); };
            m.Items.Add(miForceHead);

            miForceSpk = new ToolStripMenuItem("手动固定：音响组");
            miForceSpk.Click += delegate { worker.Force(HeadsetState.Offline); UpdateMode(); };
            m.Items.Add(miForceSpk);

            miAuto = new ToolStripMenuItem("恢复自动跟随 (Ctrl+Alt+F11)");
            miAuto.Click += delegate { worker.ResumeAuto(); UpdateMode(); };
            m.Items.Add(miAuto);

            m.Items.Add(new ToolStripSeparator());
            var miOpen = new ToolStripMenuItem("打开主窗口"); miOpen.Click += delegate { ShowForm(); };
            m.Items.Add(miOpen);
            var miPick = new ToolStripMenuItem("重新选择设备"); miPick.Click += delegate { form.RefreshDevices(); ShowForm(); };
            m.Items.Add(miPick);
            var miUpdate = new ToolStripMenuItem("检查更新");
            miUpdate.Click += delegate { CheckUpdate(false); };
            m.Items.Add(miUpdate);
            // 「重启接收器」已移除：pnputil 在这台机器上要求重启系统，
            // CM_Reenumerate_DevNode 无论同步/异步都可能卡死提权进程，
            // 而且这类故障本来就该拔插解决。留个只读提示项，别再误点。
            var miTip = new ToolStripMenuItem("接收器无响应时：拔插一次即可");
            miTip.Enabled = false;
            m.Items.Add(miTip);
            m.Items.Add(new ToolStripSeparator());
            var miExit = new ToolStripMenuItem("退出"); miExit.Click += delegate { Exit(); };
            m.Items.Add(miExit);
            return m;
        }

        void OnHotkey(int id)
        {
            if (id == 1)
            {
                HeadsetState target = worker.Forced == HeadsetState.Online ? HeadsetState.Offline : HeadsetState.Online;
                worker.Force(target);
                UpdateMode();
            }
            else if (id == 2)
            {
                worker.ResumeAuto();
                UpdateMode();
            }
            else if (id == -1)
            {
                Log("快捷键注册失败，可能已被其他程序占用");
            }
        }

        void UpdateMode()
        {
            if (form == null) return;
            if (form.InvokeRequired) { form.BeginInvoke(new Action(UpdateMode)); return; }
            if (worker.Paused) form.SetMode("已暂停", Theme.Orange);
            else if (worker.Forced == HeadsetState.Online) form.SetMode("手动 · 耳机组", Theme.Blue);
            else if (worker.Forced == HeadsetState.Offline) form.SetMode("手动 · 音响组", Theme.Blue);
            else form.SetMode("自动跟随", Theme.Green);
            form.SetModeIndex(CurrentModeIndex());
        }

        bool SaveFromForm()
        {
            Device h = form.SelectedHeadset;
            Device s = form.SelectedSpeaker;
            if (h == null || s == null)
            {
                form.SetDirty("请先选择耳机和音响设备", true);
                return false;
            }
            if (h.Id == s.Id)
            {
                form.SetDirty("耳机和音响不能选同一个设备", true);
                return false;
            }

            cfg.HeadsetId = h.Id; cfg.HeadsetName = CleanName(h.Name);
            cfg.SpeakerId = s.Id; cfg.SpeakerName = CleanName(s.Name);
            cfg.MicEnabled = form.MicEnabled;
            if (cfg.MicEnabled)
            {
                Device hm = form.SelectedHeadsetMic;
                Device sm = form.SelectedSpeakerMic;
                if (hm != null) { cfg.HeadsetMicId = hm.Id; cfg.HeadsetMicName = CleanName(hm.Name); }
                if (sm != null) { cfg.SpeakerMicId = sm.Id; cfg.SpeakerMicName = CleanName(sm.Name); }
            }
            cfg.PollMs = form.PollMs;
            cfg.SyncOnStart = form.SyncOnStart;
            cfg.MicGuard = form.MicGuardEnabled;
            cfg.Roles = form.Roles;
            cfg.Fingerprint = Config.CalcFingerprint(Audio.EnumDevices(false));
            cfg.Save();

            string msg = "配置已保存：耳机=" + h.Name + " / 音响=" + s.Name;
            if (cfg.MicEnabled) msg += " / 麦克风跟随开";
            Log(msg);
            form.SetDirty("已保存并应用：" + h.Name + " / " + s.Name, false);

            Thread t = new Thread(worker.ApplyNow);
            t.IsBackground = true;
            t.Start();
            return true;
        }

        bool wakeTipShown = false;   // 开机待唤醒提示只弹一次

        // 未连接占位项的名字带「（未连接）」后缀，写配置前必须去掉，
        // 否则会被存成设备名，之后按名字匹配也会失败
        static string CleanName(string n)
        {
            if (n == null) return null;
            return n.Replace("（未连接）", "").Replace("(未连接)", "").Trim();
        }

        void OnState(HeadsetState st, string detail)
        {
            if (form == null) return;   // worker 可能比 UI 先起来
            if (form.InvokeRequired) { form.BeginInvoke(new Action(() => OnState(st, detail))); return; }
            form.SetState(st, detail);
            if (mini != null && mini.Visible) RefreshMini();
            RefreshTray();

            // 接收器「连得上但不响应」时（多发生在开机自启），主动提示一次怎么恢复
            if (st == HeadsetState.NotResponding && !wakeTipShown
                && detail != null && detail.IndexOf("开关一次耳机") >= 0)
            {
                wakeTipShown = true;
                try
                {
                    if (tray != null)
                        tray.ShowBalloonTip(6000, "耳机接收器待唤醒",
                            "请开关一次耳机，即可恢复自动切换", ToolTipIcon.Info);
                }
                catch { }
            }
            if (st == HeadsetState.Online || st == HeadsetState.Offline) wakeTipShown = false;
        }

        void RefreshTrayAsync()
        {
            try
            {
                if (form == null) return;
                if (form.InvokeRequired) { form.BeginInvoke(new Action(RefreshTray)); return; }
                RefreshTray();
            }
            catch { }
        }

        // 跨线程安全地刷新小窗（worker 线程调用时切到 UI 线程）
        void RefreshMiniAsync()
        {
            try
            {
                if (mini == null || !mini.Visible) return;
                if (mini.InvokeRequired) { mini.BeginInvoke(new Action(RefreshMini)); return; }
                RefreshMini();
            }
            catch { }
        }

        void RefreshTray()
        {
            if (tray == null) return;
            tray.Icon = GetIcon(worker.State, worker.IsHeadsetOutput);
            string state = TextFor(worker.State);
            string where = worker.IsHeadsetOutput ? "耳机" : "外放";
            tray.Text = Shorten(state + " · 当前" + where, 63);
            miStatus.Text = "状态：" + state + " · 当前" + where;
        }

        static string Shorten(string s, int max)
        {
            if (s == null) return "";
            return s.Length <= max ? s : s.Substring(0, max);
        }

        void Log(string msg)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [INFO] " + msg;
            AppendLog(root, line + "\r\n");
            if (form == null) return;   // worker 可能比 UI 先起来
            if (form.InvokeRequired) { form.BeginInvoke(new Action(() => form.SetAction(msg))); return; }
            form.SetAction(msg);
        }

        // 统一日志写入：超过 1MB 直接清空重写（不保留历史），空间恒定
        static readonly object logLock = new object();
        static void AppendLog(string root, string line)
        {
            try
            {
                lock (logLock)
                {
                    string path = Path.Combine(root, "switch.log");
                    try
                    {
                        if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                            File.Delete(path);
                    }
                    catch { }
                    File.AppendAllText(path, line, Encoding.UTF8);
                }
            }
            catch { }
        }

        // 开发观测日志：CSV 格式（时间,类别,数值），用于后续调阈值/排障，方便导入 Excel
        // 类别约定：link=链路原始值(0~255) peak=麦克风峰值(0~1) usb=USB父设备位置 切换=切换耗时ms
        static readonly object obsLock = new object();
        void Observe(string category, string data)
        {
            try
            {
                lock (obsLock)
                {
                    string path = Path.Combine(root, "observe.log");
                    try
                    {
                        if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                            File.Delete(path);
                    }
                    catch { }
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "," + category + "," + data + "\r\n";
                    File.AppendAllText(path, line, Encoding.UTF8);
                }
            }
            catch { }
        }

        string TextFor(HeadsetState st)
        {
            switch (st)
            {
                case HeadsetState.Online: return "耳机在线";
                case HeadsetState.Offline: return "耳机离线";
                case HeadsetState.NoDongle: return "未检测到接收器";
                case HeadsetState.NotResponding: return "接收器已插但无响应";
                default: return "状态未知";
            }
        }

        // ============ 托盘图标：耳机 / 音响造型 + 左上角状态点 ============
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        Icon GetIcon(HeadsetState st, bool headsetShape)
        {
            string key = (headsetShape ? "H" : "S") + ((int)st);
            Icon ic;
            if (iconCache.TryGetValue(key, out ic)) return ic;
            ic = BuildIcon(st, headsetShape);
            iconCache[key] = ic;
            return ic;
        }

        static Color StatusColor(HeadsetState st)
        {
            switch (st)
            {
                case HeadsetState.Online: return Theme.Green;
                case HeadsetState.Offline: return Theme.Gray;
                case HeadsetState.NoDongle: return Theme.Gray;
                case HeadsetState.NotResponding: return Theme.Orange;
                default: return Theme.Blue;
            }
        }

        static Icon BuildIcon(HeadsetState st, bool headset)
        {
            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                // 先粗白边（深色任务栏可见），再深色线条（浅色任务栏可见）
                DrawShape(g, headset, Color.White, true);
                DrawShape(g, headset, Color.FromArgb(0x3C, 0x3C, 0x46), false);

                // 左上角状态点（白圈打底，任何背景下都清楚）
                using (SolidBrush halo = new SolidBrush(Color.White))
                    g.FillEllipse(halo, -1f, -1f, 11f, 11f);
                using (SolidBrush fill = new SolidBrush(StatusColor(st)))
                    g.FillEllipse(fill, 0.5f, 0.5f, 8f, 8f);
            }

            IntPtr h = bmp.GetHicon();
            Icon ic = (Icon)Icon.FromHandle(h).Clone();
            DestroyIcon(h);
            bmp.Dispose();
            return ic;
        }

        static GraphicsPath RoundedPath(float x, float y, float w, float h, float rr)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rr * 2;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        static void DrawShape(Graphics g, bool headset, Color c, bool halo)
        {
            if (headset)
            {
                // 造型取自用户提供的图标：圆润头梁 + 完整圆角矩形耳罩（去掉内圈细节以保证 16px 可辨）
                using (Pen band = new Pen(c, halo ? 7.6f : 4.0f))
                {
                    band.StartCap = LineCap.Round;
                    band.EndCap = LineCap.Round;
                    g.DrawArc(band, 7.5f, 8f, 17f, 17f, 180, 180);
                }
                float ko = halo ? 1.9f : 0f;
                float lw = 7.2f + 2 * ko;
                float lh = 12.0f + 2 * ko;
                float rr = 3.6f + ko;
                using (SolidBrush br = new SolidBrush(c))
                {
                    using (GraphicsPath p1 = RoundedPath(5.6f - ko, 15.4f - ko, lw, lh, rr))
                    using (GraphicsPath p2 = RoundedPath(19.2f - ko, 15.4f - ko, lw, lh, rr))
                    {
                        g.FillPath(br, p1);
                        g.FillPath(br, p2);
                    }
                }
            }
            else
            {
                // 箱体 + 高音单元 + 低音单元
                using (Pen p = new Pen(c, halo ? 5.8f : 3.2f))
                {
                    p.LineJoin = LineJoin.Round;
                    g.DrawRectangle(p, 9.5f, 9f, 13f, 18f);
                    g.DrawEllipse(p, 13.5f, 12.5f, 4.5f, 4.5f);
                    g.DrawEllipse(p, 12.5f, 19f, 7f, 7f);
                }
            }
        }

        void Exit()
        {
            // 先暂停再停轮询：让线程尽快跳出查询，避免 Join 超时后被强制结束
            // （强制结束会取消挂起的读，接收器会假死）
            worker.Paused = true;
            worker.Running = false;
            form.Hide();
            try { if (workerThread != null) workerThread.Join(10000); } catch { }
            tray.Visible = false;
            form.allowClose = true;
            form.Close();
            tray.Dispose();
            Application.ExitThread();
        }

        // ===== 自动更新 =====
        // 版本清单放在公开的发布仓库。raw.githubusercontent 有 CDN 缓存（约 5 分钟），
        // jsdelivr 更新更快，所以先试它，失败再回退 raw
        static readonly string[] UpdateManifests = new string[]
        {
            "https://cdn.jsdelivr.net/gh/Rinmoonrobot27K/headset-audio-switch-releases@main/version.json",
            "https://raw.githubusercontent.com/Rinmoonrobot27K/headset-audio-switch-releases/main/version.json"
        };

        // 两个源都读，取版本号较大的那份。
        // 两个 CDN 的缓存刷新时间不同（实测 jsdelivr 和 raw 会错开几分钟），
        // 只信第一个源会漏掉更新
        string DownloadManifest()
        {
            string best = null, bestVer = null;
            Exception last = null;
            foreach (string u in UpdateManifests)
            {
                try
                {
                    string json;
                    using (var wc = new System.Net.WebClient())
                    {
                        wc.Encoding = Encoding.UTF8;
                        wc.Headers.Add("User-Agent", "HeadsetAudioSwitch/" + AppInfo.Version);
                        json = wc.DownloadString(u);
                    }
                    string v = JsonField(json, "version");
                    if (string.IsNullOrEmpty(v)) continue;
                    if (best == null || CompareVersion(v, bestVer) > 0) { best = json; bestVer = v; }
                }
                catch (Exception ex) { last = ex; }
            }
            if (best == null) throw last ?? new Exception("无法连接更新服务器");
            return best;
        }

        static string JsonField(string json, string key)
        {
            if (json == null) return null;
            var m = System.Text.RegularExpressions.Regex.Match(json,
                "\"" + key + "\"\\s*:\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        // 逐段比较 1.2.3 形式，返回 a-b
        static int CompareVersion(string a, string b)
        {
            string[] pa = (a ?? "0").Split('.'), pb = (b ?? "0").Split('.');
            int n = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < n; i++)
            {
                int va = 0, vb = 0;
                if (i < pa.Length) int.TryParse(pa[i], out va);
                if (i < pb.Length) int.TryParse(pb[i], out vb);
                if (va != vb) return va - vb;
            }
            return 0;
        }

        void Balloon(string msg)
        {
            try { tray.ShowBalloonTip(4000, "耳机音频切换", msg, ToolTipIcon.Info); } catch { }
        }

        void CheckUpdate(bool silent)
        {
            Thread t = new Thread(delegate()
            {
                try
                {
                    string json;
                    json = DownloadManifest();
                    string ver = JsonField(json, "version");
                    string url = JsonField(json, "exe_url");
                    string notes = JsonField(json, "notes");
                    if (string.IsNullOrEmpty(ver) || string.IsNullOrEmpty(url))
                    {
                        if (!silent) Balloon("检查更新失败：版本清单格式不对");
                        return;
                    }
                    if (CompareVersion(ver, AppInfo.Version) <= 0)
                    {
                        if (!silent) Balloon("已是最新版本 v" + AppInfo.Version);
                        return;
                    }
                    // 有新版本
                    string text = "发现新版本 v" + ver + "\n\n当前版本：v" + AppInfo.Version
                        + (string.IsNullOrEmpty(notes) ? "" : "\n\n更新内容：\n" + notes)
                        + "\n\n是否现在更新？更新时托盘会消失几秒，程序会自动重启。";
                    var r = MessageBox.Show(text, "检查更新",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r == DialogResult.Yes) ApplyUpdate(url, ver);
                    else Log("发现新版本 v" + ver + "，用户暂不更新");
                }
                catch (Exception ex)
                {
                    Log("检查更新失败：" + ex.Message);
                    if (!silent) Balloon("检查更新失败：无法连接 GitHub\n" + ex.Message);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        void ApplyUpdate(string url, string ver)
        {
            try
            {
                string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "HeadsetAudioSwitch_update.exe");
                using (var wc = new System.Net.WebClient())
                {
                    wc.Headers.Add("User-Agent", "HeadsetAudioSwitch/" + AppInfo.Version);
                    wc.DownloadFile(url, tmp);
                }
                // exe 正在运行无法自替换：交给批处理，等本进程正常退出后覆盖并重启
                string self = Application.ExecutablePath;
                string bat = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hs_apply_update.bat");
                var sb = new StringBuilder();
                sb.AppendLine("@echo off");
                sb.AppendLine("timeout /t 3 /nobreak >nul");
                sb.AppendLine("copy /y \"" + tmp + "\" \"" + self + "\" >nul");
                sb.AppendLine("start \"\" \"" + self + "\"");
                sb.AppendLine("del \"%~f0\"");
                System.IO.File.WriteAllText(bat, sb.ToString(), Encoding.Default);
                Log("已下载 v" + ver + "，准备重启完成更新");
                Balloon("正在更新到 v" + ver + "，程序即将重启…");
                var psi = new System.Diagnostics.ProcessStartInfo(bat);
                psi.WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden;
                psi.UseShellExecute = true;
                System.Diagnostics.Process.Start(psi);
                Thread.Sleep(400);   // 让气泡先显示出来
                Exit();              // 走正常退出（含排空与关句柄），不强制结束
            }
            catch (Exception ex)
            {
                Log("更新失败：" + ex.Message);
                Balloon("更新失败：" + ex.Message);
            }
        }
    }

    // 版本信息（语义化版本：MAJOR.MINOR.PATCH）
    // MAJOR 架构级变更 / MINOR 新增功能 / PATCH 修 bug
    public static class AppInfo
    {
        public const string Version = "1.3.8";
        public const string BuildDate = "2026-12-08";
    }

    public static class Entry
    {
        public static string Root;

        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);

        static Mutex singleInstance;

        [STAThread]
        public static void Main(string[] args)
        {
            bool created;
            singleInstance = new Mutex(true, "Local\\HeadsetAudioSwitch.SingleInstance", out created);
            if (!created)
            {
                // 已有实例：把它的窗口叫到前台，然后退出
                IntPtr hwnd = FindWindow(null, "耳机音频自动切换");
                if (hwnd != IntPtr.Zero)
                {
                    ShowWindow(hwnd, 5);
                    SetForegroundWindow(hwnd);
                }
                return;
            }

            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string root = Root;
            if (string.IsNullOrEmpty(root))
            {
                try { root = Path.GetDirectoryName(Application.ExecutablePath); }
                catch { root = AppDomain.CurrentDomain.BaseDirectory; }
            }
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    TryLog(root, "UI异常：" + e.Exception);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    TryLog(root, "致命异常：" + e.ExceptionObject);
                };
                Application.Run(new App(root));
            }
            catch (Exception ex)
            {
                TryLog(root, "启动/运行异常：" + ex);
            }
            finally
            {
                try { singleInstance.ReleaseMutex(); } catch { }
            }
        }

        static void TryLog(string root, string msg)
        {
            try
            {
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [ERR] " + msg + "\r\n";
                string path = Path.Combine(root, "switch.log");
                try
                {
                    if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                        File.Delete(path);
                }
                catch { }
                File.AppendAllText(path, line, Encoding.UTF8);
            }
            catch { }
        }
    }
}

