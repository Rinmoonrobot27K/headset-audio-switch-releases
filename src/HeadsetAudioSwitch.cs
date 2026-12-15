using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Reflection;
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
        /// <summary>
        /// 仅允许微软签名 DLL 加载。默认关闭——它会连带拦掉 NVIDIA 覆盖层，
        /// 导致系统弹"损坏的映像"。现在改用软件渲染（render_sw）解决监控显示问题，
        /// 这个作为备用手段保留，只在软件渲染对某些环境无效时手动开启。
        /// </summary>
        public bool BlockInject = false;
        /// <summary>切换模式：0=自动跟随 1=固定耳机组 2=固定音响组（重启后恢复）</summary>
        public int Mode = 0;
        /// <summary>
        /// 用软件渲染代替 D3D，默认开启。
        /// 实测依据：硬件渲染时游戏加加会加载 GPP64.dll + shade64.dll 并画出 OSD；
        /// 软件渲染下 shade64 拿不到 D3D 上下文、画不出来，监控不再出现，
        /// 同时完全不影响 NVIDIA 覆盖层（对比签名拦截会触发"损坏的映像"弹框）。
        /// </summary>
        public bool RenderSoftware = true;

        /// <summary>配置结构版本：迁移逻辑按它逐级升级，见 Migrate</summary>
        public int Schema = 1;
        public const int CurrentSchema = 2;
        /// <summary>
        /// 后台自动更新开关（默认关，由用户决定）。
        /// 开：静默下载，下次启动自动应用；关：启动只检查一次，主窗口顶部显示提示条由用户点更新。
        /// </summary>
        public bool AutoUpdate = false;
        /// <summary>本次 Load 发生了 schema 升级，需要把新结构写回文件</summary>
        public bool Migrated;

        // 见过的设备清单（含当前不在线的）：这样接收器被拔掉时，
        // 下拉框里仍能看到耳机/耳机麦的选项，而不是只剩在线的 Realtek
        public List<Device> KnownPlay = new List<Device>();
        public List<Device> KnownMic = new List<Device>();
        string root;

        public Config(string root) { this.root = root; }

        /// <summary>最近一次 Load 的异常信息（null=正常）。App 启动时读它写日志。</summary>
        public string LoadError;

        public void Load()
        {
            try { LoadCore(); }
            catch (Exception ex)
            {
                // 配置文件损坏/被占用/内容异常时，绝不能让程序起不来。
                // 保留默认值继续跑，由 App 把原因写进日志。
                LoadError = ex.GetType().Name + ": " + ex.Message;
            }
        }

        void LoadCore()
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
            // 文件非空却一个键都没解析出来 → 内容已损坏（例如被写坏/乱码）。
            // 这种情况不抛异常，但要让用户知道"配置没读进来"，而不是默默用默认值。
            if (kv.Count == 0 && new FileInfo(path).Length > 0)
                LoadError = "配置文件内容无法解析（已使用默认值）";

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
            if (kv.ContainsKey("block_inject")) BlockInject = kv["block_inject"] != "0";
            if (kv.ContainsKey("mode")) { int mv; if (int.TryParse(kv["mode"], out mv) && mv >= 0 && mv <= 2) Mode = mv; }
            if (kv.ContainsKey("render_sw")) RenderSoftware = kv["render_sw"] != "0";
            if (kv.ContainsKey("schema")) { int sv; if (int.TryParse(kv["schema"], out sv) && sv >= 1) Schema = sv; }
            if (kv.ContainsKey("auto_update")) AutoUpdate = kv["auto_update"] != "0";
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

            // 空串归一成 null：下面到处用 `== null` 判断"未配置"，
            // 而写回文件时用的是 `?? ""`，读回来是空串，会让这些判断失效
            HeadsetId = Nz(HeadsetId);
            HeadsetName = Nz(HeadsetName);
            SpeakerId = Nz(SpeakerId);
            SpeakerName = Nz(SpeakerName);
            HeadsetMicId = Nz(HeadsetMicId);
            HeadsetMicName = Nz(HeadsetMicName);
            SpeakerMicId = Nz(SpeakerMicId);
            SpeakerMicName = Nz(SpeakerMicName);
            Fingerprint = Nz(Fingerprint);

            // 轮询间隔必须有下限：配成 0 会变成无间隔紧循环，直接把 CPU 打满
            if (PollMs < 200) PollMs = 300;
            if (PollMs > 5000) PollMs = 5000;

            Migrate(kv);
        }

        /// <summary>
        /// 配置结构迁移：从读到的 Schema 逐级升到 CurrentSchema。
        /// 每条迁移只做“旧版本读到后需要纠正/补齐的事”，之后追加 if (Schema < N)。
        /// </summary>
        void Migrate(Dictionary<string, string> kv)
        {
            Migrated = false;
            // v1 -> v2（2026-12-13）：
            //   render_sw 新增（默认 1）；block_inject 语义变更（默认 0，签名拦截降级为备用）；
            //   mode 新增（默认 0）。字段默认值已体现，这里只处理“老文件缺键”的情况。
            if (Schema < 2)
            {
                if (!kv.ContainsKey("render_sw")) RenderSoftware = true;
                if (!kv.ContainsKey("block_inject")) BlockInject = false;
                if (!kv.ContainsKey("mode")) Mode = 0;
                if (!kv.ContainsKey("auto_update")) AutoUpdate = false;   // 默认关：由用户决定
                Schema = 2;
                Migrated = true;
            }
            // 未来版本在这里追加：if (Schema < 3) { ...; Schema = 3; }
        }

        static string Nz(string s) { return string.IsNullOrEmpty(s) ? null : s; }

        // Save 可能同时被 UI 线程（点应用）和后台线程（切换模式）调用。
        // 两者共用同一个 config.ini.tmp，不加锁会互相覆盖或抛"文件被占用"。
        static readonly object saveLock = new object();

        public void Save()
        {
            lock (saveLock)
            {
                SaveCore();
            }
        }

        void SaveCore()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# HeadsetAudioSwitch config");
            sb.AppendLine("schema=" + CurrentSchema);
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
            sb.AppendLine("block_inject=" + (BlockInject ? "1" : "0"));
            sb.AppendLine("mode=" + Mode);
            sb.AppendLine("render_sw=" + (RenderSoftware ? "1" : "0"));
            sb.AppendLine("auto_update=" + (AutoUpdate ? "1" : "0"));
            sb.AppendLine("roles=" + string.Join(",", Roles));
            sb.AppendLine("fingerprint=" + (Fingerprint ?? ""));
            // 原子写：先写临时文件再替换。
            // 直接 WriteAllText 覆盖时，若恰好在写入过程中被结束进程/断电，
            // 会留下空文件或半截文件，下次启动所有设备 ID 全丢。
            string cfgPath = Path.Combine(root, "config.ini");
            string tmpPath = cfgPath + ".tmp";
            File.WriteAllText(tmpPath, sb.ToString(), Encoding.UTF8);
            try
            {
                if (File.Exists(cfgPath)) File.Replace(tmpPath, cfgPath, null);
                else File.Move(tmpPath, cfgPath);
            }
            catch
            {
                try { File.Copy(tmpPath, cfgPath, true); File.Delete(tmpPath); } catch { }
            }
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

        // ===== 默认设备变化通知 =====
        // 用户可能在 Windows 设置/其他软件里改默认设备，界面必须跟着变，
        // 不能只在"打开小窗"那一刻刷新。
        [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMMNotificationClient
        {
            void OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int newState);
            void OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
            void OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
            void OnDefaultDeviceChanged(int flow, int role,
                [MarshalAs(UnmanagedType.LPWStr)] string defaultDeviceId);
            void OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, PROPERTYKEY key);
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROPERTYKEY { public Guid fmtid; public int pid; }

        [ComVisible(true)]
        [ClassInterface(ClassInterfaceType.None)]
        class DeviceWatcher : IMMNotificationClient
        {
            public Action Changed;

            public void OnDeviceStateChanged(string deviceId, int newState) { }
            public void OnDeviceAdded(string deviceId) { }
            public void OnDeviceRemoved(string deviceId) { }

            public void OnDefaultDeviceChanged(int flow, int role, string defaultDeviceId)
            {
                // 每次切换系统会给 console/multimedia/communications 三个角色各发一次，
                // 上层做防抖，这里只负责转出去
                var c = Changed;
                if (c != null) { try { c(); } catch { } }
            }

            public void OnPropertyValueChanged(string deviceId, PROPERTYKEY key) { }
        }

        static DeviceWatcher _watcher;
        static IntPtr _watcherPtr = IntPtr.Zero;

        /// <summary>注册默认设备变化回调（失败不影响主流程，退化为"打开小窗时刷新"）</summary>
        public static bool StartWatching(Action onChanged)
        {
            try
            {
                if (_watcher != null) return true;
                _watcher = new DeviceWatcher { Changed = onChanged };
                _watcherPtr = Marshal.GetComInterfaceForObject(_watcher, typeof(IMMNotificationClient));
                var en = (IMMDeviceEnumerator)(new MMEnum());
                int hr = en.RegisterEndpointNotificationCallback(_watcherPtr);
                if (hr != 0)
                {
                    _watcher = null;
                    _watcherPtr = IntPtr.Zero;
                    return false;
                }
                return true;
            }
            catch
            {
                _watcher = null;
                _watcherPtr = IntPtr.Zero;
                return false;
            }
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

        /// <summary>
        /// 等待挂起的读自然完成（不发新查询）。
        /// 返回 true 表示已收尾，false 表示超时（读仍挂着）。
        /// 退出前必须等到 true，否则关闭句柄/进程终止会取消 IRP，接收器假死。
        /// </summary>
        public static bool WaitPendingReadDone(int totalMs)
        {
            if (H == IntPtr.Zero || !RPending) return true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < totalMs)
            {
                if (WaitForSingleObject(EvR, 100) == 0)
                {
                    int n;
                    if (GetOverlappedResult(H, OvR, out n, false))
                    {
                        SyncRBuf(n);
                        RLen = n;
                    }
                    else RLen = -1;
                    RPending = false;
                    return true;
                }
            }
            return !RPending;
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
        volatile int micBaseline = -1;      // 后台线程写、worker 读，声明 volatile 保证可见性
        int micBaselineToken = 0;            // 基线采样代号：只让最新一次写入
        readonly object micTokenLock = new object();

        // 系统休眠/唤醒后的宽限期：唤醒时音频设备与接收器都要几秒才恢复，
        // 这段时间读不到回包是正常的，不能判成"耳机关机"去切音响。
        long resumeGraceTicks = 0;

        /// <summary>系统从休眠恢复时调用：8 秒内不按"无回包"判定耳机关机</summary>
        public void NotifyResume()
        {
            System.Threading.Interlocked.Exchange(
                ref resumeGraceTicks, DateTime.UtcNow.AddSeconds(8).Ticks);
        }

        bool InResumeGrace()
        {
            long t = System.Threading.Interlocked.Read(ref resumeGraceTicks);
            return t != 0 && DateTime.UtcNow.Ticks < t;
        }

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
            int lastRaw = -1;
            int lastObservedLink = -1;
            DateTime noReplySince = DateTime.MinValue;
            int noReplyCount = 0;   // 连续无回包次数（诊断用）
            bool micOnBackup = false;
            bool modeRestored = false;   // 启动后是否已恢复上次的固定模式
            HeadsetState applied = HeadsetState.Unknown;
            bool firstSync = true;   // 启动后是否还没做过首次同步
            bool everRead = false;   // 本进程是否成功读到过数据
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
                        lastRaw = -1; lastObservedLink = -1;
                        // 刚打开句柄时设备可能还在上一次关闭的恢复期，
                        // 立刻查询容易读空，留一点时间给它归位
                        Thread.Sleep(600);

                        // 恢复上次的固定模式（0=自动 不处理）。
                        // 必须在设备就绪后做，否则 ApplyPlayback 找不到目标。
                        if (!modeRestored)
                        {
                            modeRestored = true;
                            try
                            {
                                if (cfg.Mode == 1) Force(HeadsetState.Online);
                                else if (cfg.Mode == 2) Force(HeadsetState.Offline);
                            }
                            catch (Exception ex)
                            {
                                if (OnLog != null) OnLog("恢复切换模式失败：" + ex.Message);
                            }
                        }
                    }

                    int v = Dongle.QueryLink(600);
                    if (v < 0)
                    {
                        if (noReplySince == DateTime.MinValue) noReplySince = DateTime.Now;
                        // 诊断：把底层读失败的具体形态打进日志（首次 + 每 10 次一条），
                        // 用来区分「设备完全静默」「读还挂起」「收到回包但格式不符」
                        noReplyCount++;
                        if (noReplyCount == 1 || noReplyCount % 240 == 0)
                            Log("[诊断] 连续无回包 " + noReplyCount + " 次：" + Dongle.LastDiag
                                + (Dongle.WriteFailed ? " [写失败]" : ""));
                        if (Dongle.WriteFailed)
                        {
                            // 写都写不进去，说明设备真的不在了，重建连接才有意义
                            Log("写入失败，接收器可能已拔出，重建连接");
                            Dongle.Close();
                            dongle = false;
                            noReplySince = DateTime.MinValue;
                        }
                        else
                        {
                            // 读超时绝不 Close/Open 重连：冷启动不回包是固件行为，重连无效，
                            // 且在 ReadFile 挂起时关句柄会由内核取消 IRP，反而可能把读管道打假死。
                            // 保持句柄持续轮询，等耳机开关机或拔插自然唤醒即可。
                            double noReplySec = (DateTime.Now - noReplySince).TotalSeconds;

                            // 【已确认的固件行为】当前默认麦克风不是耳机麦时，接收器会
                            // 完全停止发送 vendor HID 报告：实测 lastLen=0、读一直挂起，
                            // 把麦克风切回耳机麦会立刻恢复回包（双向可复现）。
                            // 这是设备侧行为，程序改不了；这里把它识别成"预期静默"，
                            // 不报故障，避免用户误以为接收器坏了。
                            if (noReplyCount <= 1 || noReplyCount % 20 == 0)
                                micOnBackup = MicIsOnBackupDevice();

                            // 只在"曾经读到过数据"的运行期才按预期静默处理；
                            // 冷启动阶段（everRead=false）仍走原逻辑，避免开机时
                            // 因为麦克风停在备用设备而一直不切到音响
                            if (micOnBackup && everRead)
                            {
                                SetState(HeadsetState.NotResponding,
                                    "麦克风在备用设备，接收器暂停回包（固件行为）：切回耳机麦即恢复监测");
                                Thread.Sleep(cfg.PollMs);
                                continue;
                            }
                            if (!everRead)
                            {
                                // 冷启动阶段（从未成功读到过数据）：约 3 秒内无回包即按「耳机未开机」
                                // 处理并切到音响，避免开机干等或误报警；戴上耳机开机后会立刻唤醒并切回。
                                if (noReplySec >= 3 && !InResumeGrace())
                                {
                                    SetState(HeadsetState.Offline, "接收器已插，读不到耳机状态（按未开机处理）：开关一次耳机即可恢复识别");
                                    if (Forced == HeadsetState.Unknown && applied != HeadsetState.Offline)
                                    {
                                        if (firstSync && !cfg.SyncOnStart)
                                            Log("启动时不切换（sync_on_start=0），仅记录状态：耳机离线（按未开机处理）");
                                        else if (ApplyGroup(HeadsetState.Offline))
                                            applied = HeadsetState.Offline;
                                        firstSync = false;
                                    }
                                    TrackOutput();
                                }
                                else
                                    SetState(HeadsetState.NotResponding, "正在等待接收器响应…");
                            }
                            else
                            {
                                // 【已确认的领域知识】接收器不回包 = 耳机没有开机（关机/收起/没电）。
                                // 所以运行中失联在语义上等同于"摘下耳机"，应当切回音响。
                                //
                                // 旧逻辑为了"避免听歌/语音中途声音被抢走"，失联后 30 秒仍不切换，
                                // 结果摘下耳机后声音还挂在已经断电的耳机通道上，反而更像故障。
                                //
                                // 3 秒防抖：接收器重配、USB 调度抖动这类瞬时无回包不会被误判；
                                // 真关机时 3 秒也足够快（poll_ms=500 时约 3 轮）。
                                if (noReplySec >= 3 && !InResumeGrace())
                                {
                                    SetState(HeadsetState.Offline, "接收器无回包，判定耳机已关机");
                                    if (Forced == HeadsetState.Unknown && applied != HeadsetState.Offline)
                                    {
                                        if (ApplyGroup(HeadsetState.Offline))
                                            applied = HeadsetState.Offline;
                                    }
                                    TrackOutput();
                                }
                                else
                                {
                                    SetState(HeadsetState.NotResponding, "接收器无回包，正在确认耳机是否开机…");
                                }
                            }
                        }

                        // 已判定离线（耳机没开机）后放慢轮询：
                        // 接收器不会主动推数据，必须持续发查询才能在开机时发现，
                        // 所以不能停；但离线时没必要每 500ms 空转一次（每次还要等 600ms 超时）。
                        // 放慢到 1.5 秒，开机最多迟 1.5 秒被发现，代价可接受。
                        bool offlineConfirmed = noReplySince != DateTime.MinValue
                                                && (DateTime.Now - noReplySince).TotalSeconds >= 3;
                        Thread.Sleep(offlineConfirmed ? Math.Max(cfg.PollMs, 1500) : cfg.PollMs);
                        continue;
                    }
                    noReplySince = DateTime.MinValue;
                    if (noReplyCount > 0)
                    {
                        Log("[诊断] 已恢复回包（此前连续 " + noReplyCount + " 次无回包）");
                        noReplyCount = 0;
                    }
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
                                bool switched = true;
                                if (firstSync && !cfg.SyncOnStart)
                                {
                                    // 启动时不打断当前输出，只把状态记下来，等真正开关耳机再响应
                                    Log("启动时不切换（sync_on_start=0），仅记录状态："
                                        + (st == HeadsetState.Online ? "耳机在线" : "耳机离线"));
                                }
                                else
                                {
                                    switched = ApplyGroup(st);
                                    // 注意：切换后不要关句柄重连。接收器重配期间关句柄是把它推向不响应期的
                                    // 主要诱因之一，保持句柄、继续查询反而更容易恢复
                                }
                                // 只有真切成功才记为"已应用"；失败时不记录，下一轮会自动重试
                                if (switched) applied = st;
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
                    noReplySince = DateTime.MinValue;
                    Thread.Sleep(2000);
                }
            }
            // 退出时的关键处理。
            //
            // 历史教训：CloseHandle 时若还有挂起的读 IRP，内核会取消它，
            // 接收器的发送状态机会停在「等主机读」，从此不再回包（假死）。
            //
            // 现在唯一可靠的做法：让那个挂起读自己完成。
            // 用较长的超时反复 Drain，直到读自然返回（或确认设备已静默），
            // 而不是关句柄去取消它。
            //
            // 关键结论：进程即将退出时，不要主动 Close 句柄。
            // - 主动 CloseHandle 会作废挂起的读 IRP，接收器就此假死
            // - 进程退出时系统会自动回收句柄，走的是进程终止路径，
            //   不会像 CloseHandle 那样把设备推入「等主机读」的异常状态
            // 所以这里只做温和的等待（让在途的包收完），然后交给进程退出。
            //
            // 退出前能做的最后一件正确的事：等挂起的读自然收尾。
            // 设备不支持同步拉取（HidD_GetInputReport 返回 87），
            // 所以只有「等它自己完成」这一条路，不能用 CancelIo 去取消。
            bool done = false;
            for (int i = 0; i < 10 && !done; i++)
            {
                // 先发一次查询，让设备有机会回包进而结束挂起读
                try { Dongle.Drain(500); } catch { }
                done = Dongle.WaitPendingReadDone(500);
                if (!done) Thread.Sleep(200);
            }
            if (done)
            {
                Log("[退出] 挂起读已自然收尾，安全关闭句柄");
                try { Dongle.Close(); } catch { }
            }
            else
            {
                // 读仍挂着时绝不 Close：关闭会取消 IRP 导致假死。
                // 交给进程退出时的内核清理（同样会取消，但至少不做二次伤害）
                Log("[退出] 警告：挂起读未能收尾，跳过 Close，接收器可能需要拔插恢复");
            }
        }

        /// <summary>
        /// 当前默认播放是不是耳机。
        /// 只比 ID 会误判：雷蛇会暴露同名不同 ID 的端点（Game/Chat），
        /// 实际切到了耳机，但 ID 对不上就被当成外放（托盘显示"当前外放"就是这个原因）。
        /// 所以再用设备名兜一层，和小窗高亮的判定保持一致。
        /// </summary>
        public bool ComputeIsHeadsetOutput()
        {
            string def = Audio.GetDefault(0, false);
            if (def == null) return false;
            if (def == cfg.HeadsetId) return true;
            if (cfg.HeadsetName == null) return false;
            foreach (Device d in Audio.EnumDevices(false))
                if (d.Id == def) return d.Name == cfg.HeadsetName;
            return false;
        }

        void TrackOutput()
        {
            bool isHead = ComputeIsHeadsetOutput();
            if (isHead != IsHeadsetOutput)
            {
                IsHeadsetOutput = isHead;
                if (OnOutputChanged != null) OnOutputChanged(isHead);
            }
        }

        string lastDetail = null;

        /// <summary>最近一次状态详情（供 UI 在创建后补一次状态用）</summary>
        public string LastDetail { get { return lastDetail; } }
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

        /// <summary>
        /// 执行一组切换，返回播放是否真的切成功。
        /// 调用方必须用它决定是否更新 applied：切换失败（设备暂时枚举不到、
        /// 驱动重载中）如果也标记成"已应用"，就再也不会重试了。
        /// </summary>
        bool ApplyGroup(HeadsetState group)
        {
            bool ok = ApplyPlayback(group);
            ApplyMic(group, false);   // 自动切换时保留通话保护
            return ok;
        }

        // 只负责播放输出
        bool ApplyPlayback(HeadsetState group)
        {
            if (string.IsNullOrEmpty(cfg.HeadsetId) || string.IsNullOrEmpty(cfg.SpeakerId)) return false;
            bool on = group == HeadsetState.Online;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var devs = Audio.EnumDevices(false);
            Device target = on
                ? Config.FindDevice(cfg.HeadsetId, cfg.HeadsetName, devs)
                : Config.FindDevice(cfg.SpeakerId, cfg.SpeakerName, devs);
            if (target == null) { Log("播放目标未找到，跳过（下次轮询会重试）"); return false; }
            bool ok = Audio.SwitchTo(target, cfg.Roles);
            Log((ok ? "OK  播放 -> " : "FAIL 播放 -> ") + target.Name
                + " (" + sw.ElapsedMilliseconds + "ms)"
                + (ok ? "" : "（下次轮询会重试）"));
            Observe("切换", (on ? "耳机" : "音响") + "," + sw.ElapsedMilliseconds);
            return ok;
        }

        // 只负责麦克风输入。force=true 用于手动切换：跳过通话检测强制生效
        /// <summary>
        /// 当前默认录音设备是否已经不是耳机麦。
        /// 这是接收器静默的唯一已知成因，用它区分"固件预期静默"和"真故障"。
        /// </summary>
        bool MicIsOnBackupDevice()
        {
            try
            {
                if (!cfg.MicEnabled) return false;
                if (cfg.HeadsetMicId == null && cfg.HeadsetMicName == null) return false;
                string def = Audio.GetDefault(0, true);
                if (def == null) return false;
                var mics = Audio.EnumDevices(true);
                string name = null;
                foreach (var d in mics) { if (d.Id == def) { name = d.Name; break; } }
                bool isHeadsetMic = def == cfg.HeadsetMicId
                    || (cfg.HeadsetMicName != null && name == cfg.HeadsetMicName);
                return !isHeadsetMic;
            }
            catch { return false; }
        }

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
                // 所以采样 5 秒取最大值，避免把"驱动还没建好"的中间态当成基线。
                //
                // 注意：这段采样原来在本方法里同步跑（5×900ms），导致"已经切完了"却要
                // 等 4.5 秒界面才更新。现在放后台线程：切换立刻返回，基线稍后自己补上。
                // micBaseline 是 int，赋值本身是原子的，读到稍旧的值只影响下一次保护判断。
                int myToken;
                lock (micTokenLock) { myToken = ++micBaselineToken; }
                var sampler = new Thread(delegate()
                {
                    try
                    {
                        int b = 0;
                        for (int i = 0; i < 5; i++)
                        {
                            Thread.Sleep(900);
                            int v = Audio.ActiveSessionCount();
                            if (v > b) b = v;
                        }
                        // 连续快速切换时会并存多个采样线程，
                        // 只有最后一次切换的采样才有资格写基线，
                        // 否则旧线程的结果会把新的覆盖掉。
                        lock (micTokenLock) { if (myToken != micBaselineToken) return; }
                        micBaseline = b;
                        Log("麦克风会话基线更新为 " + micBaseline);
                    }
                    catch { }
                });
                sampler.IsBackground = true;
                sampler.Name = "MicBaseline";
                sampler.Start();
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


    public class App : ApplicationContext
    {
        string root;
        Config cfg;
        List<Device> devices;

        HeadsetUi.WpfMain form;
        HeadsetUi.WpfMini mini;
        NotifyIcon tray;
        Worker worker;
        Thread workerThread;
        Dictionary<string, Icon> iconCache = new Dictionary<string, Icon>();

        public App(string root)
        {
            this.root = root;
            // 供 WpfUi 这类拿不到 App 字段的地方使用（例如"打开日志文件"要绝对路径）
            AppInfo.Root = root;
            cfg = new Config(root);
            cfg.Load();
            // 配置迁移：Load/Migrate 已完成字段级升级，这里把新结构写回文件一次
            try
            {
                if (cfg.Migrated)
                {
                    cfg.Save();
                    Log("配置已升级到 schema " + Config.CurrentSchema + "（并补写新增项）");
                }
            }
            catch { }
            if (cfg.LoadError != null) Log("配置读取失败，已使用默认值：" + cfg.LoadError);

            // 先把 HID 读起来，再去做音频枚举和 UI 初始化。
            // 实测独立进程（只读 HID）能稳定读到，而完整程序读不到，
            // 所以把 HID 连接提到其它初始化之前，避开可能的影响
            worker = new Worker(cfg);
            worker.OnStateChanged = OnState;
            worker.OnLog = Log;
            worker.OnOutputChanged = delegate(bool isHead) { RefreshTrayAsync(); RefreshMiniAsync(); };
            worker.OnObserve = Observe;
            // 合盖/休眠唤醒后，设备与接收器需要恢复时间，给 worker 一个宽限期
            try
            {
                Microsoft.Win32.SystemEvents.PowerModeChanged +=
                    delegate(object s2, Microsoft.Win32.PowerModeChangedEventArgs e2)
                {
                    if (e2.Mode != Microsoft.Win32.PowerModes.Resume) return;
                    try
                    {
                        Log("系统从休眠恢复，给接收器 8 秒恢复时间（期间不按无回包判关机）");
                        worker.NotifyResume();
                    }
                    catch { }
                };
            }
            catch (Exception ex) { Log("注册电源事件失败（忽略）：" + ex.Message); }

            // 自检：软件渲染若在某些环境失效，shade64（OSD 叠加模块）仍会注入。
            // 这时日志里留一条明确线索，用户可把 block_inject 设为 1 作为备用手段。
            try
            {
                var chk = new System.Windows.Forms.Timer();
                chk.Interval = 30000;
                chk.Tick += delegate
                {
                    chk.Stop();
                    chk.Dispose();
                    try
                    {
                        bool hasShade = false;
                        foreach (System.Diagnostics.ProcessModule m in System.Diagnostics.Process.GetCurrentProcess().Modules)
                        {
                            string n = m.ModuleName ?? "";
                            if (n.StartsWith("shade", StringComparison.OrdinalIgnoreCase)) { hasShade = true; break; }
                        }
                        if (hasShade)
                            Log("警告：游戏加加 OSD 模块（shade64）已注入，说明软件渲染未能阻止监控显示；"
                                + "可把 config.ini 的 block_inject 改为 1 作为备用拦截（代价是 NVIDIA 覆盖层会被拦）");
                        else if (cfg.RenderSoftware)
                            Log("自检通过：软件渲染生效，未检测到游戏加加 OSD 模块");
                    }
                    catch { }
                };
                chk.Start();
            }
            catch { }

            workerThread = new Thread(worker.Run);
            workerThread.IsBackground = true;
            workerThread.Start();

            // 自动更新循环：启动 60 秒后跑第一次。
            // 开启（cfg.AutoUpdate）：静默下载 → 下次启动应用；
            // 关闭：启动只检查一次 → 主窗口提示条（更新内容 + 立即更新按钮）。
            StartAutoUpdateLoop();

            devices = Audio.EnumDevices(false);
            List<Device> mics = Audio.EnumDevices(true);

            HeadsetUi.WpfHost.Logger = Log;
            HeadsetUi.WpfMini.Logger = Log;
            // render_sw=1 时走软件渲染：不创建 D3D 设备，规避游戏加加把本程序误判为游戏
            HeadsetUi.WpfHost.SoftwareRender = cfg.RenderSoftware;
            HeadsetUi.WpfHost.Init();
            form = new HeadsetUi.WpfMain();
            form.OnSave = delegate { if (SaveFromForm()) form.MarkClean(); };
            // 关闭窗口时用户选「否」→ 把控件恢复成磁盘上生效的配置
            form.ReloadConfig = delegate
            {
                try
                {
                    form.ApplyConfig(cfg, Audio.EnumDevices(false), Audio.EnumDevices(true));
                    return true;
                }
                catch { return false; }
            };
            form.OnCheckUpdate = delegate { CheckUpdate(false); };
            form.SaveNow = delegate
            {
                bool ok = SaveFromForm();
                if (ok) form.MarkClean();
                return ok;
            };
            form.OnRefresh = delegate
            {
                form.RefreshDevices();
                form.SetDirty("设备列表已重新扫描", false);
            };
            form.OnModeChanged = ApplyMode;
            // 版本号必须从 AppInfo 取：之前关于页是硬编码 "v1.3.9"，
            // SetVersionText 写好了却没人调用，所以升级后界面一直显示旧版本
            form.SetVersionText("v" + AppInfo.Version);
            // 用配置初始化控件（内部会把 config.ini 的设备作为初始选中，
            // 并抑制脏标记——否则初始赋值会被当成"用户改动"）
            form.ApplyConfig(cfg, devices, mics);
            UpdateStartupStatus();   // 主窗一创建就把自启状态填上，否则一直显示"检测中…"

            // 托盘左键单击弹出的小窗
            mini = new HeadsetUi.WpfMini();
            // 小窗按钮 = 临时切换（不改自动跟随，保持到耳机状态下次变化）
            // 全部放后台线程执行，避免麦克风采样（2 秒）阻塞 UI
            mini.OnSwitchPlayback = delegate(bool isHead)
            {
                Thread t = new Thread(() =>
                {
                    worker.SwitchPlaybackOnce(isHead ? HeadsetState.Online : HeadsetState.Offline);
                    try { mini.BeginInvoke(new Action(() => { UpdateMode(); RefreshMini(); RefreshMiniSoon(); })); } catch { }
                });
                t.IsBackground = true;
                t.Start();
            };
            mini.OnSwitchMic = delegate(bool isHead)
            {
                Thread t = new Thread(() =>
                {
                    worker.SwitchMicOnce(isHead ? HeadsetState.Online : HeadsetState.Offline);
                    try { mini.BeginInvoke(new Action(() => { UpdateMode(); RefreshMini(); RefreshMiniSoon(); })); } catch { }
                });
                t.IsBackground = true;
                t.Start();
            };
            mini.OnSwitchAll = delegate(bool isHead)
            {
                Thread t = new Thread(() =>
                {
                    worker.SwitchOnce(isHead ? HeadsetState.Online : HeadsetState.Offline);
                    try { mini.BeginInvoke(new Action(() => { UpdateMode(); RefreshMini(); RefreshMiniSoon(); })); } catch { }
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
            // 崩溃兜底用托盘气泡提示，比系统对话框友好
            Entry.Notify = delegate(string m) { try { Balloon(m); } catch { } };

            // worker 在 UI 创建之前就启动了，早于此刻的状态变化都被 OnState 丢弃
            // （form/tray 还是 null）。这里补一次，否则托盘图标可能一直停在初始的
            // "未知"、主窗状态要等下一次变化才对。
            try { OnState(worker.State, worker.LastDetail); } catch { }

            // 监听其它实例的命令（--exit 用于部署时正常退出，避免强杀导致接收器假死）
            // 系统默认设备被其它手段改动时（Windows 设置、其它软件），
            // 小窗高亮和托盘提示要跟着变
            bool watching = Audio.StartWatching(OnDefaultDeviceChanged);
            Log(watching ? "默认设备变化监听：已注册" : "默认设备变化监听：注册失败（退化为打开小窗时刷新）");

            InstanceCmd.Listen(delegate(string cmd)
            {
                if (cmd == "exit") { Log("收到退出命令，正常退出"); Exit(); }
                else if (cmd == "open") { Log("收到 open 命令，打开主窗口"); ShowForm(); }
            });

            bool needConfig = cfg.HeadsetId == null || cfg.SpeakerId == null
                || Config.FindDevice(cfg.HeadsetId, cfg.HeadsetName, devices) == null
                || Config.FindDevice(cfg.SpeakerId, cfg.SpeakerName, devices) == null;
            if (needConfig)
            {
                form.Show();
                form.ActivateWindow();
            }
            else
            {
                tray.ShowBalloonTip(2500, "耳机音频自动切换", "已在后台运行，单击托盘图标可打开窗口。", ToolTipIcon.Info);
            }
            UpdateMode();
        }

        // 每次打开都重新枚举设备：接收器可能是开机后才插回的，
        // 启动时枚举的列表里没有耳机，不刷新就会「找不到耳机输出选项」
        DateTime lastDefaultRefresh = DateTime.MinValue;

        /// <summary>
        /// 系统默认播放/录音设备发生变化。
        /// 可能在任意 COM 线程回调 → 一律丢回 UI 线程；并做防抖，
        /// 因为一次切换系统会给 console/multimedia/communications 各发一次。
        /// </summary>
        void OnDefaultDeviceChanged()
        {
            try
            {
                if (form == null) return;
                if (form.InvokeRequired) { form.BeginInvoke(new Action(OnDefaultDeviceChanged)); return; }

                if ((DateTime.Now - lastDefaultRefresh).TotalMilliseconds < 120) return;
                lastDefaultRefresh = DateTime.Now;

                // 先重算"当前是不是耳机输出"，否则托盘会一直显示旧结论
                // （用户看到"耳机在线 · 当前外放"但实际已切到耳机，就是这个）
                worker.IsHeadsetOutput = worker.ComputeIsHeadsetOutput();

                RefreshTray();
                if (mini != null && mini.IsShown) RefreshMini();
            }
            catch { }
        }

        readonly Queue<string> logQueue = new Queue<string>();
        System.Windows.Forms.Timer logFlushTimer;

        /// <summary>
        /// 把日志喂给「日志」页。
        /// worker 每 500ms 就可能写几条，直接 AppendText + ScrollToEnd 会卡 UI，
        /// 所以先进队列、200ms 刷一次；窗口不可见时只保留最近 500 条，
        /// 等打开窗口时一次性刷出来（用户能看到打开前的记录）。
        /// </summary>
        void LogToUi(string msg)
        {
            lock (logQueue)
            {
                logQueue.Enqueue(msg);
                while (logQueue.Count > 500) logQueue.Dequeue();
            }
            if (logFlushTimer == null)
            {
                logFlushTimer = new System.Windows.Forms.Timer();
                logFlushTimer.Interval = 200;
                logFlushTimer.Tick += delegate { FlushLog(); };
                logFlushTimer.Start();
            }
        }

        void FlushLog()
        {
            try
            {
                if (form == null || !form.IsVisible) return;   // 不显示时不刷，队列继续攒
                List<string> batch;
                lock (logQueue)
                {
                    if (logQueue.Count == 0) return;
                    batch = new List<string>(logQueue);
                    logQueue.Clear();
                }
                foreach (string s2 in batch) form.AppendLog(s2);
            }
            catch { }
        }

        System.Windows.Forms.Timer osdTimer;

        /// <summary>
        /// 启动/续期"压制游戏加加监控"的定时器。
        /// 游戏加加会自己把窗口重新置顶，所以不能只压一次，要在我们窗口可见期间反复压。
        /// </summary>
        void StartOsdGuard()
        {
            if (osdTimer == null)
            {
                osdTimer = new System.Windows.Forms.Timer();
                osdTimer.Interval = 300;   // 700ms 时游戏加加能在间隔里重新置顶，会闪一下
                osdTimer.Tick += delegate { TickOsdGuard(); };
            }
            osdTimer.Start();
        }

        void TickOsdGuard()
        {
            try
            {
                // 主窗口优先（它在最上面，压它前面那个就够了）
                if (form != null && form.IsVisible)
                {
                    OsdGuard.Suppress(form.HWnd);
                    return;
                }
                if (mini != null && mini.IsShown)
                {
                    OsdGuard.Suppress(mini.HWnd);
                    return;
                }
                // 两个窗口都不在：把之前降级的恢复
                OsdGuard.Restore();
                if (osdTimer != null) osdTimer.Stop();
            }
            catch { }
        }

        static string StartupLnk()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                "耳机音频自动切换.lnk");
        }

        /// <summary>检测开机自启是否已启用（看启动文件夹里的快捷方式）</summary>
        void UpdateStartupStatus()
        {
            if (form == null) return;
            try
            {
                form.SetStartupOption(File.Exists(StartupLnk()));
            }
            catch (Exception ex)
            {
                Log("自启检测异常：" + ex.Message);
            }
        }

        /// <summary>
        /// 启用/禁用开机自启：在启动文件夹里创建或删除快捷方式。
        /// 用 Shell 的 COM 接口建 .lnk（比手写 IShellLink 简单），失败要如实回报，
        /// 由调用方把开关拨回真实状态，避免界面说谎。
        /// </summary>
        bool ApplyStartup(bool enable)
        {
            try
            {
                string lnk = StartupLnk();
                if (!enable)
                {
                    if (File.Exists(lnk)) File.Delete(lnk);
                    Log("已关闭开机自启");
                    return true;
                }

                string exe = Application.ExecutablePath;
                // 用字符串拼出 ProgID，避免写死完整标识
                string progId = "WScript" + "." + "Shell";
                object sh = Activator.CreateInstance(Type.GetTypeFromProgID(progId));
                object sc = sh.GetType().InvokeMember("CreateShortcut",
                    System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                sc.GetType().InvokeMember("TargetPath",
                    System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { exe });
                sc.GetType().InvokeMember("WorkingDirectory",
                    System.Reflection.BindingFlags.SetProperty, null, sc,
                    new object[] { Path.GetDirectoryName(exe) });
                sc.GetType().InvokeMember("Save",
                    System.Reflection.BindingFlags.InvokeMethod, null, sc, null);

                bool ok = File.Exists(lnk);
                Log(ok ? "已开启开机自启" : "开启开机自启失败：快捷方式未生成");
                return ok;
            }
            catch (Exception ex)
            {
                Log("设置开机自启失败：" + ex.Message);
                return false;
            }
        }

        void ShowForm()
        {
            if (form == null) return;
            // --open 命令来自命名管道的监听线程，直接操作 WPF 窗口会抛跨线程异常
            // （异常又被 ShowSoft 内部的 catch 吞掉，表现为"点了没反应"）
            try
            {
                if (form.InvokeRequired) { form.BeginInvoke(new Action(ShowForm)); return; }
            }
            catch { }
            try
            {
                form.RefreshDevices();
                UpdateStartupStatus();
                form.ShowSoft();
                // 日志页为空时先灌文件尾部（完整历史）；队列里的内容文件里都有，
                // 灌完直接清掉，避免重复
                if (form.LogEmpty)
                {
                    lock (logQueue) logQueue.Clear();
                    form.LoadLogTail(Path.Combine(root, "switch.log"), 800);
                }
                FlushLog();          // 打开就出内容，不用等下一次 200ms
                StartOsdGuard();
                // 有已检查到的新版本 → 叠加更新提示条
                if (offerVer != null && !bannerDismissed) ShowOfferBanner();
            }
            catch (Exception ex) { Log("显示主窗口异常：" + ex); }
        }

        // 照 AirFlash 的 ToggleFromTray：
        // 已显示就隐藏；否则仅在"距上次关闭超过 240ms"时才显示。
        // 这个守卫能挡住 NotifyIcon 双击连发两次 MouseClick 的问题
        // （不挡的话就是"先 Show 再 Hide"，看起来像点了没反应）。
        void ToggleMini()
        {
            if (mini == null) return;
            if (mini.IsShown) { mini.HideMini(); return; }
            if ((DateTime.UtcNow - mini.LastDismissed).TotalMilliseconds < 240) return;
            RefreshMini();
            mini.PositionNearTray();
            mini.ShowMini();
            StartOsdGuard();
        }

        void RefreshMiniSoon()
        {
            foreach (int ms in new int[] { 250, 700, 1500 })
            {
                var t = new System.Windows.Forms.Timer();
                t.Interval = ms;
                t.Tick += delegate
                {
                    t.Stop(); t.Dispose();
                    try { RefreshMini(); } catch { }
                };
                t.Start();
            }
        }

        void RefreshMini()
        {
            if (mini == null) return;
            // 状态
            HeadsetState st = worker.State;
            switch (st)
            {
                case HeadsetState.Online: mini.SetStatus("耳机在线", Color.FromArgb(0x4A, 0xD3, 0x95)); break;
                case HeadsetState.Offline: mini.SetStatus("耳机离线", Color.FromArgb(0x9A, 0x9A, 0xA0)); break;
                case HeadsetState.NoDongle: mini.SetStatus("未检测到接收器", Color.FromArgb(0x9A, 0x9A, 0xA0)); break;
                case HeadsetState.NotResponding:
                    // 按用户要求：不再单列"无响应"状态，统一显示为离线。
                    // 具体原因（固件静默/待唤醒）仍写进日志和主窗口详情，不在这里区分。
                    mini.SetStatus("耳机离线", Theme.Gray);
                    break;
                default: mini.SetStatus("未知", Color.FromArgb(0x3B, 0x82, 0xF6)); break;
            }
            // 播放输出：设备列表必须实时枚举。用启动时的 devices 会漏掉
            // 「开机后才插回」的接收器，导致这里解析不出名字、显示空白
            string def = Audio.GetDefault(0, false);
            var plays = Audio.EnumDevices(false);
            string defName = NameOf(def, plays);
            mini.SetPlaybackOutput(defName);

            // 判定"当前默认是不是耳机"。
            // 注意：Razer 这类耳机会暴露多个同名输出端点（Game/Chat），
            // 只比对设备 ID 会误判成"不是耳机"，所以再用名字兜一层。
            bool isHeadOut = def != null
                && (def == cfg.HeadsetId
                    || (cfg.HeadsetName != null && defName == cfg.HeadsetName));
            if (cfg.HeadsetId == null) mini.SetPlaybackActive(0);
            else mini.SetPlaybackActive(isHeadOut ? 1 : 2);

            // 麦克风输入
            var mics = Audio.EnumDevices(true);
            string defm = Audio.GetDefault(0, true);
            string defmName = NameOf(defm, mics);
            mini.SetMicOutput(defmName);
            bool isHeadMic = defm != null
                && (defm == cfg.HeadsetMicId
                    || (cfg.HeadsetMicName != null && defmName == cfg.HeadsetMicName));
            // 高亮只表示"当前默认麦克风是哪个"，和跟随开关无关——
            // 跟随关掉时也应该看得出现在在用哪一路（用户 2026-12-11 明确要求）。
            if (cfg.HeadsetMicId == null && cfg.HeadsetMicName == null) mini.SetMicActive(0);
            else mini.SetMicActive(isHeadMic ? 1 : 2);
            // 当前切换模式
            mini.SetModeIndex(CurrentModeIndex());
            mini.SetAllButtonsNeutral();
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
            // 记住选择：模式是即时生效项，切换即落盘，重启后恢复
            try
            {
                if (cfg.Mode != mode) { cfg.Mode = mode; cfg.Save(); }
            }
            catch (Exception ex) { Log("保存切换模式失败（忽略）：" + ex.Message); }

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

        /// <summary>
        /// 托盘右键菜单：只留「打开面板 / 退出」。
        /// 用 WinForms ContextMenuStrip 而不是 WPF ContextMenu：
        /// WPF 菜单在"没有前台窗口"的托盘程序里拿不到鼠标捕获，点外部关不掉。
        /// 外观由 DarkMenuRenderer 负责（真圆角用 Region 裁，文字用 TextRenderer 画）。
        /// </summary>
        ContextMenuStrip BuildMenu()
        {
            var m = new ContextMenuStrip();
            m.Renderer = new DarkMenuRenderer();
            m.BackColor = DarkMenuColorTable.Bg;
            m.ForeColor = DarkMenuColorTable.TextC;
            m.ShowImageMargin = false;
            m.ShowCheckMargin = false;
            m.DropShadowEnabled = true;
            m.Font = new Font("Microsoft YaHei UI", 9.75F);
            m.Padding = new Padding(5);
            m.MinimumSize = new Size(180, 0);

            // 真圆角：直接裁窗口区域，避免四角露出底色
            m.Opened += delegate
            {
                using (var path = DarkMenuRenderer.Round(m.ClientRectangle, 10))
                    m.Region = new Region(path);
            };

            var miOpen = new ToolStripMenuItem("打开面板");
            miOpen.Click += delegate { ShowForm(); };
            m.Items.Add(miOpen);

            var miExit = new ToolStripMenuItem("退出");
            miExit.Click += delegate { Exit(); };
            m.Items.Add(miExit);

            foreach (ToolStripItem it in m.Items)
            {
                var mi = it as ToolStripMenuItem;
                if (mi != null) mi.Padding = new Padding(10, 8, 10, 8);
            }
            return m;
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
            // poll_ms 不再由界面维护：保留 config.ini 里的原值（默认 500），
            // 用户想改只能编辑配置文件
            cfg.SyncOnStart = form.SyncOnStart;
            cfg.AutoUpdate = form.AutoUpdateEnabled;
            cfg.MicGuard = form.MicGuardEnabled;
            cfg.Roles = form.Roles;
            // 开机自启和所有设置一样，点「应用/确认」才写入启动文件夹。
            // 失败不影响配置保存，只提示一句。
            try
            {
                if (!ApplyStartup(form.StartupEnabled))
                    Balloon(form.StartupEnabled ? "开启开机自启失败，请检查权限" : "关闭开机自启失败");
            }
            catch (Exception ex) { Log("处理开机自启异常：" + ex.Message); }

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

        string lastStateDetail = "";   // 最近一次状态详情（小窗用它显示更准确的文案）

        void OnState(HeadsetState st, string detail)
        {
            lastStateDetail = detail ?? "";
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
            LogToUi(msg);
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
                case HeadsetState.NotResponding: return "耳机离线（接收器无回包）";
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
                case HeadsetState.NotResponding: return Theme.Gray;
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

        int exiting = 0;

        void Exit()
        {
            // 更新流程是从后台线程调 Exit 的，而退出过程要操作托盘/WPF 窗口，
            // 必须先回到 UI 线程，否则会跨线程访问界面对象。
            try
            {
                if (form != null && form.InvokeRequired) { form.BeginInvoke(new Action(Exit)); return; }
            }
            catch { }

            // 幂等：托盘"退出"和 --exit 命令可能同时到达，
            // 重复执行会把排空流程走两遍，很容易踩到挂起读
            if (System.Threading.Interlocked.Exchange(ref exiting, 1) == 1) return;

            // 先暂停再停轮询：让线程尽快跳出查询，避免 Join 超时后被强制结束
            // （强制结束会取消挂起的读，接收器会假死）
            // 不要先设 Paused=true：那会让 worker 卡在循环里 sleep+continue，
            // 永远走不到退出前的 HID 排空（实测就是这样挂住的）
            Log("[退出] 1/6 通知 worker 停止");
            worker.Running = false;
            worker.Paused = false;
            Log("[退出] 2/6 隐藏小窗");
            try { if (mini != null) mini.Hide(); } catch { }
            Log("[退出] 3/6 等待 worker 线程（含 HID 排空）");
            try { if (workerThread != null) { bool ok = workerThread.Join(10000); Log("[退出] worker Join 结果=" + ok); } } catch (Exception ex) { Log("[退出] Join 异常: " + ex.Message); }
            Log("[退出] 4/6 处理托盘");
            if (tray != null) { tray.Visible = false; }
            try { if (form != null) { form.allowClose = true; form.Hide(); } } catch { }
            Log("[退出] 5/6 关闭 WPF");
            try { if (tray != null) tray.Dispose(); } catch { }
            try { HeadsetUi.WpfHost.Shutdown(); } catch (Exception ex) { Log("[退出] WPF 关闭异常: " + ex.Message); }
            Log("[退出] 6/6 ExitThread");
            // App 是 ApplicationContext：正确做法是调 ExitThreadCore，
            // 它会触发 ThreadExit 事件并结束 WinForms 消息循环。
            // 只调 Application.ExitThread 在某些情况下循环不会真正退出
            try { ExitThreadCore(); } catch (Exception ex) { Log("[退出] ExitThreadCore 异常: " + ex.Message); }
            try { Application.ExitThread(); } catch { }
            Log("[退出] 流程结束，等待进程自然退出");
            // 兜底：正常情况下线程都结束后进程会自己退。
            // 若还活着，说明消息循环被什么东西卡住了。
            //
            // ⚠ 这里不能"睡固定秒数就硬退"：worker 的 HID 排空最长要 10 秒，
            // 而实测多次出现 `worker Join 结果=False`（10 秒时还没排空完）。
            // 固定 12 秒硬退很可能正好踩在排空过程中，取消挂起读 → 接收器假死。
            // 所以必须先确认 worker 真的结束了，才允许强制结束进程。
            var wd = new Thread(delegate()
            {
                try
                {
                    int waited = 0;
                    while (workerThread != null && workerThread.IsAlive && waited < 60000)
                    {
                        Thread.Sleep(250);
                        waited += 250;
                    }
                    if (workerThread != null && workerThread.IsAlive)
                    {
                        // 排空始终没结束：宁可留着进程让用户手动处理，也不冒取消挂起读的风险
                        Log("[退出] worker 未在 60 秒内结束，放弃强制退出（避免打断 HID 排空）");
                        return;
                    }
                    Thread.Sleep(3000);   // 给主线程最后一点收尾时间
                    Log("[退出] worker 已结束但进程未退，强制结束进程");
                    Environment.Exit(0);
                }
                catch { }
            });
            wd.IsBackground = true;
            wd.Name = "ExitWatchdog";
            wd.Start();
            // 注意：这里不能 Environment.Exit 硬退 —— 排空 HID 需要时间，
            // 提前退出会取消挂起的读，接收器就假死了（实测踩过）。
            // 正常路径：worker 线程自己结束，进程自然退出
        }

        // ===== 自动更新 =====
        // 版本清单放在公开的发布仓库。raw.githubusercontent 有 CDN 缓存（约 5 分钟），
        // jsdelivr 更新更快，所以先试它，失败再回退 raw
        static readonly string[] UpdateManifests = new string[]
        {
            "https://cdn.jsdelivr.net/gh/Rinmoonrobot27K/headset-audio-switch-releases@main/version.json",
            "https://raw.githubusercontent.com/Rinmoonrobot27K/headset-audio-switch-releases/main/version.json"
        };

        /// <summary>
        /// 带超时的 HTTP GET。WebClient 没有超时设置，默认单源 100 秒，
        /// 两个源卡满就是 200 秒——用户点「检查更新」后进度条能一直停在 90% 看着像卡死。
        /// </summary>
        /// <summary>跟随重定向，返回最终 URL（不读 body；用于 releases/latest -> /releases/tag/xxx）</summary>
        static string GetFinalUrl(string url, int timeoutMs)
        {
            var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = "HeadsetAudioSwitch/" + AppInfo.Version;
            req.Timeout = timeoutMs;
            req.AllowAutoRedirect = true;
            using (var resp = (System.Net.HttpWebResponse)req.GetResponse())
                return resp.ResponseUri != null ? resp.ResponseUri.AbsoluteUri : null;
        }

        static string HttpGetText(string url, int timeoutMs)
        {
            var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = "HeadsetAudioSwitch/" + AppInfo.Version;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            using (var resp = (System.Net.HttpWebResponse)req.GetResponse())
            using (var sr = new System.IO.StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }

        // 两个源都读，取版本号较大的那份。
        // 两个 CDN 的缓存刷新时间不同（实测 jsdelivr 和 raw 会错开几分钟），
        // 只信第一个源会漏掉更新
        string DownloadManifest()
        {
            // 快捷路径：GitHub API 的 releases/latest 是实时的，先拿最新 tag，
            // 再按 tag 取 jsdelivr 清单（@tag 路径没有 @main 那种分支解析长缓存）。
            // 实测 @main 会一直返回发版前的旧 version.json（缓存按分支解析），
            // 而 @v1.3.49 这种具体 tag 立即可取。
            try
            {
                // releases/latest 会 302 到 /releases/tag/vX.Y.Z —— 最终 URL 里就是最新 tag。
                // github.com 可达性比 api.github.com 好（后者匿名 60 次/小时会 403）。
                string finalUrl = GetFinalUrl(
                    "https://github.com/Rinmoonrobot27K/headset-audio-switch-releases/releases/latest", 8000);
                int ti = finalUrl != null ? finalUrl.LastIndexOf("/tag/", StringComparison.OrdinalIgnoreCase) : -1;
                string tag = ti >= 0 ? finalUrl.Substring(ti + 5).TrimEnd('/') : null;
                if (!string.IsNullOrEmpty(tag) && tag.IndexOf('/') < 0 && tag.IndexOf('?') < 0)
                {
                    string byTag = HttpGetText(
                        "https://cdn.jsdelivr.net/gh/Rinmoonrobot27K/headset-audio-switch-releases@" + tag + "/version.json", 8000);
                    string v = JsonField(byTag, "version");
                    if (!string.IsNullOrEmpty(v)) return byTag;
                }
            }
            catch { }   // 不可达 -> 走原路径

            string best = null, bestVer = null;
            Exception last = null;
            foreach (string u in UpdateManifests)
            {
                try
                {
                    string json = HttpGetText(u, 12000);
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
        internal static int CompareVersion(string a, string b)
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

        // 0=空闲 1=进行中。连点会并发起多个检查/下载线程，进度回调互相覆盖，
        // 甚至叠出多个更新确认框。
        int updateBusy;

        void CheckUpdate(bool silent)
        {
            if (System.Threading.Interlocked.Exchange(ref updateBusy, 1) == 1)
            {
                // 已经开始过就不重复开：按钮此时已置灰，这里兜住其它可能的重复调用
                return;
            }
            if (!silent && form != null) form.SetUpdateBusy(true);

            Thread t = new Thread(delegate()
            {
                try
                {
                    Log("开始检查更新");
                    if (!silent && form != null)
                    {
                        form.ResetProgress();
                        form.UpdateProgress("正在检查更新…", -1);
                    }
                    string json;
                    json = DownloadManifest();
                    string ver = JsonField(json, "version");
                    string url = JsonField(json, "exe_url");
                    string notes = JsonField(json, "notes");
                    string sizeStr = JsonField(json, "size");
                    long expectSize = 0;
                    long.TryParse(sizeStr, out expectSize);
                    if (string.IsNullOrEmpty(ver) || string.IsNullOrEmpty(url))
                    {
                        if (!silent && form != null) form.UpdateProgress("检查更新失败：版本清单格式不对", 100);
                        else if (!silent) Balloon("检查更新失败：版本清单格式不对");
                        return;
                    }
                    if (CompareVersion(ver, AppInfo.Version) <= 0)
                    {
                        Log("检查更新完成：已是最新 v" + AppInfo.Version);
                        if (!silent && form != null)
                            form.UpdateProgress("已是最新版本 v" + AppInfo.Version, 100);
                        else if (!silent) Balloon("已是最新版本 v" + AppInfo.Version);
                        return;
                    }

                    if (!silent && form != null)
                        form.UpdateProgress("发现新版本 v" + ver, 100);
                    // 有新版本
                    string text = "发现新版本 v" + ver + "\n\n当前版本：v" + AppInfo.Version
                        + (string.IsNullOrEmpty(notes) ? "" : "\n\n更新内容：\n" + notes)
                        + "\n\n是否现在更新？更新时托盘会消失几秒，程序会自动重启。";
                    // 用深色确认框，和主界面统一；后台线程必须切到 UI 线程弹。
                    // 拿不到窗口时退回系统弹窗，保证功能不丢。
                    System.Windows.MessageBoxResult r = System.Windows.MessageBoxResult.No;
                    bool asked = false;
                    try
                    {
                        if (form != null)
                        {
                            form.Dispatcher.Invoke(new Action(delegate
                            {
                                r = HeadsetUi.DarkDialog.Ask(form, "发现新版本 v" + ver, text,
                                    "立即更新", "稍后", "关闭");
                            }));
                            asked = true;
                        }
                    }
                    catch { asked = false; }
                    if (!asked)
                    {
                        var rr = MessageBox.Show(text, "检查更新",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                        r = rr == DialogResult.Yes
                            ? System.Windows.MessageBoxResult.Yes
                            : System.Windows.MessageBoxResult.No;
                    }
                    if (r == System.Windows.MessageBoxResult.Yes) ApplyUpdate(url, ver, expectSize);
                    else Log("发现新版本 v" + ver + "，用户暂不更新");
                }
                catch (Exception ex)
                {
                    Log("检查更新失败：" + ex.Message);
                    if (!silent && form != null) form.UpdateProgress("检查更新失败：" + ex.Message, 100);
                    else if (!silent) Balloon("检查更新失败：无法连接 GitHub\n" + ex.Message);
                }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref updateBusy, 0);
                    if (!silent && form != null) form.SetUpdateBusy(false);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        // ================= 静默自动更新 =================
        // 流程：后台静默检查 → 有新版就下载到 <root>\update\pending.exe
        //      → 下次启动时由 Entry.Main 最早期完成替换（用户完全无感）。
        // 与手动「检查更新」的区别：不弹窗、不气泡、不打断；失败下次重试。

        void StartAutoUpdateLoop()
        {
            var t = new Thread(delegate()
            {
                // 延迟 60 秒：避开启动期的设备枚举/界面初始化
                Thread.Sleep(60 * 1000);
                bool first = true;
                while (true)
                {
                    try
                    {
                        if (cfg.AutoUpdate) SilentUpdateCheck();
                        else if (first) CheckAndOfferUpdate();   // 没开自动更新：本次启动检查一次
                    }
                    catch (Exception ex) { Log("自动更新检查异常：" + ex.Message); }
                    first = false;
                    Thread.Sleep(12 * 3600 * 1000);
                }
            });
            t.IsBackground = true;
            t.Name = "AutoUpdate";
            t.Start();
        }

        // —— 未开启自动更新时：启动检查一次 → 主窗口提示条 ——
        string offerVer, offerNotes, offerUrl;
        long offerSize;
        bool bannerDismissed;

        void CheckAndOfferUpdate()
        {
            string json = DownloadManifest();
            string ver = JsonField(json, "version");
            string url = JsonField(json, "exe_url");
            string notes = JsonField(json, "notes");
            long size = 0;
            long.TryParse(JsonField(json, "size"), out size);
            if (string.IsNullOrEmpty(ver) || string.IsNullOrEmpty(url)) return;
            if (CompareVersion(ver, AppInfo.Version) <= 0)
            {
                Log("启动检查：已是最新 v" + AppInfo.Version);
                return;
            }
            offerVer = ver; offerUrl = url; offerSize = size; offerNotes = notes;
            Log("启动检查：发现新版本 v" + ver + "，在主窗口显示更新提示条");
            ShowOfferBanner();
        }

        void ShowOfferBanner()
        {
            if (offerVer == null || bannerDismissed || form == null) return;
            form.ShowUpdateBanner(offerVer, offerNotes,
                delegate { OnBannerUpdateClicked(); },
                delegate { bannerDismissed = true; });
        }

        void OnBannerUpdateClicked()
        {
            if (offerVer == null) return;
            try { form.SetUpdateBannerText("正在下载 v" + offerVer + " …"); } catch { }
            ApplyUpdate(offerUrl, offerVer, offerSize);
        }

        void SilentUpdateCheck()
        {
            string dir = Path.Combine(root, "update");
            string pendingExe = Path.Combine(dir, "pending.exe");
            string pendingTxt = Path.Combine(dir, "pending.txt");
            if (File.Exists(pendingExe)) return;   // 已有待应用的更新包

            string json = DownloadManifest();      // 内部单源 12 秒超时
            string ver = JsonField(json, "version");
            string url = JsonField(json, "exe_url");
            string sizeStr = JsonField(json, "size");
            long expectSize = 0;
            long.TryParse(sizeStr, out expectSize);
            if (string.IsNullOrEmpty(ver) || string.IsNullOrEmpty(url)) return;

            if (CompareVersion(ver, AppInfo.Version) <= 0)
            {
                Log("静默更新检查：已是最新 v" + AppInfo.Version);
                return;
            }

            Log("静默更新：发现新版本 v" + ver + "，后台下载…");
            try { Directory.CreateDirectory(dir); }
            catch (Exception ex) { Log("静默更新创建目录失败：" + ex.Message); return; }

            string tmp = pendingExe + ".dl";
            string derr2;
            if (!DownloadUpdatePackage(url, ver, tmp, expectSize, null, out derr2))
            {
                Log("静默更新：下载失败 " + derr2 + "（下次重试）");
                try { File.Delete(tmp); } catch { }
                return;
            }
            try
            {
                if (File.Exists(pendingExe)) File.Delete(pendingExe);
                File.Move(tmp, pendingExe);
                File.WriteAllText(pendingTxt, ver, Encoding.UTF8);
                Log("静默更新：v" + ver + " 已下载，下次启动自动应用");
            }
            catch (Exception ex)
            {
                Log("静默更新：保存更新包失败 " + ex.Message);
                try { File.Delete(tmp); } catch { }
            }
        }

        /// <summary>
        /// 下载更新包（多源）：先 manifest 的 exe_url（raw），失败再试 GitHub Release 资产地址
        /// （github.com -> release-assets，实测可达性比 raw 域稳）。校验大小，防截断 exe 被覆盖。
        /// </summary>
        static bool DownloadUpdatePackage(string url, string ver, string dest, long expectSize,
            System.Net.DownloadProgressChangedEventHandler onProgress, out string err)
        {
            err = null;
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(url)) candidates.Add(url);
            if (!string.IsNullOrEmpty(ver))
            {
                string clean = ver.Trim().TrimStart('v', 'V');
                if (clean.Length > 0)
                {
                    string rel = "https://github.com/Rinmoonrobot27K/headset-audio-switch-releases/releases/download/v"
                        + clean + "/HeadsetAudioSwitch.exe";
                    if (!candidates.Contains(rel)) candidates.Add(rel);
                }
            }
            if (candidates.Count == 0) { err = "没有下载地址"; return false; }

            foreach (string u in candidates)
            {
                try { if (File.Exists(dest)) File.Delete(dest); } catch { }
                bool failed = false;
                Exception derr = null;
                try
                {
                    using (var wc = new System.Net.WebClient())
                    {
                        wc.Headers.Add("User-Agent", "HeadsetAudioSwitch/" + AppInfo.Version);
                        if (onProgress != null) wc.DownloadProgressChanged += onProgress;
                        var done = new ManualResetEvent(false);
                        wc.DownloadFileCompleted += delegate(object s2, System.ComponentModel.AsyncCompletedEventArgs e2)
                        {
                            failed = e2.Error != null || e2.Cancelled;
                            derr = e2.Error;
                            done.Set();
                        };
                        wc.DownloadFileAsync(new Uri(u), dest);
                        if (!done.WaitOne(180000))
                        {
                            try { wc.CancelAsync(); } catch { }
                            failed = true;
                            derr = new Exception("下载超时");
                        }
                    }
                }
                catch (Exception ex) { failed = true; derr = ex; }
                if (failed)
                {
                    err = derr != null ? derr.Message : "下载失败/取消";
                    continue;
                }
                long len = 0;
                try { len = new FileInfo(dest).Length; } catch { }
                if (expectSize > 0 && len != expectSize)
                {
                    err = "大小不符（期望 " + expectSize + "，实际 " + len + "）";
                    continue;
                }
                err = null;
                return true;
            }
            return false;
        }

        void ApplyUpdate(string url, string ver, long expectSize)
        {
            try
            {
                string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "HeadsetAudioSwitch_update.exe");
                // 多源：manifest 的 exe_url（raw）失败时自动尝试 GitHub Release 资产地址
                if (form != null) form.UpdateProgress("正在下载 v" + ver + " …", 0);
                System.Net.DownloadProgressChangedEventHandler prog = delegate(object s2, System.Net.DownloadProgressChangedEventArgs e2)
                {
                    if (form != null)
                    {
                        form.UpdateProgress("正在下载 v" + ver + " … " + e2.ProgressPercentage + "%",
                            e2.ProgressPercentage);
                        form.SetUpdateBannerText("正在下载 v" + ver + " … " + e2.ProgressPercentage + "%");
                    }
                };
                string derr;
                if (!DownloadUpdatePackage(url, ver, tmp, expectSize, prog, out derr))
                {
                    Log("更新包下载失败：" + derr);
                    if (form != null) form.UpdateProgress("更新包下载失败：" + derr, 100);
                    else Balloon("更新包下载失败：" + derr);
                    try { System.IO.File.Delete(tmp); } catch { }
                    return;
                }
                // exe 正在运行无法自替换：交给批处理，等本进程正常退出后覆盖并重启
                string self = Application.ExecutablePath;
                string bat = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hs_apply_update.bat");
                var sb = new StringBuilder();
                sb.AppendLine("@echo off");
                sb.AppendLine("setlocal enabledelayedexpansion");
                sb.AppendLine("set SRC=" + tmp);
                sb.AppendLine("set DST=" + self);
                // 原来越等 3 秒就 copy，但本程序退出时要排空 HID（最长 10 秒），
                // 3 秒时 exe 还被占用着 → copy 失败且无任何提示，用户以为更新了。
                // 改成重试最多 60 秒，只有 copy 成功才重启新版本。
                sb.AppendLine("set n=0");
                sb.AppendLine(":retry");
                sb.AppendLine("copy /y \"!SRC!\" \"!DST!\" >nul 2>&1");
                sb.AppendLine("if not errorlevel 1 goto ok");
                sb.AppendLine("set /a n+=1");
                sb.AppendLine("if !n! geq 60 goto fail");
                sb.AppendLine("timeout /t 1 /nobreak >nul");
                sb.AppendLine("goto retry");
                sb.AppendLine(":ok");
                sb.AppendLine("ping -n 3 127.0.0.1 >nul");
                sb.AppendLine("start \"\" \"!DST!\" --after-update");
                sb.AppendLine("del \"!SRC!\" >nul 2>&1");
                sb.AppendLine("del \"%~f0\"");
                sb.AppendLine("exit /b 0");
                sb.AppendLine(":fail");
                sb.AppendLine("echo [%DATE% %TIME%] update failed: target locked > \"!DST!.update.log\"");
                sb.AppendLine("start \"\" \"!DST!\" --after-update");
                sb.AppendLine("del \"%~f0\"");
                sb.AppendLine("exit /b 1");
                System.IO.File.WriteAllText(bat, sb.ToString(), Encoding.Default);
                Log("已下载 v" + ver + "，准备重启完成更新");
                if (form != null) form.UpdateProgress("更新已就绪，程序即将重启…", 100);
                if (form == null) Balloon("正在更新到 v" + ver + "，程序即将重启…");
                Entry.RunBat(bat);   // 显式 cmd 执行（不走 .bat 关联）
                Thread.Sleep(600);   // 让气泡先显示出来（bat 会自己等到文件可写）
                Exit();              // 走正常退出（含排空与关句柄），不强制结束
            }
            catch (Exception ex)
            {
                Log("更新失败：" + ex.Message);
                if (form != null) form.UpdateProgress("更新失败：" + ex.Message, 100);
                else Balloon("更新失败：" + ex.Message);
            }
        }
    }

    // 版本信息（语义化版本：MAJOR.MINOR.PATCH）
    // MAJOR 架构级变更 / MINOR 新增功能 / PATCH 修 bug
    public static class AppInfo
    {
        public const string Version = "1.3.52";
        public const string BuildDate = "2026-12-08";

        /// <summary>
        /// 程序所在目录（App 启动时赋值）。
        /// 给 WpfUi 等拿不到 App 字段的地方用，例如"打开日志文件"需要绝对路径。
        /// </summary>
        public static string Root;
    }

    /// <summary>
    /// 实例间命令通道（命名管道）。
    /// 用途：新实例带 --exit 启动时通知已运行实例正常退出，
    /// 这样部署脚本能安全替换 exe 而不用强杀（强杀会让接收器假死）。
    /// </summary>
    static class InstanceCmd
    {
        const string PIPE = "HeadsetAudioSwitch.Cmd";

        public static bool Send(string cmd)
        {
            try
            {
                using (var pipe = new System.IO.Pipes.NamedPipeClientStream(".", PIPE, System.IO.Pipes.PipeDirection.Out))
                {
                    pipe.Connect(2000);
                    using (var w = new System.IO.StreamWriter(pipe))
                    {
                        w.WriteLine(cmd);
                        w.Flush();
                    }
                    return true;
                }
            }
            catch { return false; }
        }

        public static void Listen(Action<string> onCommand)
        {
            var t = new Thread(delegate()
            {
                while (true)
                {
                    try
                    {
                        using (var pipe = new System.IO.Pipes.NamedPipeServerStream(PIPE, System.IO.Pipes.PipeDirection.In))
                        {
                            pipe.WaitForConnection();
                            using (var r = new System.IO.StreamReader(pipe))
                            {
                                string cmd = r.ReadLine();
                                if (!string.IsNullOrEmpty(cmd) && onCommand != null)
                                    onCommand(cmd.Trim().ToLowerInvariant());
                            }
                        }
                    }
                    catch { Thread.Sleep(1000); }
                }
            });
            t.IsBackground = true;
            t.Name = "InstanceCmd";
            t.Start();
        }
    }

class Entry
    {

        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);

        static Mutex singleInstance;

        // ---- 阻止第三方 DLL 注入（游戏加加等覆盖层）----
        // PROCESS_MITIGATION_POLICY.ProcessSignaturePolicy = 8
        // Flags 0x1 = MicrosoftSignedOnly：只允许微软签名的二进制
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetProcessMitigationPolicy(int policy, IntPtr buffer, UIntPtr size);

        // 进程级错误模式：抑制系统弹框。
        // 启用签名策略后，第三方注入（NVIDIA nvspcap64.dll、腾讯 tsbx.dll 等）
        // 会被拒绝加载，Windows 加载器默认会弹"损坏的映像"对话框（0xc0000428）。
        // 这些注入本来就是我们主动拦的，不该用系统弹框打扰用户。
        [DllImport("kernel32.dll")]
        static extern uint SetErrorMode(uint uMode);

        const uint SEM_FAILCRITICALERRORS = 0x0001;
        const uint SEM_NOGPFAULTERRORBOX  = 0x0002;
        const uint SEM_NOOPENFILEERRORBOX = 0x8000;

        static void SilenceSystemErrorBoxes()
        {
            try { SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX); }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MitigationFlags { public uint Flags; }

        /// <summary>
        /// 只允许微软签名的 DLL 加载，从而拒绝游戏加加/腾讯/NVIDIA 等覆盖层的注入。
        /// 必须在加载 WPF 之前调用（策略对后续的加载生效）。
        /// 失败不报错：老系统不支持或已被其它策略锁定，程序照常运行。
        /// </summary>
        /// <summary>
        /// 下次启动时应用静默下载的更新：<root>\update\pending.exe + pending.txt（版本号）。
        /// 返回 true 表示已交给批处理替换、当前进程应立即退出。
        /// 只尝试一次（先删 pending.txt）：替换失败也不会陷入"每次启动都闪退"的循环。
        /// </summary>
        static bool TryApplyPendingUpdate()
        {
            string root = EarlyRoot();
            string dir = Path.Combine(root, "update");
            string pendingExe = Path.Combine(dir, "pending.exe");
            string pendingTxt = Path.Combine(dir, "pending.txt");
            if (!File.Exists(pendingExe) || !File.Exists(pendingTxt)) return false;

            string ver = "";
            try { ver = File.ReadAllText(pendingTxt, Encoding.UTF8).Trim(); } catch { }
            try { File.Delete(pendingTxt); } catch { }

            if (string.IsNullOrEmpty(ver) || App.CompareVersion(ver, AppInfo.Version) <= 0)
            {
                try { File.Delete(pendingExe); } catch { }
                return false;
            }

            try
            {
                string self = Application.ExecutablePath;
                string bat = Path.Combine(Path.GetTempPath(), "hs_apply_pending.bat");
                var sb = new StringBuilder();
                sb.AppendLine("@echo off");
                sb.AppendLine("setlocal enabledelayedexpansion");
                sb.AppendLine("set SRC=" + pendingExe);
                sb.AppendLine("set DST=" + self);
                // 本进程此刻还没初始化 HID，几乎立刻退出；仍保留重试兜底（杀软/索引占用）
                sb.AppendLine("set n=0");
                sb.AppendLine(":retry");
                sb.AppendLine("copy /y \"!SRC!\" \"!DST!\" >nul 2>&1");
                sb.AppendLine("if not errorlevel 1 goto ok");
                sb.AppendLine("set /a n+=1");
                sb.AppendLine("if !n! geq 30 goto fail");
                sb.AppendLine("timeout /t 1 /nobreak >nul");
                sb.AppendLine("goto retry");
                sb.AppendLine(":ok");
                sb.AppendLine("ping -n 3 127.0.0.1 >nul");
                sb.AppendLine("start \"\" \"!DST!\" --after-update");
                sb.AppendLine("del \"!SRC!\" >nul 2>&1");
                sb.AppendLine("del \"%~f0\"");
                sb.AppendLine("exit /b 0");
                sb.AppendLine(":fail");
                sb.AppendLine("ping -n 3 127.0.0.1 >nul");
                sb.AppendLine("start \"\" \"!DST!\" --after-update");
                sb.AppendLine("del \"%~f0\"");
                sb.AppendLine("exit /b 1");
                File.WriteAllText(bat, sb.ToString(), Encoding.Default);
                TryLog(root, "INFO", "应用静默更新 v" + ver + "：替换并重启");
                RunBat(bat);
                return true;
            }
            catch (Exception ex)
            {
                TryLog(root, "ERR", "应用静默更新失败：" + ex.Message);
                try { File.Delete(pendingExe); } catch { }
                return false;
            }
        }

        /// <summary>
        /// 显式用 cmd.exe 执行批处理。
        /// 不要 Process.Start(bat) 直接启动：那走系统 .bat 文件关联，
        /// 关联被第三方工具改过时会“打开而不执行”（实测替换没发生、批处理也没有跑）。
        /// </summary>
        internal static void RunBat(string bat)
        {
            var psi = new System.Diagnostics.ProcessStartInfo();
            psi.FileName = "cmd.exe";
            psi.Arguments = "/c \"\"" + bat + "\"\"";
            psi.WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden;
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            System.Diagnostics.Process.Start(psi);
        }

        static string EarlyRoot()
        {
            try { return Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location); }
            catch { return AppDomain.CurrentDomain.BaseDirectory; }
        }

        static void ApplyInjectBlock(string root)
        {
            try
            {
                var flags = new MitigationFlags { Flags = 0x1 };   // MicrosoftSignedOnly
                int size = Marshal.SizeOf(typeof(MitigationFlags));
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(flags, buf, false);
                    bool ok = SetProcessMitigationPolicy(8, buf, (UIntPtr)size);
                    int err = Marshal.GetLastWin32Error();
                    if (ok) TryLog(root, "INFO", "已启用注入拦截：仅允许微软签名 DLL（游戏加加等覆盖层无法注入）");
                    else TryLog(root, "ERR", "注入拦截设置失败（不影响运行），Win32=" + err);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch (Exception ex)
            {
                TryLog(root, "ERR", "注入拦截异常（忽略）：" + ex.Message);
            }
        }

        /// <summary>从 config.ini 读一个 0/1 开关（此时 App 还没构造，单独读一行）</summary>
        static bool ReadSwitch(string root, string key, bool fallback)
        {
            try
            {
                string path = Path.Combine(root, "config.ini");
                if (!File.Exists(path)) return fallback;
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string t = line.Trim();
                    if (t.Length == 0 || t[0] == '#' || t[0] == ';') continue;
                    int i = t.IndexOf('=');
                    if (i <= 0) continue;
                    if (!t.Substring(0, i).Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                    string v = t.Substring(i + 1).Trim();
                    return v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { }
            return fallback;
        }

        [STAThread]
        public static void Main(string[] args)
        {
            // 最早诊断：确认进程真的被拉起、参数是什么（更新重启链路排查）
            try
            {
                File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "switch.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [TRACE] Main 进入 args="
                    + (args == null || args.Length == 0 ? "(无)" : string.Join(" ", args)) + "\r\n",
                    Encoding.UTF8);
            }
            catch { }

            bool created;
            singleInstance = new Mutex(true, "Local\\HeadsetAudioSwitch.SingleInstance", out created);
            bool afterUpdate = false;
            if (args != null)
            {
                foreach (string a in args)
                    if (string.Equals(a, "--after-update", StringComparison.OrdinalIgnoreCase)) afterUpdate = true;
            }
            if (!created && afterUpdate)
            {
                // 更新重启：批处理刚 copy 完就 start，旧实例可能还在退出尾声
                // （文件已可写但互斥量还没释放）。等它退干净再抢锁，避免误走"已有实例 → 退出"。
                for (int i = 0; i < 20; i++)
                {
                    Thread.Sleep(400);
                    try { singleInstance.Dispose(); } catch { }
                    singleInstance = new Mutex(true, "Local\\HeadsetAudioSwitch.SingleInstance", out created);
                    if (created) break;
                }
            }
            if (!created)
            {
                // 已有实例在跑：支持用命令行通知它退出或打开界面
                if (args != null && args.Length > 0)
                {
                    string cmd = (args[0] ?? "").Trim().ToLowerInvariant();
                    if (cmd == "--exit" || cmd == "/exit")
                    {
                        bool ok2 = InstanceCmd.Send("exit");
                        TryLog(EarlyRoot(), ok2 ? "INFO" : "ERR",
                            ok2 ? "已发送 exit 命令" : "exit 命令发送失败：另一个实例的管道无响应");
                        return;
                    }
                    if (cmd == "--open" || cmd == "/open")
                    {
                        bool ok = InstanceCmd.Send("open");
                        TryLog(EarlyRoot(), ok ? "INFO" : "ERR",
                            ok ? "已发送 open 命令" : "open 命令发送失败：另一个实例的管道无响应");
                        return;
                    }
                }
                // 默认行为：把窗口叫到前台，然后退出
                IntPtr hwnd = FindWindow(null, "耳机音频自动切换");
                if (hwnd != IntPtr.Zero)
                {
                    ShowWindow(hwnd, 5);
                    SetForegroundWindow(hwnd);
                }
                return;
            }

            // 启动诊断：记录参数与单实例锁结果（更新重启问题排查用）
            try
            {
                TryLog(EarlyRoot(), "INFO", "进程启动 args=" + (args == null || args.Length == 0 ? "(无)" : string.Join(" ", args))
                    + " afterUpdate=" + afterUpdate + " created=" + created);
            }
            catch { }

            // 有静默下载好的更新：先替换自身并重启（新进程完成真正启动）
            try { if (TryApplyPendingUpdate()) return; } catch { }

            try { SetProcessDPIAware(); } catch { }

            // 尽早设置：必须在任何 WPF/界面加载之前，
            // 否则策略只对"之后"加载的 DLL 生效，等于没拦住已经注入的。
            string earlyRoot;
            try { earlyRoot = Path.GetDirectoryName(Application.ExecutablePath); }
            catch { earlyRoot = AppDomain.CurrentDomain.BaseDirectory; }
            // 先压掉系统错误框：拦注入会让加载失败的第三方 DLL 触发系统弹窗
            SilenceSystemErrorBoxes();
            // 默认不拦：签名策略会连带拒绝 NVIDIA 覆盖层并触发系统弹框，
            // 现在由 render_sw（软件渲染）负责不让监控显示出来
            if (ReadSwitch(earlyRoot, "block_inject", false)) ApplyInjectBlock(earlyRoot);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string root = earlyRoot;
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    // UI 线程异常：不致命，记下来 + 气泡提示，程序继续跑
                    TryLog(root, "UI异常：" + e.Exception);
                    WriteCrash(root, "WinForms UI 线程", e.Exception, true);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    // 未捕获异常必然带走进程，先把现场留下
                    TryLog(root, "致命异常：" + e.ExceptionObject);
                    WriteCrash(root, "AppDomain 未处理", e.ExceptionObject as Exception, true);
                };
                Application.Run(new App(root));
            }
            catch (Exception ex)
            {
                TryLog(root, "启动/运行异常：" + ex);
                WriteCrash(root, "启动流程", ex, true);
            }
            finally
            {
                try { singleInstance.ReleaseMutex(); } catch { }
            }
        }

        static void TryLog(string root, string msg)
        {
            TryLog(root, "ERR", msg);
        }

        static void TryLog(string root, string level, string msg)
        {
            try
            {
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + level + "] " + msg + "\r\n";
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

        // ---- 崩溃兜底 ----
        // 托盘存在时由 App 赋值，用于崩溃时弹气泡（比系统对话框友好）
        public static Action<string> Notify;
        static int crashNoticeShown = 0;

        /// <summary>
        /// 记录崩溃到独立的 crash.log。
        /// 不写 switch.log 的原因：那个文件会被轮转删除，崩溃信息可能正好丢掉。
        /// crash.log 只保留后半段，避免无限增长。
        /// </summary>
        public static void WriteCrash(string root, string source, Exception ex, bool notice)
        {
            string text = "(无异常对象)";
            try
            {
                if (ex != null)
                    text = ex.GetType().FullName + ": " + ex.Message + "\r\n" + ex.StackTrace;
            }
            catch { }

            try
            {
                string dir = string.IsNullOrEmpty(root) ? AppDomain.CurrentDomain.BaseDirectory : root;
                string path = Path.Combine(dir, "crash.log");
                var sb = new StringBuilder();
                sb.AppendLine("========================================");
                sb.AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  [" + source + "]");
                sb.AppendLine("版本 " + AppInfo.Version + " / " + Environment.OSVersion);
                sb.AppendLine(text);
                sb.AppendLine();

                try
                {
                    if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024)
                    {
                        string old = File.ReadAllText(path, Encoding.UTF8);
                        File.WriteAllText(path, old.Substring(old.Length / 2), Encoding.UTF8);
                    }
                }
                catch { }
                File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
            }
            catch { }

            // 用户可见提示：只提示一次，避免异常风暴刷屏
            if (!notice) return;
            if (System.Threading.Interlocked.Exchange(ref crashNoticeShown, 1) == 1) return;
            try
            {
                if (Notify != null)
                {
                    Notify("程序遇到问题，详情已写入 crash.log");
                    return;
                }
            }
            catch { }
            try
            {
                MessageBox.Show(
                    "程序遇到一个问题，已记录到程序目录下的 crash.log。\n\n" + text,
                    "耳机音频自动切换", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }
    }



    /// <summary>托盘菜单深色配色（与主界面/小窗同一套色值）</summary>
    class DarkMenuColorTable : ProfessionalColorTable
    {
        static Color C(int r, int g, int b) { return Color.FromArgb(r, g, b); }
        public static readonly Color Bg      = C(0x1A, 0x1D, 0x24);
        public static readonly Color Hover   = C(0x2E, 0x34, 0x40);
        public static readonly Color Accent  = C(0x4A, 0x7B, 0xF7);
        public static readonly Color BorderC = C(0x34, 0x3A, 0x48);
        public static readonly Color TextC   = C(0xE6, 0xEA, 0xF2);
        public static readonly Color DimC    = C(0x8A, 0x93, 0xA6);

        public override Color ToolStripDropDownBackground { get { return Bg; } }
        public override Color ImageMarginGradientBegin   { get { return Bg; } }
        public override Color ImageMarginGradientMiddle  { get { return Bg; } }
        public override Color ImageMarginGradientEnd     { get { return Bg; } }
        public override Color MenuItemSelected            { get { return Hover; } }
        public override Color MenuItemSelectedGradientBegin { get { return Hover; } }
        public override Color MenuItemSelectedGradientEnd   { get { return Hover; } }
        public override Color MenuItemPressedGradientBegin  { get { return Hover; } }
        public override Color MenuItemPressedGradientEnd    { get { return Hover; } }
        public override Color MenuItemBorder              { get { return Hover; } }
        public override Color MenuBorder                  { get { return BorderC; } }
        public override Color SeparatorDark               { get { return BorderC; } }
        public override Color SeparatorLight              { get { return BorderC; } }
    }

    /// <summary>
    /// 托盘菜单渲染器：圆角底色 + 圆角悬停 + 文字垂直居中。
    /// 文字用 TextRenderer（GDI，和系统菜单同引擎）而不是 Graphics.DrawString，
    /// 前者基线与 WinForms 的度量一致，不会显得偏上。
    /// </summary>
    class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkMenuColorTable()) { RoundedEdges = false; }

        public static GraphicsPath Round(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            if (r.Width < radius * 2 || r.Height < radius * 2) { path.AddRectangle(r); return path; }
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Round(e.ToolStrip.ClientRectangle, 10))
            using (var b = new SolidBrush(DarkMenuColorTable.Bg))
                g.FillPath(b, path);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = e.ToolStrip.ClientRectangle;
            r.Width -= 1; r.Height -= 1;
            using (var path = Round(r, 10))
            using (var p = new Pen(DarkMenuColorTable.BorderC))
                g.DrawPath(p, path);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var item = e.Item;
            if (!item.Selected || !item.Enabled) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(4, 2, item.Width - 8, item.Height - 4);
            using (var path = Round(r, 6))
            using (var b = new SolidBrush(DarkMenuColorTable.Hover))
                g.FillPath(b, path);
            using (var ab = new SolidBrush(DarkMenuColorTable.Accent))
                g.FillRectangle(ab, new Rectangle(r.Left + 3, r.Top + 6, 3, r.Height - 12));
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var g = e.Graphics;
            var r = e.Item.ContentRectangle;
            var textRect = new Rectangle(r.Left + 10, r.Top, Math.Max(0, r.Width - 18), r.Height);
            var color = e.Item.Enabled ? DarkMenuColorTable.TextC : DarkMenuColorTable.DimC;
            TextRenderer.DrawText(g, e.Text, e.Item.Font, textRect, color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
                TextFormatFlags.EndEllipsis);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            var g = e.Graphics;
            int y = e.Item.Height / 2;
            using (var p = new Pen(DarkMenuColorTable.BorderC))
                g.DrawLine(p, e.Item.ContentRectangle.Left + 3, y,
                    e.Item.ContentRectangle.Right - 3, y);
        }
    }

    /// <summary>
    /// 游戏加加监控悬浮窗压制。
    ///
    /// 游戏加加的"监控"是顶层置顶（WS_EX_TOPMOST）窗口，会盖在我们的小窗/主窗上面，
    /// 而 Windows 没有"在自己窗口上挖洞"的机制，只能让它让位。
    ///
    /// 做法：我们窗口出现时，把**属于游戏加加进程、当前置顶、且与我们窗口有重叠**的
    /// 窗口降一级（HWND_NOTOPMOST）。不隐藏、不改它的配置、不动它的内容，
    /// 只是不再压在我们上面；我们窗口关闭时恢复原来置顶。
    /// 游戏加加若自己又抢回去，靠外层定时器周期性再压一次。
    /// </summary>
    static class OsdGuard
    {
        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hWnd, int index);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool IsWindow(IntPtr hWnd);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        const int GWL_EXSTYLE = -20;
        const int WS_EX_TOPMOST = 0x00000008;
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;

        // 被我们降级的窗口 + 它原来的矩形。
        // 记录矩形的原因：游戏加加检测到"自己不是置顶"时会走一次自动吸附，
        // 位置会被它自己改掉（用户就得进游戏加加点"恢复默认位置"）。
        // 我们关窗时连位置一起还原，避免这个副作用。
        class Demoted
        {
            public IntPtr Hwnd;
            public RECT Rect;
            public DateTime At;      // 降级时刻：只在这之后的很短时间内纠正位移
        }
        static readonly List<Demoted> _demoted = new List<Demoted>();
        // 缓存游戏加加的顶层窗口句柄：EnumWindows 全量枚举比较重，
        // 缩短检查间隔后不能每轮都做，所以 5 秒刷新一次列表，中间只查这些句柄。
        static readonly List<IntPtr> _known = new List<IntPtr>();
        static DateTime _knownAt = DateTime.MinValue;
        static HashSet<int> _pids = new HashSet<int>();
        static DateTime _pidsAt = DateTime.MinValue;

        static bool IsTargetProcess(string name)
        {
            // 游戏加加会跑多个实例（GamePP / GPPPlatform / GameManagerService3），
            // 监控悬浮窗不一定在主进程里，所以按前缀统一匹配
            return name.StartsWith("GamePP", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("GPPPlatform", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("GameManager", StringComparison.OrdinalIgnoreCase);
        }

        static void RefreshPids()
        {
            if ((DateTime.Now - _pidsAt).TotalSeconds < 5) return;   // 进程列表不便宜，5 秒刷一次
            _pidsAt = DateTime.Now;
            var set = new HashSet<int>();
            try
            {
                foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcesses())
                {
                    try { if (IsTargetProcess(p.ProcessName)) set.Add(p.Id); }
                    catch { }
                }
            }
            catch { }
            _pids = set;
        }

        /// <summary>把压在 myHwnd 上的游戏加加置顶窗口降级。返回处理了多少个。</summary>
        public static int Suppress(IntPtr myHwnd)
        {
            if (myHwnd == IntPtr.Zero) return 0;
            RefreshPids();
            if (_pids.Count == 0) return 0;

            RECT my;
            if (!GetWindowRect(myHwnd, out my)) return 0;

            // 每 2 秒重建一次"游戏加加窗口"清单（窗口会重建，句柄会变）
            if ((DateTime.Now - _knownAt).TotalSeconds > 2 || _known.Count == 0)
            {
                _knownAt = DateTime.Now;
                _known.Clear();
                try
                {
                    EnumWindows(delegate(IntPtr h, IntPtr l)
                    {
                        try
                        {
                            uint pid;
                            GetWindowThreadProcessId(h, out pid);
                            if (_pids.Contains((int)pid)) _known.Add(h);
                        }
                        catch { }
                        return true;
                    }, IntPtr.Zero);
                }
                catch { }
            }

            // 每轮只检查缓存里的句柄：可见 + 置顶 + 与我们重叠
            var hits = new List<IntPtr>();
            foreach (IntPtr h in _known)
            {
                try
                {
                    if (!IsWindow(h)) continue;
                    if (!IsWindowVisible(h)) continue;
                    if ((GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0) continue;

                    RECT r;
                    if (!GetWindowRect(h, out r)) continue;
                    // 只处理真正与我们窗口重叠的（其它区域的监控保持原样）
                    bool overlap = r.Left < my.Right && r.Right > my.Left
                                && r.Top < my.Bottom && r.Bottom > my.Top;
                    if (!overlap) continue;
                    hits.Add(h);
                }
                catch { }
            }

            // 先处理"已被降级过"的窗口：游戏加加检测到不是置顶会走一次自动吸附，
            // 位置会被它自己改掉。只在降级后 5 秒内纠正，之后的位置变化一律不管
            // （避免把游戏内合理移动、用户手动拖动拉回旧位置）。
            foreach (Demoted d in _demoted)
            {
                try
                {
                    if (!IsWindow(d.Hwnd)) continue;
                    if ((DateTime.Now - d.At).TotalSeconds > 5) continue;
                    RECT now;
                    if (!GetWindowRect(d.Hwnd, out now)) continue;
                    bool moved = now.Left != d.Rect.Left || now.Top != d.Rect.Top
                              || (now.Right - now.Left) != (d.Rect.Right - d.Rect.Left)
                              || (now.Bottom - now.Top) != (d.Rect.Bottom - d.Rect.Top);
                    if (!moved) continue;
                    SetWindowPos(d.Hwnd, HWND_NOTOPMOST,
                        d.Rect.Left, d.Rect.Top,
                        d.Rect.Right - d.Rect.Left, d.Rect.Bottom - d.Rect.Top,
                        SWP_NOACTIVATE);
                }
                catch { }
            }

            foreach (IntPtr h in hits)
            {
                RECT before;
                bool hasRect = GetWindowRect(h, out before);
                if (SetWindowPos(h, HWND_NOTOPMOST, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE))
                {
                    bool known = false;
                    foreach (var d in _demoted) if (d.Hwnd == h) { known = true; break; }
                    if (!known && hasRect)
                        _demoted.Add(new Demoted { Hwnd = h, Rect = before, At = DateTime.Now });
                }
            }
            return hits.Count;
        }

        /// <summary>恢复被降级的窗口置顶状态（位置在上面已就地纠正，这里不动）</summary>
        public static void Restore()
        {
            foreach (Demoted d in _demoted)
            {
                try
                {
                    if (!IsWindow(d.Hwnd)) continue;
                    SetWindowPos(d.Hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                }
                catch { }
            }
            _demoted.Clear();
        }
    }
}
