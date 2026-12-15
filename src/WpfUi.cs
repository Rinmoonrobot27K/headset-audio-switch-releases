// WpfUi.cs — WPF 界面层（主窗口 / 小窗 / 托盘菜单）
//
// 与 HeadsetAudioSwitch.cs 混用：WinForms 跑消息循环，WPF 负责显示。
// 两套框架有同名类型（Application/MessageBox/Brushes/Point/Color/HorizontalAlignment），
// 所以这里统一用别名：W = System.Windows，WM = Media，WC = Controls，WF = Forms
//
// 逻辑层（Audio / Dongle / Worker / Config）完全不动，界面只通过 Action 回调与 App 交互。

using System;
using System.Collections.Generic;
using Has;                      // 主程序里的 HeadsetState 等类型
using W = System.Windows;
using WC = System.Windows.Controls;
using WM = System.Windows.Media;
using WE = System.Windows.Media.Effects;
using WA = System.Windows.Media.Animation;
using WI = System.Windows.Input;
using WCP = System.Windows.Controls.Primitives;
using WP = System.Windows.Media.Imaging;

namespace HeadsetUi
{
    /// <summary>
    /// WPF 宿主：界面跑在 WinForms 主线程上，额外的 DispatcherFrame 由 WinForms 定时器驱动。
    ///
    /// 方案说明（试过两条路后确定的）：
    /// - 独立 STA 线程跑 Application.Run：窗口能建但 Show 不出来，还会卡死主线程
    /// - 完全不跑 Dispatcher：窗口创建即抛「调用线程无法访问此对象」
    /// 现在：在主线程建 Application，用 WinForms Timer 周期性推 DispatcherFrame，
    /// 两个消息循环都在主线程上，不存在跨线程访问。
    /// </summary>
    public static class WpfHost
    {
        static W.Application _app;
        static System.Windows.Forms.Timer _pump;
        static readonly object _lock = new object();

        /// <summary>
        /// 是否使用 WPF 软件渲染。
        /// 目的：游戏加加按"进程是否拉起 D3D 渲染设备"判定游戏，一旦判定就注入 SDK 并显示监控。
        /// 走软件渲染可以不创建 D3D 设备，从源头避开这种误判，且不影响 NVIDIA 等覆盖层。
        /// </summary>
        public static bool SoftwareRender = false;

        public static void Init()
        {
            lock (_lock)
            {
                if (_app != null) return;

                // 必须在任何窗口创建之前设置，否则渲染管线已经按硬件模式初始化了
                if (SoftwareRender)
                {
                    try
                    {
                        W.Media.RenderOptions.ProcessRenderMode =
                            System.Windows.Interop.RenderMode.SoftwareOnly;
                        if (Logger != null) Logger("已启用软件渲染（规避游戏加加对 D3D 的误判）");
                    }
                    catch (Exception ex)
                    {
                        if (Logger != null) Logger("设置软件渲染失败（忽略）：" + ex.Message);
                    }
                }
                _app = new W.Application();
                _app.ShutdownMode = W.ShutdownMode.OnExplicitShutdown;

                // WPF 线程上的未处理异常：记到 crash.log 并标记已处理，
                // 否则整个 UI 线程会直接终止（比如某个控件模板解析失败）。
                _app.DispatcherUnhandledException += delegate(object s,
                    System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
                {
                    Has.Entry.WriteCrash(Has.AppInfo.Root, "WPF UI 线程", e.Exception, true);
                    e.Handled = true;
                };

                // 不启动任何消息泵：WPF 控件在主线程创建后，
                // Show() 会注册到 WinForms 的消息循环上，不需要额外驱动。
                // （试过 Timer+PushFrame，会阻塞主线程导致托盘菜单点不动）
            }
        }

        /// <summary>处理 WPF Dispatcher 队列中已排队的操作（只处理现有项，立即返回）</summary>
        static void PumpOnce()
        {
            if (_pumping) return;   // 防重入：上一次还没处理完就跳过，避免堆积
            _pumping = true;
            try
            {
                var q = _app != null ? _app.Dispatcher : null;
                if (q == null || q.HasShutdownStarted || q.HasShutdownFinished) return;

                var frame = new System.Windows.Threading.DispatcherFrame();
                // 在队列尾部插一个「退出 frame」的操作：处理完当前积压就返回
                q.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                    new Action(delegate { frame.Continue = false; }));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
            }
            catch { }
            finally { _pumping = false; }
        }

        static bool _pumping;

        /// <summary>把动作丢到 WPF UI 线程执行（已经是 UI 线程就直接跑）</summary>
        public static void OnUi(Action a)
        {
            if (a == null) return;
            try
            {
                if (_app == null || _app.Dispatcher.CheckAccess()) { a(); return; }
                _app.Dispatcher.Invoke(a);
            }
            catch (Exception ex) { try { WpfLog("WpfHost.OnUi 失败：" + ex); } catch { } }
        }

        /// <summary>异步版本</summary>
        public static void Post(Action a)
        {
            if (a == null) return;
            try
            {
                if (_app == null || _app.Dispatcher.CheckAccess()) { a(); return; }
                _app.Dispatcher.BeginInvoke(a);
            }
            catch (Exception ex) { try { WpfLog("WpfHost.Post 失败：" + ex); } catch { } }
        }

        public static Action<string> Logger;
        static void WpfLog(string msg) { if (Logger != null) Logger(msg); }

        /// <summary>
        /// 关闭 WPF。注意：不能用 Application.Shutdown() ——
        /// 我们没调过 Application.Run，Shutdown 会去等一个不存在的主循环，直接卡死。
        /// 只停定时器、关掉 Dispatcher 即可。
        /// </summary>
        public static void Shutdown()
        {
            try { if (_pump != null) { _pump.Stop(); _pump.Dispose(); _pump = null; } } catch { }
            try
            {
                if (_app != null)
                {
                    var d = _app.Dispatcher;
                    _app = null;
                    if (d != null && !d.HasShutdownStarted) d.InvokeShutdown();
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// 兼容层：让 WPF 窗口也具备 WinForms 的 InvokeRequired / BeginInvoke / Visible，
    /// 这样 App 类里原有的跨线程 UI 调用代码一行都不用改。
    /// </summary>
    public class WpfCompatWindow : W.Window
    {
        /// <summary>
        /// 在 Closing 里必须延迟隐藏：窗口此时处于"正在关闭"状态，
        /// 同步改 Visibility 会抛 InvalidOperationException，之后再也 Show 不出来。
        /// </summary>
        protected void HideLater()
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    try { Hide(); } catch { }
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch { try { Hide(); } catch { } }
        }

        public bool InvokeRequired
        {
            get { return !Dispatcher.CheckAccess(); }
        }

        public void BeginInvoke(Delegate d)
        {
            try
            {
                if (Dispatcher.CheckAccess()) { d.DynamicInvoke(); return; }
                Dispatcher.BeginInvoke(d);
            }
            catch { }
        }

        /// <summary>窗口句柄（供 OSD 压制等 Win32 操作用）</summary>
        public IntPtr HWnd
        {
            get { try { return new System.Windows.Interop.WindowInteropHelper(this).Handle; } catch { return IntPtr.Zero; } }
        }

        /// <summary>WinForms 风格的 Visible（WPF 叫 IsVisible，且 Set 走 Show/Hide）</summary>
        public bool Visible
        {
            get { return IsVisible; }
            set { if (value) Show(); else Hide(); }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        /// <summary>激活并置前</summary>
        public void ActivateWindow()
        {
            try
            {
                if (!IsVisible) { Show(); return; }
                Activate();
            }
            catch { }
        }

        /// <summary>
        /// 显示主窗口并可靠地置于前景。
        /// 做法：先临时置顶 + Activate，随即取消置顶（经典的前置技巧）。
        /// 不这么做的话，全屏游戏在前台时窗口会开在游戏后面，用户看起来就是"没反应"。
        /// </summary>
        public void ShowSoft()
        {
            try
            {
                // 已经显示着（只是被压到后面）时，Show() 是空操作，
                // 必须先还原最小化状态，再走"临时置顶 + 激活"把它提到最前。
                if (!IsVisible) Show();
                if (WindowState == W.WindowState.Minimized) WindowState = W.WindowState.Normal;

                Topmost = true;
                Activate();
                try
                {
                    var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                    SetForegroundWindow(h);
                }
                catch { }
                // 立刻取消置顶：只借用它把窗口提到前景，不会长期压在别人上面
                Topmost = false;
                Focus();
            }
            catch (Exception ex)
            {
                // 以前这里静默吞掉：窗口没能显示时完全没有线索
                try { if (WpfHost.Logger != null) WpfHost.Logger("ShowSoft 失败：" + ex.Message); } catch { }
            }
        }
    }

    /// <summary>统一配色与控件工厂，全部照 AirFlash 的视觉规格</summary>
    public static class Theme
    {
        public static WM.Color Hex(string h)
        {
            return (WM.Color)WM.ColorConverter.ConvertFromString(h);
        }

        public static WM.SolidColorBrush Brush(string h)
        {
            var b = new WM.SolidColorBrush(Hex(h));
            b.Freeze();
            return b;
        }

        // 配色（从 AirFlash 截图提取）
        public static readonly WM.Color Bg       = Hex("#16181D");
        public static readonly WM.Color Sidebar  = Hex("#1B1F27");
        public static readonly WM.Color Card     = Hex("#232833");
        public static readonly WM.Color CardHover= Hex("#2A303C");
        public static readonly WM.Color Selected = Hex("#2C3648");
        public static readonly WM.Color Accent   = Hex("#4A7BF7");
        public static readonly WM.Color AccentHi = Hex("#6B94FF");
        public static readonly WM.Color Fg       = Hex("#E8EAED");
        public static readonly WM.Color FgDim    = Hex("#8A8F99");
        public static readonly WM.Color Border   = Hex("#2E3542");
        public static readonly WM.Color Green    = Hex("#3FBF6F");
        public static readonly WM.Color Orange   = Hex("#F59E0B");
        public static readonly WM.Color Gray     = Hex("#6B7280");
        public static readonly WM.Color Red      = Hex("#EF4444");

        public const string FontCn = "Microsoft YaHei UI";

        /// <summary>圆角卡片：底色 + 阴影 + 内边距</summary>
        public static WC.Border CardBox(double radius = 12, double padding = 20, bool shadow = true)
        {
            var b = new WC.Border();
            b.CornerRadius = new W.CornerRadius(radius);
            b.Padding = new W.Thickness(padding);
            b.Background = new WM.SolidColorBrush(Card);
            b.BorderBrush = new WM.SolidColorBrush(Border);
            b.BorderThickness = new W.Thickness(1);
            if (shadow) b.Effect = Shadow();
            return b;
        }

        public static WE.DropShadowEffect Shadow(double blur = 20, double depth = 4, double opacity = 0.45)
        {
            var e = new WE.DropShadowEffect();
            e.BlurRadius = blur;
            e.ShadowDepth = depth;
            e.Direction = 270;
            e.Opacity = opacity;
            e.Color = WM.Colors.Black;
            return e;
        }

        public static WC.TextBlock Text(string s, double size = 13, bool bold = false, WM.Color? color = null)
        {
            var t = new WC.TextBlock();
            t.Text = s;
            t.FontSize = size + 1;   // 高 DPI 下小字号偏细，统一加 1px
            t.FontFamily = new WM.FontFamily(FontCn);
            t.FontWeight = bold ? W.FontWeights.SemiBold : W.FontWeights.Normal;
            t.Foreground = new WM.SolidColorBrush(color ?? Fg);
            t.TextWrapping = W.TextWrapping.Wrap;
            return t;
        }

        /// <summary>主按钮（强调色，带 hover 动画）</summary>
        public static WC.Border PrimaryButton(string text, Action onClick)
        {
            var b = ButtonShell(text, Accent, WM.Colors.White, onClick);
            b.MouseEnter += delegate
            {
                var a = new WA.ColorAnimation(Accent, AccentHi, TimeSpan.FromMilliseconds(140));
                ((WM.SolidColorBrush)b.Background).BeginAnimation(WM.SolidColorBrush.ColorProperty, a);
            };
            b.MouseLeave += delegate
            {
                var a = new WA.ColorAnimation(AccentHi, Accent, TimeSpan.FromMilliseconds(140));
                ((WM.SolidColorBrush)b.Background).BeginAnimation(WM.SolidColorBrush.ColorProperty, a);
            };
            return b;
        }

        /// <summary>次要按钮（描边）</summary>
        public static WC.Border GhostButton(string text, Action onClick)
        {
            var b = ButtonShell(text, WM.Color.FromArgb(0, 0, 0, 0), Fg, onClick);
            b.BorderBrush = new WM.SolidColorBrush(Border);
            b.BorderThickness = new W.Thickness(1);
            // 用 Tag 记录"被外部设成了选中态"：选中时不响应悬停，否则 MouseLeave
            // 会把高亮重置成透明，看起来像"高亮没过去"
            b.MouseEnter += delegate
            {
                if (b.Tag == null) b.Background = new WM.SolidColorBrush(CardHover);
            };
            b.MouseLeave += delegate
            {
                if (b.Tag == null) b.Background = new WM.SolidColorBrush(WM.Color.FromArgb(0, 0, 0, 0));
            };
            return b;
        }

        static WC.Border ButtonShell(string text, WM.Color bg, WM.Color fgColor, Action onClick)
        {
            var b = new WC.Border();
            b.CornerRadius = new W.CornerRadius(8);
            b.Padding = new W.Thickness(16, 8, 16, 8);
            b.Background = new WM.SolidColorBrush(bg);
            b.Cursor = WI.Cursors.Hand;
            var t = Text(text, 13, true, fgColor);
            t.HorizontalAlignment = W.HorizontalAlignment.Center;
            t.VerticalAlignment = W.VerticalAlignment.Center;
            b.Child = t;
            b.MouseLeftButtonUp += delegate { if (onClick != null) onClick(); };
            return b;
        }

        /// <summary>分段按钮（三个模式切换用）</summary>
        public static WC.Border Segment(string text, bool active, Action onClick)
        {
            var b = new WC.Border();
            b.CornerRadius = new W.CornerRadius(7);
            b.Padding = new W.Thickness(12, 6, 12, 6);
            b.Margin = new W.Thickness(0, 0, 8, 0);
            b.Background = new WM.SolidColorBrush(active ? Accent : CardHover);
            b.Cursor = WI.Cursors.Hand;
            var t = Text(text, 12, true, active ? WM.Colors.White : FgDim);
            b.Child = t;
            b.MouseLeftButtonUp += delegate { if (onClick != null) onClick(); };
            return b;
        }

        /// <summary>小圆点（状态指示灯）</summary>
        public static WC.Border Dot(WM.Color c, double size = 8)
        {
            var d = new WC.Border();
            d.Width = size;
            d.Height = size;
            d.CornerRadius = new W.CornerRadius(size / 2);
            d.Background = new WM.SolidColorBrush(c);
            d.VerticalAlignment = W.VerticalAlignment.Center;
            return d;
        }

        /// <summary>深色输入框</summary>
        public static WC.TextBox Input(string text = "")
        {
            var t = new WC.TextBox();
            t.Text = text;
            t.FontSize = 13;
            t.FontFamily = new WM.FontFamily(FontCn);
            t.Foreground = new WM.SolidColorBrush(Fg);
            t.CaretBrush = new WM.SolidColorBrush(Fg);
            t.Background = new WM.SolidColorBrush(Bg);
            t.BorderBrush = new WM.SolidColorBrush(Border);
            t.BorderThickness = new W.Thickness(1);
            t.Padding = new W.Thickness(10, 7, 10, 7);
            t.Height = 34;
            return t;
        }

        /// <summary>深色下拉框（自绘，不依赖 WPF ComboBox 的模板）</summary>
        public static DarkCombo Combo()
        {
            return new DarkCombo();
        }

    }

    /// <summary>自绘开关：左文字 + 说明，右侧一个滑动圆点</summary>
    public class ToggleSwitch : WC.Border
    {
        public event EventHandler Changed;

        readonly WC.Border _track;
        readonly WC.Border _knob;
        readonly WC.TextBlock _desc;
        bool _on;

        public ToggleSwitch(string title, string desc)
        {
            Padding = new W.Thickness(0, 6, 0, 6);
            Cursor = WI.Cursors.Hand;

            var grid = new WC.Grid();
            grid.ColumnDefinitions.Add(new WC.ColumnDefinition());
            grid.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = W.GridLength.Auto });

            var left = new WC.StackPanel();
            left.Children.Add(Theme.Text(title, 13, false));
            _desc = Theme.Text(desc, 12, false, Theme.FgDim);
            _desc.Margin = new W.Thickness(0, 3, 12, 0);
            left.Children.Add(_desc);
            grid.Children.Add(left);

            _track = new WC.Border();
            _track.Width = 40;
            _track.Height = 22;
            _track.CornerRadius = new W.CornerRadius(11);
            _track.Background = new WM.SolidColorBrush(Theme.Border);
            _track.VerticalAlignment = W.VerticalAlignment.Center;
            WC.Grid.SetColumn(_track, 1);

            _knob = new WC.Border();
            _knob.Width = 16;
            _knob.Height = 16;
            _knob.CornerRadius = new W.CornerRadius(8);
            _knob.Background = new WM.SolidColorBrush(Theme.FgDim);
            _knob.HorizontalAlignment = W.HorizontalAlignment.Left;
            _knob.VerticalAlignment = W.VerticalAlignment.Center;
            _knob.Margin = new W.Thickness(3, 0, 0, 0);

            var trackGrid = new WC.Grid();
            trackGrid.Children.Add(_knob);
            _track.Child = trackGrid;
            grid.Children.Add(_track);

            Child = grid;
            MouseLeftButtonUp += delegate
            {
                IsOn = !IsOn;
                if (Changed != null) Changed(this, EventArgs.Empty);
            };
        }

        public bool IsOn
        {
            get { return _on; }
            set
            {
                _on = value;
                var target = value ? 19.0 : 3.0;   // 圆点左/右位置
                var anim = new WA.ThicknessAnimation(
                    new W.Thickness(target, 0, 0, 0), TimeSpan.FromMilliseconds(160));
                anim.EasingFunction = new WA.CubicEase { EasingMode = WA.EasingMode.EaseOut };
                _knob.BeginAnimation(W.FrameworkElement.MarginProperty, anim);

                var cAnim = new WA.ColorAnimation(
                    value ? Theme.Accent : Theme.Border, TimeSpan.FromMilliseconds(160));
                ((WM.SolidColorBrush)_track.Background).BeginAnimation(WM.SolidColorBrush.ColorProperty, cAnim);
                _knob.Background = new WM.SolidColorBrush(value ? WM.Colors.White : Theme.FgDim);
            }
        }

        public void SetEnabled(bool enabled)
        {
            Opacity = enabled ? 1.0 : 0.45;
            IsEnabled = enabled;
        }
    }


    /// <summary>细进度条样式：4px 高、圆角、无边框，只有一条填充色</summary>
    public static class SlimProgress
    {
        static W.Style _style;

        public static W.Style Style()
        {
            if (_style != null) return _style;
            string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'" +
                       " xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ProgressBar'>" +
                  "<Setter Property='Template'><Setter.Value>" +
                    "<ControlTemplate TargetType='ProgressBar'>" +
                      "<Grid Background='{TemplateBinding Background}' ClipToBounds='True'>" +
                        "<Border x:Name='PART_Track'/>" +
                        "<Border x:Name='PART_Indicator' HorizontalAlignment='Left'" +
                                " Background='{TemplateBinding Foreground}' CornerRadius='2'/>" +
                      "</Grid>" +
                    "</ControlTemplate>" +
                  "</Setter.Value></Setter>" +
                "</Style>";
            _style = (W.Style)System.Windows.Markup.XamlReader.Parse(xaml);
            return _style;
        }

        public static void Apply(WC.ProgressBar pb)
        {
            pb.Style = Style();
        }
    }

    /// <summary>
    /// 细滚动条样式：只有一根 6px 的圆角竖线，没有箭头按钮和轨道底色。
    /// 系统默认滚动条（带三角箭头、灰槽）放在深色界面里非常突兀。
    /// </summary>
    public static class SlimScroll
    {
        static W.Style _style;

        public static W.Style Style()
        {
            if (_style != null) return _style;
            string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'" +
                       " xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>" +
                  "<Setter Property='Width' Value='3'/>" +
                  "<Setter Property='MinWidth' Value='3'/>" +
                  "<Setter Property='Background' Value='Transparent'/>" +
                  "<Setter Property='Template'><Setter.Value>" +
                    "<ControlTemplate TargetType='ScrollBar'>" +
                      "<Grid Background='Transparent' Margin='0,2,0,2'>" +
                        "<Track x:Name='PART_Track' IsDirectionReversed='True' Focusable='False'>" +
                          "<Track.Thumb>" +
                            "<Thumb Focusable='False'>" +
                              "<Thumb.Template>" +
                                "<ControlTemplate TargetType='Thumb'>" +
                                  "<Border CornerRadius='2' Background='#A09ABEF5'/>" +
                                "</ControlTemplate>" +
                              "</Thumb.Template>" +
                            "</Thumb>" +
                          "</Track.Thumb>" +
                        "</Track>" +
                      "</Grid>" +
                    "</ControlTemplate>" +
                  "</Setter.Value></Setter>" +
                "</Style>";
            _style = (W.Style)System.Windows.Markup.XamlReader.Parse(xaml);
            return _style;
        }

        /// <summary>给滚动容器套上细滚动条</summary>
        public static WC.ScrollViewer Apply(WC.ScrollViewer sv)
        {
            sv.Resources.Add(typeof(WC.Primitives.ScrollBar), Style());
            return sv;
        }
    }

    /// <summary>
    /// 深色确认框：和主界面同一套配色（卡片色 + 圆角 + 主/次按钮），
    /// 替代系统 MessageBox —— 系统浅色弹窗放在深色界面里非常割裂。
    /// </summary>
    public static class DarkDialog
    {
        public static W.MessageBoxResult Ask(W.Window owner, string title, string message,
            string yesText, string noText, string cancelText)
        {
            var result = W.MessageBoxResult.Cancel;
            W.Window w = null;
            try
            {
                w = new W.Window();
                w.WindowStyle = W.WindowStyle.None;
                w.AllowsTransparency = true;
                w.Background = WM.Brushes.Transparent;
                w.ShowInTaskbar = false;
                w.ResizeMode = W.ResizeMode.NoResize;

                // 弹窗铺满主窗口，自带半透明遮罩：
                // 只给卡片加深阴影不够，主窗和卡片同色时还是分不清层次。
                bool overlay = owner != null && owner.ActualWidth > 200 && owner.ActualHeight > 150;
                if (overlay)
                {
                    w.WindowStartupLocation = W.WindowStartupLocation.Manual;
                    w.Left = owner.Left;
                    w.Top = owner.Top;
                    w.Width = owner.ActualWidth;
                    w.Height = owner.ActualHeight;
                    w.Owner = owner;
                }
                else
                {
                    w.Width = 430;
                    w.SizeToContent = W.SizeToContent.Height;
                    w.WindowStartupLocation = W.WindowStartupLocation.CenterScreen;
                }

                var card = new WC.Border();
                card.Background = new WM.SolidColorBrush(Theme.Card);
                card.BorderBrush = new WM.SolidColorBrush(Theme.Border);
                card.BorderThickness = new W.Thickness(1);
                card.CornerRadius = new W.CornerRadius(12);
                card.Padding = new W.Thickness(22, 20, 22, 18);
                card.MaxWidth = 430;
                card.HorizontalAlignment = W.HorizontalAlignment.Center;
                card.VerticalAlignment = W.VerticalAlignment.Center;
                card.Effect = new WE.DropShadowEffect
                {
                    BlurRadius = 38, ShadowDepth = 10, Opacity = 0.75, Color = WM.Colors.Black
                };
                // 只有点在卡片空白处才能拖动，避免吞掉按钮点击
                card.MouseLeftButtonDown += delegate(object s2, WI.MouseButtonEventArgs e2)
                {
                    if (e2.OriginalSource == card) { try { w.DragMove(); } catch { } }
                };

                var stack = new WC.StackPanel();
                stack.Children.Add(Theme.Text(title, 15, true));

                var msg = Theme.Text(message, 13, false, Theme.FgDim);
                msg.TextWrapping = W.TextWrapping.Wrap;
                msg.Margin = new W.Thickness(0, 10, 0, 0);
                stack.Children.Add(msg);

                var row = new WC.StackPanel();
                row.Orientation = WC.Orientation.Horizontal;
                row.HorizontalAlignment = W.HorizontalAlignment.Right;
                row.Margin = new W.Thickness(0, 20, 0, 0);

                var bCancel = Theme.GhostButton(cancelText, delegate { result = W.MessageBoxResult.Cancel; w.Close(); });
                var bNo = Theme.GhostButton(noText, delegate { result = W.MessageBoxResult.No; w.Close(); });
                var bYes = Theme.PrimaryButton(yesText, delegate { result = W.MessageBoxResult.Yes; w.Close(); });
                bCancel.Margin = new W.Thickness(0, 0, 8, 0);
                bNo.Margin = new W.Thickness(0, 0, 8, 0);
                row.Children.Add(bCancel);
                row.Children.Add(bNo);
                row.Children.Add(bYes);
                stack.Children.Add(row);

                card.Child = stack;

                if (overlay)
                {
                    // 遮罩用圆角，和主窗 DWM 圆角贴合，避免四角露出直角黑边
                    var mask = new WC.Border();
                    mask.Background = new WM.SolidColorBrush(WM.Color.FromArgb(0x80, 0, 0, 0));
                    mask.CornerRadius = new W.CornerRadius(12);
                    mask.Child = card;
                    w.Content = mask;
                }
                else
                {
                    w.Content = card;
                }
                w.ShowDialog();
                return result;
            }
            catch
            {
                // 自定义框出问题时退回系统弹窗，行为不能丢
                try { if (w != null) w.Close(); } catch { }
                return W.MessageBox.Show(message, title,
                    W.MessageBoxButton.YesNoCancel, W.MessageBoxImage.Question);
            }
        }
    }

    /// <summary>托盘左键弹出的小窗：420×566，布局与旧 MiniForm 一致</summary>


    public class WpfMini : WpfCompatWindow
    {
        public Action<bool> OnSwitchPlayback;
        public Action<bool> OnSwitchMic;
        public Action<bool> OnSwitchAll;
        public Action OnOpenSettings;
        public Action OnExitApp;
        public Action<int> OnModeChanged;

        WC.Border _dot;
        WC.TextBlock _status, _playVal, _micVal;
        WC.Border _segAuto, _segHead, _segSpk;
        WC.Border _btnPlayH, _btnPlayS, _btnMicH, _btnMicS, _btnAllH, _btnAllS;


        /// <summary>
        /// 小窗是否真的显示着。
        /// 不能用 Visibility 判断：WPF 窗口的 Visibility 默认就是 Visible，
        /// 即使从未 Show 过。那样第一次点击会误判成"已显示"而去执行隐藏，
        /// 表现为"点一下没反应，要再点一次才出来"。
        /// </summary>
        bool _shown;
        DateTime _lastDismissed = DateTime.MinValue;

        /// <summary>最近一次被关闭的时间（托盘 Toggle 用它去重，照 AirFlash 的 240ms 守卫）</summary>
        public DateTime LastDismissed { get { return _lastDismissed; } }
        public bool IsShown { get { return _shown; } }

        /// <summary>显示小窗</summary>
        public void ShowMini()
        {
            try
            {
                Show();
                _shown = true;
                Activate();   // 和 AirFlash 一致：必须激活，Deactivated 才会在点外部时触发
            }
            catch { }
        }

        /// <summary>隐藏小窗</summary>
        public void HideMini()
        {
            try
            {
                _shown = false;
                _lastDismissed = DateTime.UtcNow;
                Hide();
            }
            catch { }
        }

        public WpfMini()
        {
            Width = 420;
            Height = 566;
            WindowStyle = W.WindowStyle.None;
            // 不用 AllowsTransparency：会让 ClearType 失效，小窗文字量虽多却更需要清晰
            Background = Theme.Brush("#1A1D24");
            ShowInTaskbar = false;
            // 置顶：全屏游戏在前台时，不置顶的小窗会被游戏挡住看不见。
            // 旧 WinForms 版也是 TopMost=true，并没有影响游戏加加，
            // 差别在窗口扩展样式（见 ApplyToolWindow）——所以这里可以和旧版一致。
            Topmost = true;
            ResizeMode = W.ResizeMode.NoResize;
            W.Media.TextOptions.SetTextFormattingMode(this, W.Media.TextFormattingMode.Display);
            UseLayoutRounding = true;
            SourceInitialized += delegate
            {
                ApplyDwmRounding();
                ApplyToolWindow();
            };
            // 真窗口关闭只隐藏：WPF 窗口一旦 Close 就不能再 Show
            Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                e.Cancel = true;
                HideLater();
            };

            var root = new WC.StackPanel();
            root.Margin = new W.Thickness(20, 20, 20, 20);

            // ===== 顶部：标题 + 齿轮 / 退出 =====
            var head = new WC.Grid();
            var title = Theme.Text("耳机音频切换", 17, true);
            title.VerticalAlignment = W.VerticalAlignment.Center;
            title.Cursor = WI.Cursors.SizeAll;
            title.MouseLeftButtonDown += delegate { try { DragMove(); } catch { } };
            head.Children.Add(title);

            var icons = new WC.StackPanel();
            icons.Orientation = WC.Orientation.Horizontal;
            icons.HorizontalAlignment = W.HorizontalAlignment.Right;
            icons.VerticalAlignment = W.VerticalAlignment.Center;

            var gear = IconBtn(VectorIcon.Gear, Theme.Fg, delegate
            {
                // 必须先弹主窗、再收小窗：反过来的话，收小窗会把前台交还给游戏，
                // 之后主窗再 Activate 会被系统拒绝（只有前台进程才能抢前台），
                // 表现就是"按设置没反应"。
                if (OnOpenSettings != null) OnOpenSettings();
                HideMini();
            });
            var quit = IconBtn(VectorIcon.Exit, Theme.Red, delegate
            {
                HideMini();
                if (OnExitApp != null) OnExitApp();
            });
            icons.Children.Add(gear);
            icons.Children.Add(quit);
            head.Children.Add(icons);
            root.Children.Add(head);

            // ===== 状态卡片 =====
            var cardStatus = Card();
            cardStatus.Margin = new W.Thickness(0, 20, 0, 0);
            var stRow = new WC.StackPanel();
            stRow.Orientation = WC.Orientation.Horizontal;
            _dot = Theme.Dot(Theme.Gray, 11);
            _dot.Margin = new W.Thickness(0, 0, 10, 0);
            _dot.VerticalAlignment = W.VerticalAlignment.Center;
            stRow.Children.Add(_dot);
            _status = Theme.Text("未知", 16, true);
            _status.VerticalAlignment = W.VerticalAlignment.Center;
            stRow.Children.Add(_status);
            cardStatus.Child = stRow;
            root.Children.Add(cardStatus);

            // ===== 播放输出 =====
            root.Children.Add(ActionCard("播放输出", 0, out _playVal,
                "切到耳机", delegate { if (OnSwitchPlayback != null) OnSwitchPlayback(true); },
                "切到音响", delegate { if (OnSwitchPlayback != null) OnSwitchPlayback(false); }));

            // ===== 麦克风输入 =====
            root.Children.Add(ActionCard("麦克风输入", 1, out _micVal,
                "切到耳机麦", delegate { if (OnSwitchMic != null) OnSwitchMic(true); },
                "切到备用麦", delegate { if (OnSwitchMic != null) OnSwitchMic(false); }));

            // ===== 整体切换 =====
            WC.TextBlock dummy;
            root.Children.Add(ActionCard("整体切换（播放 + 麦克风）", 2, out dummy,
                "整体切耳机", delegate { if (OnSwitchAll != null) OnSwitchAll(true); },
                "整体切音响", delegate { if (OnSwitchAll != null) OnSwitchAll(false); }));

            // ===== 切换模式 =====
            var modeLbl = Theme.Text("切换模式", 12, false, Theme.FgDim);
            modeLbl.Margin = new W.Thickness(2, 18, 0, 8);
            root.Children.Add(modeLbl);

            var segRow = new WC.Grid();
            segRow.ColumnDefinitions.Add(new WC.ColumnDefinition());
            segRow.ColumnDefinitions.Add(new WC.ColumnDefinition());
            segRow.ColumnDefinitions.Add(new WC.ColumnDefinition());
            _segAuto = ModeSeg("自动跟随", 0);
            _segHead = ModeSeg("固定耳机", 1);
            _segSpk = ModeSeg("固定音响", 2);
            WC.Grid.SetColumn(_segAuto, 0);
            WC.Grid.SetColumn(_segHead, 1);
            WC.Grid.SetColumn(_segSpk, 2);
            _segAuto.Margin = new W.Thickness(0, 0, 4, 0);
            _segHead.Margin = new W.Thickness(4, 0, 4, 0);
            _segSpk.Margin = new W.Thickness(4, 0, 0, 0);
            segRow.Children.Add(_segAuto);
            segRow.Children.Add(_segHead);
            segRow.Children.Add(_segSpk);
            root.Children.Add(segRow);

            Content = root;

            // 只在背景层拖动，避免吞掉按钮的点击
            MouseLeftButtonDown += delegate(object sender, WI.MouseButtonEventArgs e)
            {
                try
                {
                    if (e.ChangedButton != WI.MouseButton.Left) return;
                    // 只有点在根面板/窗口本身时才拖动
                    if (e.OriginalSource == root || e.OriginalSource == this) DragMove();
                }
                catch { }
            };
            // 照 AirFlash 的做法：窗口可激活，失去焦点即关闭。
            // AirFlash 的 ControlPanel 就是 Topmost + Show/Activate + Deactivated 隐藏，
            // 逻辑最简单也最可靠（不用钩子、不用轮询、不受 UIPI 限制）。
            Deactivated += delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (!IsActive && _shown) HideMini();
                }), System.Windows.Threading.DispatcherPriority.Background);
            };
        }

        WC.Border Card()
        {
            var b = new WC.Border();
            b.CornerRadius = new W.CornerRadius(10);
            b.Background = Theme.Brush("#252933");
            b.Padding = new W.Thickness(18, 16, 18, 16);
            return b;
        }

        /// <summary>带标题、当前值、两个按钮的操作卡片</summary>
        W.FrameworkElement ActionCard(string title, out WC.TextBlock val,
            string btn1, Action a1, string btn2, Action a2)
        {
            return ActionCard(title, -1, out val, btn1, a1, btn2, a2);
        }

        /// <summary>kind: 0=播放 1=麦克风 2=整体切换（用显式编号，避免字符串比较出错）</summary>
        W.FrameworkElement ActionCard(string title, int kind, out WC.TextBlock val,
            string btn1, Action a1, string btn2, Action a2)
        {
            var card = Card();
            card.Margin = new W.Thickness(0, 14, 0, 0);

            var sp = new WC.StackPanel();

            var row = new WC.StackPanel();
            row.Orientation = WC.Orientation.Horizontal;
            var t = Theme.Text(title, 11, false, Theme.FgDim);
            t.VerticalAlignment = W.VerticalAlignment.Center;
            t.TextWrapping = W.TextWrapping.NoWrap;
            t.Margin = new W.Thickness(0, 0, 10, 0);
            row.Children.Add(t);
            val = Theme.Text("—", 13, true);
            val.TextTrimming = W.TextTrimming.CharacterEllipsis;
            val.VerticalAlignment = W.VerticalAlignment.Center;
            row.Children.Add(val);
            sp.Children.Add(row);

            var btns = new WC.Grid();
            btns.Margin = new W.Thickness(0, 10, 0, 0);
            btns.ColumnDefinitions.Add(new WC.ColumnDefinition());
            btns.ColumnDefinitions.Add(new WC.ColumnDefinition());

            var b1 = Theme.GhostButton(btn1, a1);
            b1.Margin = new W.Thickness(0, 0, 4, 0);
            WC.Grid.SetColumn(b1, 0);
            btns.Children.Add(b1);

            var b2 = Theme.GhostButton(btn2, a2);
            b2.Margin = new W.Thickness(4, 0, 0, 0);
            WC.Grid.SetColumn(b2, 1);
            btns.Children.Add(b2);

            // 记住按钮引用，用于高亮"当前正在用哪个"（按显式编号，不靠标题文字）
            if (kind == 0) { _btnPlayH = b1; _btnPlayS = b2; }
            else if (kind == 1) { _btnMicH = b1; _btnMicS = b2; }
            else if (kind == 2) { _btnAllH = b1; _btnAllS = b2; }

            sp.Children.Add(btns);
            card.Child = sp;
            return card;
        }

        WC.Border ModeSeg(string text, int mode)
        {
            var b = new WC.Border();
            b.CornerRadius = new W.CornerRadius(8);
            b.Padding = new W.Thickness(8, 9, 8, 9);
            b.Cursor = WI.Cursors.Hand;
            b.Background = Theme.Brush("#30353F");
            var t = Theme.Text(text, 11, false, Theme.FgDim);
            t.HorizontalAlignment = W.HorizontalAlignment.Center;
            b.Child = t;
            b.MouseLeftButtonUp += delegate
            {
                SetModeIndex(mode);   // 先更新高亮，不等回调
                if (OnModeChanged != null) OnModeChanged(mode);
            };
            return b;
        }

        public enum VectorIcon { Gear, Exit }

        /// <summary>退出图标（方框 + 向外箭头）</summary>
        static WC.Canvas DrawExit(double size, WM.Color color)
        {
            var c = new WC.Canvas();
            c.Width = size;
            c.Height = size;
            double cx = size / 2, cy = size / 2;
            var pen = new WM.SolidColorBrush(color);

            // 门框：右边开口的方框
            var door = new System.Windows.Shapes.Path();
            var g = new WM.PathGeometry();
            var fig = new WM.PathFigure();
            fig.StartPoint = new W.Point(size * 0.44, size * 0.14);
            fig.Segments.Add(new WM.LineSegment(new W.Point(size * 0.14, size * 0.14), true));
            fig.Segments.Add(new WM.LineSegment(new W.Point(size * 0.14, size * 0.86), true));
            fig.Segments.Add(new WM.LineSegment(new W.Point(size * 0.44, size * 0.86), true));
            g.Figures.Add(fig);
            door.Data = g;
            door.Stroke = pen;
            door.StrokeThickness = size * 0.085;
            door.StrokeLineJoin = WM.PenLineJoin.Round;
            c.Children.Add(door);

            // 箭头：横线 + 两撇
            var arrowLine = new System.Windows.Shapes.Line();
            arrowLine.X1 = size * 0.42; arrowLine.Y1 = cy;
            arrowLine.X2 = size * 0.88; arrowLine.Y2 = cy;
            arrowLine.Stroke = pen;
            arrowLine.StrokeThickness = size * 0.085;
            arrowLine.StrokeStartLineCap = WM.PenLineCap.Round;
            arrowLine.StrokeEndLineCap = WM.PenLineCap.Round;
            c.Children.Add(arrowLine);

            var head = new System.Windows.Shapes.Path();
            var hg = new WM.PathGeometry();
            var hf = new WM.PathFigure();
            hf.StartPoint = new W.Point(size * 0.66, size * 0.28);
            hf.Segments.Add(new WM.LineSegment(new W.Point(size * 0.88, cy), true));
            hf.Segments.Add(new WM.LineSegment(new W.Point(size * 0.66, size * 0.72), true));
            hg.Figures.Add(hf);
            head.Data = hg;
            head.Stroke = pen;
            head.StrokeThickness = size * 0.085;
            head.StrokeLineJoin = WM.PenLineJoin.Round;
            c.Children.Add(head);

            return c;
        }

        WC.Border IconBtn(VectorIcon kind, WM.Color color, Action onClick)
        {
            var b = new WC.Border();
            b.Width = 34;
            b.Height = 34;
            b.Tag = "icon";   // 标题栏拖动逻辑据此排除图标按钮，否则点击会被 DragMove 吞掉
            b.CornerRadius = new W.CornerRadius(8);
            b.Margin = new W.Thickness(6, 0, 0, 0);
            b.Background = WM.Brushes.Transparent;
            b.Cursor = WI.Cursors.Hand;
            if (kind == VectorIcon.Gear)
            {
                // 用系统图标字体里的齿轮，比手绘的更像正版设置图标
                var g = Theme.Text("\uE713", 13, false, color);
                g.FontFamily = new WM.FontFamily("Segoe MDL2 Assets");
                g.HorizontalAlignment = W.HorizontalAlignment.Center;
                g.VerticalAlignment = W.VerticalAlignment.Center;
                b.Child = g;
            }
            else b.Child = DrawExit(16, color);
            b.MouseEnter += delegate { b.Background = Theme.Brush("#2A2F3A"); };
            b.MouseLeave += delegate { b.Background = WM.Brushes.Transparent; };
            b.MouseLeftButtonUp += delegate { if (onClick != null) onClick(); };
            return b;
        }

        public void SetStatus(string text, WM.Color color)
        {
            _dot.Background = new WM.SolidColorBrush(color);
            _status.Text = text;
            _status.Foreground = new WM.SolidColorBrush(color);
        }

        public void SetStatus(string text, System.Drawing.Color color)
        {
            SetStatus(text, WM.Color.FromRgb(color.R, color.G, color.B));
        }

        public void SetLink(string text) { }
        public void SetPlaybackOutput(string name) { if (_playVal != null) _playVal.Text = name ?? "—"; }

        public void SetPlaybackOutput(string name, bool isHeadset)
        {
            SetPlaybackOutput(name);
            SetPlaybackActive(isHeadset ? 1 : 2);
        }

        /// <summary>播放高亮：0=都不亮 1=切到耳机 2=切到音响</summary>
        public void SetPlaybackActive(int which) { ApplyTriple(_btnPlayH, _btnPlayS, which); }

        /// <summary>诊断日志出口（由 App 注入）</summary>
        public static Action<string> Logger;

        public void SetMicOutput(string name) { if (_micVal != null) _micVal.Text = name ?? "—"; }

        public void SetMicOutput(string name, bool isHeadset)
        {
            SetMicOutput(name);
            SetMicActive(isHeadset ? 1 : 2);
        }

        /// <summary>麦克风高亮：0=都不亮（未启用麦克风跟随） 1=耳机麦 2=备用麦</summary>
        public void SetMicActive(int which) { ApplyTriple(_btnMicH, _btnMicS, which); }

        static void ApplyTriple(WC.Border left, WC.Border right, int which)
        {
            Apply(left, which == 1);
            Apply(right, which == 2);
        }

        static void Apply(WC.Border b, bool active)
        {
            if (b == null) return;
            b.Tag = active ? "active" : null;   // 告诉 GhostButton 别被悬停事件覆盖
            // 非选中态用比卡片略亮的底色，否则全透明看着像没画出来
            b.Background = active
                ? new WM.SolidColorBrush(Theme.Accent)
                : new WM.SolidColorBrush(WM.Color.FromRgb(0x30, 0x35, 0x3F));
            b.BorderBrush = new WM.SolidColorBrush(active ? Theme.Accent : WM.Color.FromRgb(0x3A, 0x40, 0x4D));
            b.BorderThickness = new W.Thickness(1);
            var t = b.Child as WC.TextBlock;
            if (t != null)
            {
                t.Foreground = new WM.SolidColorBrush(active ? WM.Colors.White : Theme.FgDim);
                t.FontWeight = active ? W.FontWeights.SemiBold : W.FontWeights.Normal;
            }
        }

        /// <summary>整体切换卡片：两个都高亮/都不高亮（它只是动作，不代表当前状态）</summary>
        public void SetAllButtonsNeutral()
        {
            Apply(_btnAllH, false);
            Apply(_btnAllS, false);
        }

        public void SetModeIndex(int idx)
        {
            SetSeg(_segAuto, idx == 0);
            SetSeg(_segHead, idx == 1);
            SetSeg(_segSpk, idx == 2);
        }

        static void SetSeg(WC.Border b, bool on)
        {
            if (b == null) return;
            b.Background = on ? Theme.Brush("#4A7BF7") : Theme.Brush("#30353F");
            var t = b.Child as WC.TextBlock;
            if (t != null) t.Foreground = new WM.SolidColorBrush(on ? WM.Colors.White : Theme.FgDim);
        }

        /// <summary>定位到托盘上方（屏幕右下角往上）</summary>
        public void PositionNearTray()
        {
            var wa = W.SystemParameters.WorkArea;
            Left = wa.Right - Width - 8;
            Top = wa.Bottom - Height - 8;
        }

        /// <summary>显示小窗（不抢焦点，焦点由调用方决定）</summary>
        public void ShowForeground()
        {
            try { Show(); }
            catch { }
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        const int GWL_EXSTYLE = -20;
        const int WS_EX_TOOLWINDOW = 0x00000080;    // 不当作普通应用窗口（不进 Alt+Tab）
        const int WS_EX_NOACTIVATE = 0x08000000;    // 显示但不夺取焦点

        /// <summary>
        /// 只给窗口加 WS_EX_TOOLWINDOW（不进 Alt+Tab）。
        /// 不加 WS_EX_NOACTIVATE：窗口必须能被激活，Deactivated 才会在点外部时触发
        /// ——AirFlash 的 ControlPanel 也是可激活的普通窗口。
        /// </summary>
        void ApplyToolWindow()
        {
            try
            {
                IntPtr h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                // 只加 TOOLWINDOW：不进 Alt+Tab。不加 NOACTIVATE——
                // 窗口必须能被激活，Deactivated 才能在点外部时触发。
                int ex = GetWindowLong(h, GWL_EXSTYLE);
                ex |= WS_EX_TOOLWINDOW;
                SetWindowLong(h, GWL_EXSTYLE, ex);
            }
            catch { }
        }

        void ApplyDwmRounding()
        {
            try
            {
                IntPtr h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                int pref = 2;
                DwmSetWindowAttribute(h, 33, ref pref, sizeof(int));
            }
            catch { }
        }
    }


    /// <summary>
    /// 自绘下拉框：Border 显示当前项 + Popup 弹出列表。
    /// 不用 WPF 的 ComboBox，是因为它的默认模板是系统白色样式，
    /// 自定义模板又对 ClickMode / PART_Popup 有隐式依赖，容易踩坑。
    /// </summary>
    public class DarkCombo : WC.Border
    {
        public event EventHandler SelectionChanged;

        readonly WC.TextBlock _label;
        readonly WCP.Popup _popup;
        readonly WC.StackPanel _listPanel;
        readonly List<string> _items = new List<string>();
        int _selectedIndex = -1;

        public DarkCombo()
        {
            CornerRadius = new W.CornerRadius(8);
            Background = new WM.SolidColorBrush(Theme.Bg);
            BorderBrush = new WM.SolidColorBrush(Theme.Border);
            // 高 DPI（125%/150%）下非整数边框四边舍入不一致，底部会显细，用整数 2px 保证四边一致
            BorderThickness = new W.Thickness(2);
            Cursor = WI.Cursors.Hand;
            // 不用固定 Height：Border 的边框+内边距会挤压内容区，
            // 固定高度时底部边框会被内容顶掉。改用 MinHeight，让边框算了宽度再定尺寸
            MinHeight = 34;
            Padding = new W.Thickness(11, 7, 11, 7);

            var grid = new WC.Grid();
            _label = Theme.Text("（未选择）", 13, false, Theme.FgDim);
            _label.VerticalAlignment = W.VerticalAlignment.Center;
            _label.TextTrimming = W.TextTrimming.CharacterEllipsis;
            grid.Children.Add(_label);

            var arrow = new System.Windows.Shapes.Path();
            arrow.Data = WM.Geometry.Parse("M 0 0 L 4 4 L 8 0");
            arrow.Stroke = new WM.SolidColorBrush(Theme.FgDim);
            arrow.StrokeThickness = 1.4;
            arrow.HorizontalAlignment = W.HorizontalAlignment.Right;
            arrow.VerticalAlignment = W.VerticalAlignment.Center;
            grid.Children.Add(arrow);

            Child = grid;

            _listPanel = new WC.StackPanel();
            _listPanel.Background = new WM.SolidColorBrush(Theme.Card);
            _listPanel.Margin = new W.Thickness(4);

            _popup = new WCP.Popup();
            _popup.Child = new WC.Border
            {
                CornerRadius = new W.CornerRadius(8),
                Background = new WM.SolidColorBrush(Theme.Card),
                BorderBrush = new WM.SolidColorBrush(Theme.Border),
                BorderThickness = new W.Thickness(1),
                Padding = new W.Thickness(2),
                Child = new WC.ScrollViewer { Content = _listPanel, VerticalScrollBarVisibility = WC.ScrollBarVisibility.Auto, MaxHeight = 240 }
            };
            _popup.PlacementTarget = this;
            _popup.Placement = WCP.PlacementMode.Bottom;
            _popup.VerticalOffset = 3;   // 留出间隙，否则弹层会盖住下拉框的底边框
            _popup.StaysOpen = false;
            _popup.AllowsTransparency = true;

            MouseLeftButtonUp += delegate { TogglePopup(); };
            MouseEnter += delegate { BorderBrush = new WM.SolidColorBrush(Theme.Accent); };
            MouseLeave += delegate { BorderBrush = new WM.SolidColorBrush(Theme.Border); };
        }

        public void SetItems(IEnumerable<string> items, int selected)
        {
            _items.Clear();
            _items.AddRange(items);
            RebuildItems();
            SelectedIndex = selected;
        }

        /// <summary>重建列表项（自绘 Border，不用 ListBoxItem，避免它的系统白色模板）</summary>
        void RebuildItems()
        {
            _listPanel.Children.Clear();
            if (_items.Count == 0)
            {
                _listPanel.Children.Add(ItemRow("（无可用设备）", -1, true));
                return;
            }
            for (int i = 0; i < _items.Count; i++) _listPanel.Children.Add(ItemRow(_items[i], i, false));
        }

        WC.Border ItemRow(string text, int index, bool disabled)
        {
            var b = new WC.Border();
            b.CornerRadius = new W.CornerRadius(6);
            b.Padding = new W.Thickness(9, 7, 9, 7);
            b.Margin = new W.Thickness(0, 1, 0, 1);
            b.Background = WM.Brushes.Transparent;
            b.Cursor = disabled ? WI.Cursors.Arrow : WI.Cursors.Hand;

            var t = Theme.Text(text, 13, false, disabled ? Theme.FgDim : Theme.Fg);
            t.TextTrimming = W.TextTrimming.CharacterEllipsis;
            b.Child = t;
            b.ToolTip = text;

            if (!disabled)
            {
                bool on = index == _selectedIndex;
                if (on) { b.Background = new WM.SolidColorBrush(Theme.Selected); t.FontWeight = W.FontWeights.SemiBold; }
                b.MouseEnter += delegate { b.Background = new WM.SolidColorBrush(Theme.Selected); };
                b.MouseLeave += delegate
                {
                    if (index != _selectedIndex) b.Background = WM.Brushes.Transparent;
                };
                b.MouseLeftButtonUp += delegate { SelectItem(index); };
            }
            return b;
        }

        void SelectItem(int index)
        {
            SelectedIndex = index;
            RebuildItems();
            ClosePopup();
            if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                if (value < -1 || value >= _items.Count) value = -1;
                _selectedIndex = value;
                if (value >= 0) { _label.Text = _items[value]; _label.Foreground = new WM.SolidColorBrush(Theme.Fg); }
                else { _label.Text = "（未选择）"; _label.Foreground = new WM.SolidColorBrush(Theme.FgDim); }
            }
        }

        public string SelectedText
        {
            get { return _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null; }
        }

        public void TogglePopup()
        {
            // 空列表也要能展开，明确告诉用户没有可用设备，
            // 否则点了没反应会以为控件坏了
            RebuildItems();
            _popup.IsOpen = !_popup.IsOpen;
        }

        void ClosePopup() { _popup.IsOpen = false; }
    }

    /// <summary>主窗口：左导航 + 右内容区 + 底部操作栏，无系统边框</summary>
    public class WpfMain : WpfCompatWindow
    {
        // —— 对外回调（由 App 注入，和旧 MainForm 的 OnSave/OnRefresh/OnCheckUpdate 对应）——
        public Action OnSave;
        public Action OnRefresh;
        public Action OnCheckUpdate;
        public Action<int> OnModeChanged;            // 0 自动 / 1 固定耳机 / 2 固定音响
        public Func<bool> SaveNow;                   // 关闭窗口时调用，返回 false 则不关
        public Func<bool> ReloadConfig;              // 丢弃改动时重新从配置回灌控件

        // —— 页面容器 ——
        WC.Grid _host;                 // 内容区宿主
        readonly Dictionary<string, W.FrameworkElement> _pages = new Dictionary<string, W.FrameworkElement>();
        readonly Dictionary<string, WC.Border> _navItems = new Dictionary<string, WC.Border>();
        string _current = "设备";

        // —— 日志搜索/过滤 ——
        WC.TextBox _logSearch;
        readonly System.Collections.Generic.List<string> _logLines =
            new System.Collections.Generic.List<string>();
        string _logFilter = "";

        // —— 标题栏状态 ——
        WC.Border _dot;
        WC.TextBlock _stateText;
        WC.TextBlock _detailText;

        public WpfMain()
        {
            Title = "耳机音频自动切换";
            Width = 860;
            Height = 620;
            MinWidth = 760;
            MinHeight = 560;
            // 不用 AllowsTransparency：它会让 ClearType 失效，文字必然发虚。
            // 圆角交给系统 DWM（Win11）处理，Win10 上退化为直角，视觉仍可接受
            WindowStyle = W.WindowStyle.None;
            Background = new WM.SolidColorBrush(Theme.Bg);
            WindowStartupLocation = W.WindowStartupLocation.CenterScreen;

            // WindowChrome：官方推荐的无边框方案。
            // GlassFrameThickness=0 把系统保留的那圈边框彻底去掉（白边的来源），
            // CaptionHeight=48 让顶部 48px 仍可拖动
            var chrome = new System.Windows.Shell.WindowChrome();
            chrome.GlassFrameThickness = new W.Thickness(0);
            chrome.CaptionHeight = 0;   // 拖动由标题栏的 DragMove 处理，设 48 会拦掉按钮点击
            chrome.ResizeBorderThickness = new W.Thickness(6);
            chrome.CornerRadius = new W.CornerRadius(0);
            chrome.UseAeroCaptionButtons = false;
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, chrome);

            // 文字清晰度：Display 模式按整数像素排版，小字号不会发虚
            W.Media.TextOptions.SetTextFormattingMode(this, W.Media.TextFormattingMode.Display);
            W.Media.TextOptions.SetTextRenderingMode(this, W.Media.TextRenderingMode.ClearType);
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            // 主窗口只做 DWM 圆角；不要 ApplyToolWindow（那会变成工具窗口，不在任务栏显示）
            SourceInitialized += delegate { ApplyDwmRounding(); };
            // 真窗口关闭只隐藏：WPF 窗口一旦 Close 就不能再 Show
            Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                // 由「确认 / 取消」按钮发起的关闭：已处理过保存或丢弃，不再追问
                if (e_AllowClose) { e.Cancel = true; HideLater(); return; }

                // 有未保存改动时先问，和旧 MainForm 的行为保持一致。
                // （之前这里直接 Hide，改了下拉框关窗就静默丢失）
                if (_dirty)
                {
                    var r = DarkDialog.Ask(this, "有未保存的修改",
                        "是否保存这次修改？\n选「不保存」将丢弃，恢复为当前生效的配置。",
                        "保存", "不保存", "取消");
                    if (r == W.MessageBoxResult.Cancel) { e.Cancel = true; return; }
                    if (r == W.MessageBoxResult.Yes)
                    {
                        bool ok = false;
                        try { if (SaveNow != null) ok = SaveNow(); } catch { ok = false; }
                        if (!ok) { e.Cancel = true; return; }   // 保存失败就留在窗口里
                        _dirty = false;
                    }
                    else
                    {
                        // 「否」：把控件恢复成当前生效的配置，避免下次打开误以为已保存
                        try { if (ReloadConfig != null) ReloadConfig(); } catch { }
                        _dirty = false;
                    }
                }
                e.Cancel = true;
                HideLater();
            };

            var shell = new WC.Border();
            // 圆角由 DWM 负责（ApplyDwmRounding），这里用 0：
            // 否则 Border 圆角外的四条角会露出窗口底色，看起来像白边
            shell.CornerRadius = new W.CornerRadius(0);
            shell.Background = new WM.SolidColorBrush(Theme.Bg);
            // 不做 Effect 阴影：窗口不透明时圆角外的阴影会被裁剪，
            // 阴影交给系统（Win11 DWM 自带窗口阴影）

            var root = new WC.Grid();
            root.RowDefinitions.Add(new WC.RowDefinition { Height = new W.GridLength(48) });   // 标题栏
            root.RowDefinitions.Add(new WC.RowDefinition());                                    // 主体
            root.RowDefinitions.Add(new WC.RowDefinition { Height = new W.GridLength(56) });   // 底部栏

            root.Children.Add(BuildTitleBar());

            // 主体：左导航 + 右内容
            var body = new WC.Grid();
            body.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = new W.GridLength(180) });
            body.ColumnDefinitions.Add(new WC.ColumnDefinition());
            WC.Grid.SetRow(body, 1);

            body.Children.Add(BuildSidebar());

            _host = new WC.Grid();
            _host.Margin = new W.Thickness(24);
            WC.Grid.SetColumn(_host, 1);
            body.Children.Add(_host);

            root.Children.Add(body);
            root.Children.Add(BuildFooter());

            // 更新提示条：叠加在内容区顶部（可关闭；主窗口的任意页面都能看到）
            _updateBanner = new WC.Border();
            _updateBanner.Background = new WM.SolidColorBrush(Theme.Card);
            _updateBanner.BorderBrush = new WM.SolidColorBrush(Theme.Accent);
            _updateBanner.BorderThickness = new W.Thickness(1);
            _updateBanner.CornerRadius = new W.CornerRadius(10);
            _updateBanner.Padding = new W.Thickness(16, 12, 12, 12);
            _updateBanner.Margin = new W.Thickness(180 + 24, 10, 24, 0);
            _updateBanner.VerticalAlignment = W.VerticalAlignment.Top;
            _updateBanner.Visibility = W.Visibility.Collapsed;
            _updateBanner.SetValue(WC.Panel.ZIndexProperty, 100);
            WC.Grid.SetRow(_updateBanner, 1);

            var bGrid = new WC.Grid();
            bGrid.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = new W.GridLength(1, W.GridUnitType.Star) });
            bGrid.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = W.GridLength.Auto });

            var bStack = new WC.StackPanel();
            _bannerTitle = Theme.Text("发现新版本", 13, true, Theme.Accent);
            bStack.Children.Add(_bannerTitle);
            _bannerNotes = Theme.Text("", 12, false, Theme.FgDim);
            _bannerNotes.TextWrapping = W.TextWrapping.Wrap;
            _bannerNotes.MaxHeight = 76;
            _bannerNotes.Margin = new W.Thickness(0, 4, 0, 0);
            bStack.Children.Add(_bannerNotes);
            bGrid.Children.Add(bStack);

            var bBtns = new WC.StackPanel();
            bBtns.Orientation = WC.Orientation.Horizontal;
            bBtns.VerticalAlignment = W.VerticalAlignment.Center;
            bBtns.Margin = new W.Thickness(12, 0, 0, 0);
            var btnGo = Theme.PrimaryButton("立即更新", delegate
            {
                if (_bannerUpdateAction != null) _bannerUpdateAction();
            });
            btnGo.Margin = new W.Thickness(0, 0, 8, 0);
            bBtns.Children.Add(btnGo);
            bBtns.Children.Add(Theme.GhostButton("关闭", delegate
            {
                HideUpdateBanner();
                if (_bannerClosedAction != null) _bannerClosedAction();
            }));
            WC.Grid.SetColumn(bBtns, 1);
            bGrid.Children.Add(bBtns);

            _updateBanner.Child = bGrid;
            root.Children.Add(_updateBanner);

            shell.Child = root;
            Content = shell;

            BuildPages();
            Select("扬声器");
            _suppressDirty = false;   // 构造期间的所有赋值不算用户改动
            UpdateActionButtons();    // 初始没有改动，「应用」应为灰
        }

        // ===== 标题栏 =====
        /// <summary>从事件源往上找，是否落在带 Tag="icon" 的图标按钮里</summary>
        static bool InIconButton(object src)
        {
            var d = src as W.DependencyObject;
            while (d != null)
            {
                var b = d as WC.Border;
                if (b != null && (b.Tag as string) == "icon") return true;
                d = WM.VisualTreeHelper.GetParent(d);
            }
            return false;
        }

        W.FrameworkElement BuildTitleBar()
        {
            var bar = new WC.Grid();
            bar.Background = new WM.SolidColorBrush(Theme.Sidebar);
            bar.MouseLeftButtonDown += delegate(object sender, WI.MouseButtonEventArgs e)
            {
                // 只在左键按下且点处不在图标按钮上时拖动。
                // 原来判断 e.OriginalSource is Border —— 但最小化/关闭按钮本身就是 Border，
                // 于是点按钮也会 DragMove，表现就是"按钮很难按、经常没反应"。
                try
                {
                    if (e.ChangedButton != WI.MouseButton.Left) return;
                    if (InIconButton(e.OriginalSource)) return;
                    DragMove();
                }
                catch { }
            };

            var left = new WC.StackPanel();
            left.Orientation = WC.Orientation.Horizontal;
            left.VerticalAlignment = W.VerticalAlignment.Center;
            left.Margin = new W.Thickness(16, 0, 0, 0);

            // 耳机形状的小图标（矢量）
            left.Children.Add(HeadphoneIcon(16, Theme.Accent));
            var t = Theme.Text("耳机音频自动切换", 14, true);
            t.Margin = new W.Thickness(9, 0, 0, 0);
            t.VerticalAlignment = W.VerticalAlignment.Center;
            left.Children.Add(t);
            bar.Children.Add(left);

            // 右侧：状态 + 最小化 + 关闭
            var right = new WC.StackPanel();
            right.Orientation = WC.Orientation.Horizontal;
            right.HorizontalAlignment = W.HorizontalAlignment.Right;
            right.VerticalAlignment = W.VerticalAlignment.Center;
            right.Margin = new W.Thickness(0, 0, 10, 0);

            _dot = Theme.Dot(Theme.Gray);
            _dot.Margin = new W.Thickness(0, 0, 6, 0);
            right.Children.Add(_dot);

            _stateText = Theme.Text("正在初始化", 12, false, Theme.FgDim);
            _stateText.VerticalAlignment = W.VerticalAlignment.Center;
            _stateText.Margin = new W.Thickness(0, 0, 18, 0);
            right.Children.Add(_stateText);

            right.Children.Add(WindowButton("—", delegate { WindowState = W.WindowState.Minimized; }));
            // 必须走 Close() 而不是 Hide()：Closing 事件只在 Close() 时触发，
            // 直接 Hide 会绕过"未保存修改"的确认，改动就静默丢了。
            right.Children.Add(WindowButton("✕", delegate { Close(); }));

            bar.Children.Add(right);
            return bar;
        }

        static WC.Border WindowButton(string glyph, Action onClick)
        {
            var b = new WC.Border();
            b.Width = 34;
            b.Height = 34;
            b.Tag = "icon";   // 标题栏拖动逻辑据此排除，否则点击会被 DragMove 吞掉
            b.CornerRadius = new W.CornerRadius(6);
            b.Background = WM.Brushes.Transparent;
            b.Cursor = WI.Cursors.Hand;
            var t = Theme.Text(glyph, 13, false, Theme.FgDim);
            t.HorizontalAlignment = W.HorizontalAlignment.Center;
            t.VerticalAlignment = W.VerticalAlignment.Center;
            b.Child = t;
            b.MouseEnter += delegate
            {
                b.Background = new WM.SolidColorBrush(Theme.CardHover);
                t.Foreground = new WM.SolidColorBrush(Theme.Fg);
            };
            b.MouseLeave += delegate
            {
                b.Background = WM.Brushes.Transparent;
                t.Foreground = new WM.SolidColorBrush(Theme.FgDim);
            };
            b.MouseLeftButtonUp += delegate { if (onClick != null) onClick(); };
            return b;
        }

        // ===== 左侧导航 =====
        W.FrameworkElement BuildSidebar()
        {
            var panel = new WC.StackPanel();
            panel.Background = new WM.SolidColorBrush(Theme.Sidebar);
            panel.Margin = new W.Thickness(0);
            panel.VerticalAlignment = W.VerticalAlignment.Stretch;

            var head = Theme.Text("设置", 11, true, Theme.FgDim);
            head.Margin = new W.Thickness(20, 18, 0, 10);
            panel.Children.Add(head);

            foreach (string name in new string[] { "常规", "扬声器", "麦克风", "日志", "关于" })
            {
                var item = NavItem(name);
                _navItems[name] = item;
                panel.Children.Add(item);
            }
            return panel;
        }

        WC.Border NavItem(string name)
        {
            var b = new WC.Border();
            b.CornerRadius = new W.CornerRadius(8);
            b.Margin = new W.Thickness(12, 2, 12, 2);
            b.Padding = new W.Thickness(12, 9, 12, 9);
            b.Background = WM.Brushes.Transparent;
            b.Cursor = WI.Cursors.Hand;

            var t = Theme.Text(name, 13, false, Theme.FgDim);
            b.Child = t;

            b.MouseEnter += delegate
            {
                if ((string)t.Text != _current) b.Background = new WM.SolidColorBrush(Theme.CardHover);
            };
            b.MouseLeave += delegate
            {
                if ((string)t.Text != _current) b.Background = WM.Brushes.Transparent;
            };
            b.MouseLeftButtonUp += delegate { Select(name); };
            return b;
        }

        /// <summary>切换页面（同时更新导航高亮）</summary>
        public void Select(string name)
        {
            if (!_pages.ContainsKey(name)) return;
            _current = name;

            foreach (var kv in _pages) kv.Value.Visibility = (kv.Key == name) ? W.Visibility.Visible : W.Visibility.Collapsed;
            // 切到日志页：滚到最新一行。
            // 注意要排到 Background 优先级，此时布局已完成，ScrollToEnd 才真的生效；
            // 直接调用会落在 Text 刚设置、还没测量的时刻，滚不动（就是"永远停在最上面"的原因）。
            if (name == "日志" && _txtLog != null)
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        try { _txtLog.ScrollToEnd(); } catch { }
                    }), System.Windows.Threading.DispatcherPriority.Background);
                }
                catch { }
            }

            foreach (var kv in _navItems)
            {
                bool on = kv.Key == name;
                kv.Value.Background = on ? new WM.SolidColorBrush(Theme.Selected) : WM.Brushes.Transparent;
                var tb = kv.Value.Child as WC.TextBlock;
                if (tb != null)
                {
                    tb.Foreground = new WM.SolidColorBrush(on ? Theme.Fg : Theme.FgDim);
                    tb.FontWeight = on ? W.FontWeights.SemiBold : W.FontWeights.Normal;
                }
            }
        }

        // ===== 底部操作栏 =====
        W.FrameworkElement BuildFooter()
        {
            var bar = new WC.Grid();
            bar.Background = new WM.SolidColorBrush(Theme.Sidebar);
            WC.Grid.SetRow(bar, 2);

            // 左侧：模式 + 提示信息
            var leftBar = new WC.StackPanel();
            leftBar.Orientation = WC.Orientation.Horizontal;
            leftBar.HorizontalAlignment = W.HorizontalAlignment.Left;
            leftBar.VerticalAlignment = W.VerticalAlignment.Center;
            leftBar.Margin = new W.Thickness(18, 0, 0, 0);

            _modeText = Theme.Text("自动跟随", 12, true, Theme.Green);
            _modeText.Margin = new W.Thickness(0, 0, 12, 0);
            _modeText.VerticalAlignment = W.VerticalAlignment.Center;
            leftBar.Children.Add(_modeText);

            _statusBar = Theme.Text("", 12, false, Theme.FgDim);
            _statusBar.VerticalAlignment = W.VerticalAlignment.Center;
            leftBar.Children.Add(_statusBar);
            bar.Children.Add(leftBar);

            var right = new WC.StackPanel();
            right.Orientation = WC.Orientation.Horizontal;
            right.HorizontalAlignment = W.HorizontalAlignment.Right;
            right.VerticalAlignment = W.VerticalAlignment.Center;
            right.Margin = new W.Thickness(0, 0, 18, 0);

            // 「检查更新」入口只保留在「关于」页，这里不再重复。
            // 三个动作：确认=保存并关窗；取消=丢弃改动并关窗；应用=保存但不关窗。
            // 没有未保存的改动时「应用」不可点。
            // 顺序按需求：确认、取消、应用；高亮放在「应用」上（它是主要动作）
            var okBtn = Theme.GhostButton("确认", delegate { DoConfirm(); });
            okBtn.Margin = new W.Thickness(0, 0, 8, 0);
            right.Children.Add(okBtn);

            var cancel = Theme.GhostButton("取消", delegate { DoCancel(); });
            cancel.Margin = new W.Thickness(0, 0, 8, 0);
            right.Children.Add(cancel);

            _btnApply = Theme.PrimaryButton("应用", delegate { DoApply(); });
            right.Children.Add(_btnApply);

            bar.Children.Add(right);
            return bar;
        }

        // ===== Win11 DWM 圆角（不用 AllowsTransparency，保住 ClearType）=====
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        void ApplyDwmRounding()
        {
            try
            {
                IntPtr h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                int pref = 2;   // DWMWCP_ROUND
                DwmSetWindowAttribute(h, 33, ref pref, sizeof(int));
            }
            catch { }
        }

        // ===== 页面 =====
        void BuildPages()
        {
            _pages["扬声器"] = BuildSpeakerPage();
            _pages["麦克风"] = BuildMicPage();
            _pages["常规"] = BuildGeneralPage();
            _pages["日志"] = BuildLogPage();
            _pages["关于"] = BuildAboutPage();

            // 常规页选项变多会超出窗口高度，内容页统一套一层纵向滚动。
            // 日志页自己就是可滚动的文本框，再包一层会出现双滚动条，跳过。
            var keys = new List<string>(_pages.Keys);
            foreach (string k in keys)
            {
                W.FrameworkElement page = _pages[k];
                W.FrameworkElement host;
                if (k == "日志")
                {
                    host = page;
                }
                else
                {
                    var sv = new WC.ScrollViewer();
                    sv.VerticalScrollBarVisibility = WC.ScrollBarVisibility.Auto;
                    sv.HorizontalScrollBarVisibility = WC.ScrollBarVisibility.Disabled;
                    SlimScroll.Apply(sv);   // 细竖线滚动条
                    sv.Content = page;
                    host = sv;
                }
                host.Visibility = W.Visibility.Collapsed;
                _pages[k] = host;
                _host.Children.Add(host);
            }
        }

        W.FrameworkElement BuildPageHeader(string title, string sub)
        {
            var sp = new WC.StackPanel();
            var t = Theme.Text(title, 20, true);
            sp.Children.Add(t);
            var s = Theme.Text(sub, 12, false, Theme.FgDim);
            s.Margin = new W.Thickness(0, 4, 0, 18);
            sp.Children.Add(s);
            return sp;
        }

        /// <summary>设备页：两个下拉 + 接收器状态卡片</summary>
        W.FrameworkElement BuildSpeakerPage()
        {
            var root = new WC.StackPanel();
            root.Children.Add(BuildPageHeader("扬声器", "选择要跟随的播放设备"));

            var card = Theme.CardBox();
            var inner = new WC.StackPanel();

            inner.Children.Add(FieldLabel("耳机输出（开机时切到这里）"));
            _cbPlayHead = Theme.Combo();
            _cbPlayHead.Margin = new W.Thickness(0, 6, 0, 14);
            _cbPlayHead.SelectionChanged += delegate { SyncPlay(); MarkDirty(); };
            inner.Children.Add(_cbPlayHead);

            inner.Children.Add(FieldLabel("音响输出（耳机关机时切回这里）"));
            _cbPlaySpk = Theme.Combo();
            _cbPlaySpk.Margin = new W.Thickness(0, 6, 0, 14);
            _cbPlaySpk.SelectionChanged += delegate { SyncPlay(); MarkDirty(); };
            inner.Children.Add(_cbPlaySpk);

            var row = new WC.StackPanel();
            row.Orientation = WC.Orientation.Horizontal;
            var refresh = Theme.GhostButton("重新扫描设备", delegate { if (OnRefresh != null) OnRefresh(); });
            row.Children.Add(refresh);
            inner.Children.Add(row);

            card.Child = inner;
            root.Children.Add(card);

            // 接收器状态卡片
            var stCard = Theme.CardBox();
            stCard.Margin = new W.Thickness(0, 16, 0, 0);
            var stInner = new WC.StackPanel();
            stInner.Children.Add(Theme.Text("接收器状态", 13, true));

            var line = new WC.StackPanel();
            line.Orientation = WC.Orientation.Horizontal;
            line.Margin = new W.Thickness(0, 8, 0, 0);
            _dotBig = Theme.Dot(Theme.Gray, 9);
            _dotBig.Margin = new W.Thickness(0, 0, 8, 0);
            line.Children.Add(_dotBig);
            _detailText = Theme.Text("正在读取…", 13, false, Theme.FgDim);
            _detailText.VerticalAlignment = W.VerticalAlignment.Center;
            line.Children.Add(_detailText);
            stInner.Children.Add(line);

            _linkDetail = Theme.Text("", 11, false, Theme.FgDim);
            _linkDetail.Margin = new W.Thickness(17, 6, 0, 0);
            stInner.Children.Add(_linkDetail);

            stCard.Child = stInner;
            root.Children.Add(stCard);
            return root;
        }

        WC.TextBlock FieldLabel(string s)
        {
            return Theme.Text(s, 12, true, Theme.FgDim);
        }

        /// <summary>麦克风页</summary>
        W.FrameworkElement BuildMicPage()
        {
            var root = new WC.StackPanel();
            root.Children.Add(BuildPageHeader("麦克风", "跟随切换与通话保护"));

            var card = Theme.CardBox();
            var inner = new WC.StackPanel();

            _chkMic = new ToggleSwitch("跟随切换麦克风", "开关耳机时一并切换默认录音设备");
            _chkMic.Changed += delegate { MarkDirty(); };
            inner.Children.Add(_chkMic);
            _chkGuard = new ToggleSwitch("通话时保护", "检测到有人用麦克风时跳过切换，避免打断通话");
            _chkGuard.Changed += delegate { MarkDirty(); };
            _chkGuard.Margin = new W.Thickness(0, 4, 0, 16);
            inner.Children.Add(_chkGuard);

            inner.Children.Add(FieldLabel("耳机麦克风"));
            _cbHeadMic = Theme.Combo();
            _cbHeadMic.Margin = new W.Thickness(0, 6, 0, 14);
            _cbHeadMic.SelectionChanged += delegate { SyncMic(); MarkDirty(); };
            inner.Children.Add(_cbHeadMic);

            inner.Children.Add(FieldLabel("备用麦克风（耳机关机时用）"));
            _cbSpkMic = Theme.Combo();
            _cbSpkMic.Margin = new W.Thickness(0, 6, 0, 0);
            _cbSpkMic.SelectionChanged += delegate { SyncMic(); MarkDirty(); };
            inner.Children.Add(_cbSpkMic);

            card.Child = inner;
            root.Children.Add(card);
            return root;
        }

        /// <summary>高级页</summary>
        W.FrameworkElement BuildGeneralPage()
        {
            var root = new WC.StackPanel();
            root.Children.Add(BuildPageHeader("常规", "轮询、启动行为与手动切换"));

            // 「轮询间隔」不再暴露给用户：响应速度由 3 秒防抖 + 600ms 超时主导，
            // 把毫秒数交给用户只会造成"调了没感觉"的困惑。配置项仍保留在 config.ini。

            // 启动行为
            var c2 = Theme.CardBox();
            c2.Margin = new W.Thickness(0, 16, 0, 0);
            var i2 = new WC.StackPanel();
            _chkSync = new ToggleSwitch("启动时对齐设备", "开启后，程序启动时会立即按耳机当前状态切换一次");
            _chkSync.Changed += delegate { MarkDirty(); };
            i2.Children.Add(_chkSync);
            c2.Child = i2;
            root.Children.Add(c2);

            // 开机自启：和所有设置一样，点「应用/确认」才真正写入启动文件夹
            var cStart = Theme.CardBox();
            cStart.Margin = new W.Thickness(0, 16, 0, 0);
            var iStart = new WC.StackPanel();
            _chkStartup = new ToggleSwitch("开机自启", "登录 Windows 时自动启动，不用手动打开");
            _chkStartup.Changed += delegate { MarkDirty(); };
            iStart.Children.Add(_chkStartup);
            cStart.Child = iStart;
            root.Children.Add(cStart);

            // 后台自动更新：开关由用户决定
            var cAuto = Theme.CardBox();
            cAuto.Margin = new W.Thickness(0, 16, 0, 0);
            var iAuto = new WC.StackPanel();
            _chkAutoUpdate = new ToggleSwitch("后台自动更新",
                "开启：后台静默下载新版本，下次启动自动生效；关闭：启动时只检查一次，在主窗口顶部显示提示条，由你决定是否更新");
            _chkAutoUpdate.Changed += delegate { MarkDirty(); };
            iAuto.Children.Add(_chkAutoUpdate);
            cAuto.Child = iAuto;
            root.Children.Add(cAuto);

            // 切换模式
            var c3 = Theme.CardBox();
            c3.Margin = new W.Thickness(0, 16, 0, 0);
            var i3 = new WC.StackPanel();
            i3.Children.Add(Theme.Text("切换模式", 13, true));
            var segRow = new WC.StackPanel();
            segRow.Orientation = WC.Orientation.Horizontal;
            segRow.Margin = new W.Thickness(0, 10, 0, 0);
            _segAuto = Theme.Segment("自动跟随", true, delegate { if (OnModeChanged != null) OnModeChanged(0); });
            _segHead = Theme.Segment("固定耳机", false, delegate { if (OnModeChanged != null) OnModeChanged(1); });
            _segSpk = Theme.Segment("固定音响", false, delegate { if (OnModeChanged != null) OnModeChanged(2); });
            segRow.Children.Add(_segAuto);
            segRow.Children.Add(_segHead);
            segRow.Children.Add(_segSpk);
            i3.Children.Add(segRow);
            // 全局快捷键功能已移除（用户确认不需要），这里不再显示键位提示
            c3.Child = i3;
            root.Children.Add(c3);
            return root;
        }

        /// <summary>日志页</summary>
        W.FrameworkElement BuildLogPage()
        {
            var root = new WC.Grid();
            root.RowDefinitions.Add(new WC.RowDefinition { Height = W.GridLength.Auto });
            root.RowDefinitions.Add(new WC.RowDefinition());

            var head = BuildPageHeader("日志", "实时记录切换与接收器状态");
            WC.Grid.SetRow(head, 0);
            root.Children.Add(head);

            var card = Theme.CardBox(12, 8);
            var grid = new WC.Grid();
            grid.RowDefinitions.Add(new WC.RowDefinition { Height = W.GridLength.Auto });   // 搜索框
            grid.RowDefinitions.Add(new WC.RowDefinition());                                 // 日志正文
            grid.RowDefinitions.Add(new WC.RowDefinition { Height = W.GridLength.Auto });  // 按钮

            // 过滤框：空格分隔多个关键字（AND 匹配，忽略大小写）；输入即重建，留空显示全部
            _logSearch = Theme.Input("");
            _logSearch.Margin = new W.Thickness(0, 0, 8, 0);
            _logSearch.ToolTip = "过滤日志：空格分隔多个关键字（同时满足），如：ERR 启动";
            _logSearch.TextChanged += delegate
            {
                _logFilter = (_logSearch.Text ?? "").Trim();
                RebuildLogView();
            };
            var searchRow = new WC.Grid();
            searchRow.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = W.GridLength.Auto });
            searchRow.ColumnDefinitions.Add(new WC.ColumnDefinition());
            searchRow.ColumnDefinitions.Add(new WC.ColumnDefinition { Width = W.GridLength.Auto });
            var lblFilter = Theme.Text("过滤", 12, false, Theme.FgDim);
            lblFilter.VerticalAlignment = W.VerticalAlignment.Center;
            lblFilter.Margin = new W.Thickness(0, 0, 10, 0);
            searchRow.Children.Add(lblFilter);
            WC.Grid.SetColumn(_logSearch, 1);
            searchRow.Children.Add(_logSearch);
            var btnClear = Theme.GhostButton("清空", delegate
            {
                try { if (_logSearch != null) _logSearch.Text = ""; } catch { }
            });
            WC.Grid.SetColumn(btnClear, 2);
            searchRow.Children.Add(btnClear);
            WC.Grid.SetRow(searchRow, 0);
            grid.Children.Add(searchRow);

            _txtLog = new WC.TextBox();
            _txtLog.IsReadOnly = true;
            _txtLog.AcceptsReturn = true;
            _txtLog.FontFamily = new WM.FontFamily("Consolas");
            _txtLog.FontSize = 12;
            _txtLog.Foreground = new WM.SolidColorBrush(Theme.FgDim);
            _txtLog.Background = new WM.SolidColorBrush(Theme.Bg);
            _txtLog.BorderThickness = new W.Thickness(0);
            _txtLog.VerticalScrollBarVisibility = WC.ScrollBarVisibility.Auto;
            // TextBox 内部的 ScrollViewer 会继承这里的资源，滚动条同样用细蓝样式
            _txtLog.Resources.Add(typeof(WC.Primitives.ScrollBar), SlimScroll.Style());
            _txtLog.TextWrapping = W.TextWrapping.NoWrap;
            _txtLog.Padding = new W.Thickness(10);
            WC.Grid.SetRow(_txtLog, 1);
            grid.Children.Add(_txtLog);

            var btns = new WC.StackPanel();
            btns.Orientation = WC.Orientation.Horizontal;
            btns.Margin = new W.Thickness(0, 8, 0, 0);
            // 「清空显示」已移除：它只清界面不清文件，用户清掉后反而看不到
            // 之前发生过的记录，排查时少一段依据；日志页本来就该是只读视图。
            btns.Children.Add(Theme.GhostButton("打开日志文件", delegate
            {
                try
                {
                    // 必须用绝对路径：原来传的是相对 "switch.log"，
                    // 会相对进程当前工作目录去找，开机自启或快捷方式工作目录不同时
                    // 就会打开别处的文件、甚至新建一个空文件。
                    string dir = Has.AppInfo.Root;
                    if (string.IsNullOrEmpty(dir)) dir = AppDomain.CurrentDomain.BaseDirectory;
                    string full = System.IO.Path.Combine(dir, "switch.log");
                    System.Diagnostics.Process.Start("notepad.exe", full);
                }
                catch { }
            }));
            WC.Grid.SetRow(btns, 2);
            grid.Children.Add(btns);

            card.Child = grid;
            WC.Grid.SetRow(card, 1);
            root.Children.Add(card);
            return root;
        }

        /// <summary>关于页</summary>
        W.FrameworkElement BuildAboutPage()
        {
            var root = new WC.StackPanel();
            root.Children.Add(BuildPageHeader("关于", "版本信息与项目地址"));

            var c1 = Theme.CardBox();
            var i1 = new WC.StackPanel();
            var nameRow = new WC.StackPanel();
            nameRow.Orientation = WC.Orientation.Horizontal;
            nameRow.Children.Add(HeadphoneIcon(22, Theme.Accent));
            var ver = Theme.Text("耳机音频自动切换", 15, true);
            ver.Margin = new W.Thickness(10, 0, 0, 0);
            ver.VerticalAlignment = W.VerticalAlignment.Center;
            nameRow.Children.Add(ver);
            i1.Children.Add(nameRow);

            _txtVersion = Theme.Text("v—", 12, false, Theme.FgDim);   // 由 SetVersionText 填充
            _txtVersion.Margin = new W.Thickness(0, 8, 0, 0);
            i1.Children.Add(_txtVersion);

            var desc = Theme.Text("戴上耳机自动切，摘下自动回音响。", 12, false, Theme.FgDim);
            desc.Margin = new W.Thickness(0, 6, 0, 0);
            i1.Children.Add(desc);
            // 检查更新与项目主页和版本信息放同一张卡片
            var btnRow = new WC.StackPanel();
            btnRow.Orientation = WC.Orientation.Horizontal;
            btnRow.Margin = new W.Thickness(0, 16, 0, 0);
            _btnUpdate = Theme.PrimaryButton("检查更新", delegate { if (OnCheckUpdate != null) OnCheckUpdate(); });
            _btnUpdate.Margin = new W.Thickness(0, 0, 8, 0);
            btnRow.Children.Add(_btnUpdate);
            btnRow.Children.Add(Theme.GhostButton("打开项目主页", delegate
            {
                try { System.Diagnostics.Process.Start("https://github.com/Rinmoonrobot27K/headset-audio-switch-releases"); } catch { }
            }));
            i1.Children.Add(btnRow);

            // 检查更新/下载的进度显示（不依赖托盘通知，全部在窗口内呈现）
            _updateText = Theme.Text("", 12, false, Theme.FgDim);
            _updateText.Margin = new W.Thickness(0, 12, 0, 0);
            _updateText.TextWrapping = W.TextWrapping.Wrap;
            _updateText.Visibility = W.Visibility.Collapsed;
            i1.Children.Add(_updateText);

            _updateBar = new WC.ProgressBar();
            _updateBar.Minimum = 0;
            _updateBar.Maximum = 100;
            _updateBar.Value = 0;
            _updateBar.Height = 4;
            _updateBar.Margin = new W.Thickness(0, 8, 0, 0);
            _updateBar.Visibility = W.Visibility.Collapsed;
            _updateBar.BorderThickness = new W.Thickness(0);
            _updateBar.Background = new WM.SolidColorBrush(Theme.Border);
            _updateBar.Foreground = new WM.SolidColorBrush(Theme.Accent);
            SlimProgress.Apply(_updateBar);
            i1.Children.Add(_updateBar);

            c1.Child = i1;
            root.Children.Add(c1);
            return root;
        }

        // ===== 状态更新（由 App 的 OnState 调用）=====
        public void SetState(HeadsetState st, string detail)
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => SetState(st, detail))); return; }
            WM.Color c;
            string t;
            switch (st)
            {
                case HeadsetState.Online: c = Theme.Green; t = "耳机在线"; break;
                case HeadsetState.Offline: c = Theme.Gray; t = "耳机离线"; break;
                case HeadsetState.NoDongle: c = Theme.Gray; t = "未检测到接收器"; break;
                // 无响应统一按「离线」呈现（用户要求：不要再单列一个状态）
                case HeadsetState.NotResponding: c = Theme.Gray; t = "耳机离线"; break;
                default: c = Theme.Accent; t = "未知"; break;
            }
            if (_dot != null) _dot.Background = new WM.SolidColorBrush(c);
            if (_stateText != null) { _stateText.Text = t; _stateText.Foreground = new WM.SolidColorBrush(c); }
            if (_dotBig != null) _dotBig.Background = new WM.SolidColorBrush(c);
            if (_detailText != null) _detailText.Text = detail;
            if (TitleText != null) TitleText.Text = "耳机音频自动切换 · " + t;
        }

        public WC.TextBlock TitleText;

        // ===== 矢量耳机图标 =====
        static W.FrameworkElement HeadphoneIcon(double size, WM.Color color)
        {
            var canvas = new WC.Canvas();
            canvas.Width = size;
            canvas.Height = size;
            canvas.VerticalAlignment = W.VerticalAlignment.Center;

            var head = new System.Windows.Shapes.Path();
            var geo = new WM.PathGeometry();
            var fig = new WM.PathFigure();
            fig.StartPoint = new W.Point(size * 0.12, size * 0.62);
            var arc = new WM.ArcSegment();
            arc.Point = new W.Point(size * 0.88, size * 0.62);
            arc.Size = new W.Size(size * 0.38, size * 0.38);
            arc.SweepDirection = WM.SweepDirection.Clockwise;
            arc.IsLargeArc = false;
            fig.Segments.Add(arc);
            geo.Figures.Add(fig);
            head.Data = geo;
            head.Stroke = new WM.SolidColorBrush(color);
            head.StrokeThickness = size * 0.09;
            head.Fill = WM.Brushes.Transparent;
            canvas.Children.Add(head);

            var l = new WC.Border();
            l.Width = size * 0.16; l.Height = size * 0.28;
            l.CornerRadius = new W.CornerRadius(size * 0.06);
            l.Background = new WM.SolidColorBrush(color);
            WC.Canvas.SetLeft(l, size * 0.08);
            WC.Canvas.SetTop(l, size * 0.56);
            canvas.Children.Add(l);

            var r = new WC.Border();
            r.Width = size * 0.16; r.Height = size * 0.28;
            r.CornerRadius = new W.CornerRadius(size * 0.06);
            r.Background = new WM.SolidColorBrush(color);
            WC.Canvas.SetLeft(r, size * 0.76);
            WC.Canvas.SetTop(r, size * 0.56);
            canvas.Children.Add(r);

            return canvas;
        }

        // 设备页控件（下一阶段接数据）
        public DarkCombo _cbPlayHead;
        public DarkCombo _cbPlaySpk;
        WC.Border _dotBig;
        WC.TextBlock _linkDetail;

        // 麦克风页
        public ToggleSwitch _chkMic;
        public ToggleSwitch _chkGuard;
        public DarkCombo _cbHeadMic;
        public DarkCombo _cbSpkMic;

        // 高级页
        public ToggleSwitch _chkSync;
        WC.Border _segAuto, _segHead, _segSpk;

        // 日志页
        public WC.TextBox _txtLog;

        // 底部状态栏 / 模式文字
        WC.TextBlock _statusBar;
        WC.TextBlock _modeText;

        // 关于页
        public WC.TextBlock _txtVersion;
        public ToggleSwitch _chkStartup;
        public ToggleSwitch _chkAutoUpdate;
        WC.Border _btnApply;

        // 更新提示条（叠加在主窗口内容区顶部，可关闭）
        WC.Border _updateBanner;
        WC.TextBlock _bannerTitle;
        WC.TextBlock _bannerNotes;
        Action _bannerUpdateAction;
        Action _bannerClosedAction;
        WC.Border _btnUpdate;
        WC.TextBlock _updateText;
        WC.ProgressBar _updateBar;
        System.Windows.Threading.DispatcherTimer _fakeProgress;

        /// <summary>当前自启开关的期望值（点应用/确认时由 App 写入启动文件夹）</summary>
        public bool StartupEnabled { get { return _chkStartup != null && _chkStartup.IsOn; } }

        // 自启已改为"应用后生效"，不再需要即时回调

        /// <summary>日志追加（由 App 调用，带 200ms 合并，避免刷屏卡顿）</summary>
        public void AppendLog(string line)
        {
            if (_txtLog == null) return;
            _logLines.Add(line);
            if (_logLines.Count > 4000) _logLines.RemoveRange(0, 2000);
            if (!MatchLogLine(line)) return;   // 不匹配当前过滤条件：只留底，不显示
            _txtLog.AppendText(line + "\n");
            // 超过 2000 行时截断头部，防止越来越慢
            if (_txtLog.Text.Length > 120000)
                _txtLog.Text = _txtLog.Text.Substring(_txtLog.Text.Length - 100000);
            _txtLog.ScrollToEnd();
        }

        bool MatchLogLine(string line)
        {
            if (_logFilter.Length == 0) return true;
            foreach (string t in _logFilter.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                if (line.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0) return false;
            return true;
        }

        /// <summary>按当前过滤条件重建日志显示（从 _logLines 全量重算）</summary>
        void RebuildLogView()
        {
            if (_txtLog == null) return;
            try
            {
                var sb = new System.Text.StringBuilder();
                int shown = 0;
                for (int i = 0; i < _logLines.Count; i++)
                {
                    if (!MatchLogLine(_logLines[i])) continue;
                    sb.AppendLine(_logLines[i]);
                    shown++;
                }
                if (_logFilter.Length > 0 && shown == 0)
                    sb.AppendLine("（没有包含 \"" + _logFilter + "\" 的记录）");
                string text = sb.ToString();
                if (text.Length > 120000) text = text.Substring(text.Length - 100000);
                _txtLog.Text = text;
                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        try { _txtLog.ScrollToEnd(); } catch { }
                    }), System.Windows.Threading.DispatcherPriority.Background);
                }
                catch { }
            }
            catch { }
        }

        /// <summary>日志页是否还没有内容（以内存中的行数为准，不受过滤影响）</summary>
        public bool LogEmpty
        {
            get { try { return _txtLog == null || _logLines.Count == 0; } catch { return true; } }
        }

        /// <summary>
        /// 从日志文件尾部灌入历史（只在日志页为空时调用一次）。
        /// 内存队列只能留住"程序启动以来"的最近 500 条，而文件里有完整历史，
        /// 打开窗口时直接读文件尾部，用户能看到更早的记录。
        /// </summary>
        public void LoadLogTail(string path, int maxLines)
        {
            try
            {
                if (_txtLog == null || !System.IO.File.Exists(path)) return;
                string[] lines = System.IO.File.ReadAllLines(path);
                if (lines.Length == 0) return;
                int from = Math.Max(0, lines.Length - maxLines);
                _logLines.Clear();
                for (int i = from; i < lines.Length; i++) _logLines.Add(lines[i]);
                RebuildLogView();
            }
            catch { }
        }

        /// <summary>刷新模式分段按钮的选中态</summary>
        public void SetModeIndex(int index)
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => SetModeIndex(index))); return; }
            ApplySegState(_segAuto, index == 0 || index < 0);
            ApplySegState(_segHead, index == 1);
            ApplySegState(_segSpk, index == 2);
        }

        /// <summary>显示接收器链路值等细节</summary>
        public void SetLinkDetail(string text)
        {
            if (_linkDetail == null) return;
            _linkDetail.Text = text ?? "";
        }

        /// <summary>更新版本号文字</summary>
        public void SetVersionText(string v)
        {
            if (_txtVersion != null) _txtVersion.Text = v;
        }

        /// <summary>同步开机自启开关状态（程序读取/修改后调用）</summary>
        public void SetStartupOption(bool enabled)
        {
            // 可能从命名管道线程（--open）进来，改 WPF 控件前必须切回 UI 线程，
            // 否则抛"调用线程无法访问此对象"
            if (!Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(new Action(delegate { SetStartupOption(enabled); })); } catch { }
                return;
            }
            // IsOn 的 setter 只做动画、不触发 Changed，所以这里不需要抑制标志
            if (_chkStartup != null) _chkStartup.IsOn = enabled;
        }

        /// <summary>读出界面上的轮询间隔（非法则返回 0）</summary>

        // ================= 与旧 MainForm 对齐的公开接口（App 不用改） =================

        public bool allowClose = false;
        public Func<bool> SaveNow2;   // 兼容旧字段名，实际用 SaveNow

        public Device SelectedHeadset { get { return _selHead; } }
        public Device SelectedSpeaker { get { return _selSpk; } }
        public Device SelectedHeadsetMic { get { return _selHeadMic; } }
        public Device SelectedSpeakerMic { get { return _selSpkMic; } }

        public bool MicEnabled { get { return _chkMic != null && _chkMic.IsOn; } }
        public bool MicGuardEnabled { get { return _chkGuard != null && _chkGuard.IsOn; } }
        public bool SyncOnStart { get { return _chkSync != null && _chkSync.IsOn; } }
        public int[] Roles { get { return new int[] { 0, 2 }; } }

        // —— 未保存修改跟踪 ——
        bool _dirty;
        bool _suppressDirty = true;   // 构造期间与程序赋值时抑制，避免误标脏

        public bool IsDirty { get { return _dirty; } }

        /// <summary>控件被用户改过（下拉选择、开关切换、轮询间隔编辑）</summary>
        void MarkDirty()
        {
            if (_suppressDirty) return;
            _dirty = true;
            UpdateActionButtons();
        }

        public void MarkClean() { _dirty = false; UpdateActionButtons(); }

        /// <summary>应用：保存但不关窗（失败就留在窗口，让用户看到提示）</summary>
        void DoApply()
        {
            if (!_dirty) return;   // 没有改动就不做任何事（按钮本应已置灰）
            bool ok = false;
            try { if (SaveNow != null) ok = SaveNow(); } catch { ok = false; }
            if (ok) { _dirty = false; UpdateActionButtons(); }
        }

        /// <summary>确认：保存后关窗；保存失败不关，避免改动悄悄丢掉</summary>
        void DoConfirm()
        {
            if (_dirty)
            {
                bool ok = false;
                try { if (SaveNow != null) ok = SaveNow(); } catch { ok = false; }
                if (!ok) return;
                _dirty = false;
            }
            UpdateActionButtons();
            e_AllowClose = true;
            try { Close(); } finally { e_AllowClose = false; }
        }

        /// <summary>取消：丢弃本次改动（控件恢复成磁盘上生效的配置）后关窗</summary>
        void DoCancel()
        {
            if (_dirty)
            {
                try { if (ReloadConfig != null) ReloadConfig(); } catch { }
                _dirty = false;
            }
            UpdateActionButtons();
            e_AllowClose = true;
            try { Close(); } finally { e_AllowClose = false; }
        }

        bool e_AllowClose;


        /// <summary>
        /// 在窗口内显示检查更新/下载的进度。
        /// percent >= 0：确定进度；percent &lt; 0：不确定（缓慢爬升到 90，避免看起来卡住）。
        /// 不再用托盘气泡，所有反馈都在界面里。
        /// </summary>
        public void UpdateProgress(string text, int percent)
        {
            if (!Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(new Action(delegate { UpdateProgress(text, percent); })); } catch { }
                return;
            }
            if (_updateText == null) return;

            if (!string.IsNullOrEmpty(text))
            {
                _updateText.Text = text;
                _updateText.Visibility = W.Visibility.Visible;
            }

            if (_updateBar == null) return;
            if (percent >= 0)
            {
                StopFakeProgress();
                _updateBar.Visibility = W.Visibility.Visible;
                _updateBar.Value = Math.Max(0, Math.Min(100, percent));
            }
            else
            {
                _updateBar.Visibility = W.Visibility.Visible;
                StartFakeProgress();
            }
        }

        void StartFakeProgress()
        {
            if (_fakeProgress != null) return;
            if (_updateBar.Value >= 90) _updateBar.Value = 0;
            _fakeProgress = new System.Windows.Threading.DispatcherTimer();
            _fakeProgress.Interval = TimeSpan.FromMilliseconds(120);
            _fakeProgress.Tick += delegate
            {
                if (_updateBar == null) return;
                if (_updateBar.Value < 90) _updateBar.Value += 2;
            };
            _fakeProgress.Start();
        }

        void StopFakeProgress()
        {
            if (_fakeProgress == null) return;
            _fakeProgress.Stop();
            _fakeProgress = null;
        }

        /// <summary>后台自动更新开关的当前值</summary>
        public bool AutoUpdateEnabled
        {
            get { return _chkAutoUpdate != null && _chkAutoUpdate.IsOn; }
        }

        /// <summary>显示更新提示条（主窗口叠加，可关闭）。onUpdate 为「立即更新」回调</summary>
        public void ShowUpdateBanner(string ver, string notes, Action onUpdate, Action onClosed)
        {
            if (!Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(new Action(delegate { ShowUpdateBanner(ver, notes, onUpdate, onClosed); })); } catch { }
                return;
            }
            _bannerUpdateAction = onUpdate;
            _bannerClosedAction = onClosed;
            if (_bannerTitle != null) _bannerTitle.Text = "发现新版本 v" + ver;
            if (_bannerNotes != null) _bannerNotes.Text = string.IsNullOrEmpty(notes) ? "有新版本可用" : notes;
            if (_updateBanner != null) _updateBanner.Visibility = W.Visibility.Visible;
        }

        /// <summary>更新提示条文字（如下载进度）</summary>
        public void SetUpdateBannerText(string text)
        {
            if (!Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(new Action(delegate { SetUpdateBannerText(text); })); } catch { }
                return;
            }
            if (_bannerTitle != null) _bannerTitle.Text = text;
        }

        public void HideUpdateBanner()
        {
            if (!Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(new Action(HideUpdateBanner)); } catch { }
                return;
            }
            if (_updateBanner != null) _updateBanner.Visibility = W.Visibility.Collapsed;
        }

        /// <summary>检查更新/下载期间禁用按钮并变淡，结束后恢复</summary>
        public void SetUpdateBusy(bool busy)
        {
            if (!Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(new Action(delegate { SetUpdateBusy(busy); })); } catch { }
                return;
            }
            if (_btnUpdate == null) return;
            _btnUpdate.IsHitTestVisible = !busy;
            _btnUpdate.Opacity = busy ? 0.45 : 1.0;
        }

        /// <summary>收起进度区（下次检查前清场）</summary>
        public void ResetProgress()
        {
            if (!Dispatcher.CheckAccess())
            {
                try { Dispatcher.BeginInvoke(new Action(ResetProgress)); } catch { }
                return;
            }
            StopFakeProgress();
            if (_updateText != null)
            {
                _updateText.Text = "";
                _updateText.Visibility = W.Visibility.Collapsed;
            }
            if (_updateBar != null)
            {
                _updateBar.Value = 0;
                _updateBar.Visibility = W.Visibility.Collapsed;
            }
        }

        /// <summary>启动文件夹里是否有本程序的快捷方式（自启的真实状态）</summary>
        static bool StartupShortcutExists()
        {
            try
            {
                string lnk = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                    "耳机音频自动切换.lnk");
                return System.IO.File.Exists(lnk);
            }
            catch { return false; }
        }

        /// <summary>没有未保存改动时「应用」置灰不可点</summary>
        void UpdateActionButtons()
        {
            if (_btnApply == null) return;
            bool can = _dirty;
            // 自绘 Border 不会因为 IsEnabled=false 自动屏蔽点击，必须同时关掉命中测试
            _btnApply.IsEnabled = can;
            _btnApply.IsHitTestVisible = can;
            _btnApply.Opacity = can ? 1.0 : 0.45;
        }

        /// <summary>
        /// 把配置回灌到控件。
        /// 两个用途：① 首次初始化；② 关闭窗口时用户选「否」——丢弃这次修改，
        /// 控件必须恢复成磁盘上生效的配置，否则下次打开看起来像"已经保存了"。
        /// </summary>
        public void ApplyConfig(Config cfg, List<Device> plays, List<Device> mics)
        {
            _suppressDirty = true;
            try
            {
                SetSelection(
                    Config.FindDevice(cfg.HeadsetId, cfg.HeadsetName, plays),
                    Config.FindDevice(cfg.SpeakerId, cfg.SpeakerName, plays),
                    Config.FindDevice(cfg.HeadsetMicId, cfg.HeadsetMicName, mics),
                    Config.FindDevice(cfg.SpeakerMicId, cfg.SpeakerMicName, mics));
                FillCombos(plays, mics);
                if (_chkMic != null) _chkMic.IsOn = cfg.MicEnabled;
                if (_chkGuard != null) _chkGuard.IsOn = cfg.MicGuard;
                if (_chkSync != null) _chkSync.IsOn = cfg.SyncOnStart;
                if (_chkAutoUpdate != null) _chkAutoUpdate.IsOn = cfg.AutoUpdate;
                // 自启的真实状态在文件系统里（启动文件夹的快捷方式），不在 config.ini
                if (_chkStartup != null) _chkStartup.IsOn = StartupShortcutExists();
            }
            finally { _suppressDirty = false; }
        }

        public void SetDirty(string msg, bool warn)
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => SetDirty(msg, warn))); return; }
            if (_statusBar == null) return;
            _statusBar.Text = msg;
            _statusBar.Foreground = new WM.SolidColorBrush(warn ? Theme.Orange : Theme.FgDim);
        }

        public void SetAction(string msg) { SetDirty(msg, false); }

        /// <summary>模式文案（"自动跟随" / "手动 · 耳机组"）</summary>
        public void SetMode(string text, System.Drawing.Color color)
        {
            if (_modeText == null) return;
            _modeText.Text = text;
            _modeText.Foreground = new WM.SolidColorBrush(
                WM.Color.FromRgb(color.R, color.G, color.B));
        }

        /// <summary>重新扫描设备并填充下拉框</summary>
        public void RefreshDevices()
        {
            if (InvokeRequired) { BeginInvoke(new Action(RefreshDevices)); return; }
            // 必须重新枚举：原来的实现只是把启动时的旧列表重填一遍，
            // 接收器开机后才插回时，列表里永远看不到它。
            FillCombos(Audio.EnumDevices(false), Audio.EnumDevices(true));
        }

        // 当前选中项（索引对应 Device 列表）
        Device _selHead, _selSpk, _selHeadMic, _selSpkMic;
        List<Device> _devices, _mics;

        /// <summary>填充设备下拉框（保留当前选中）</summary>
        /// <summary>
        /// 设置当前选中（供 App 在首次 FillCombos 前用 config.ini 的值喂进来）。
        /// 不这么做的话，下拉框初始没有期望值，会落到列表第一项。
        /// </summary>
        public void SetSelection(Device head, Device spk, Device headMic, Device spkMic)
        {
            if (head != null) _selHead = head;
            if (spk != null) _selSpk = spk;
            if (headMic != null) _selHeadMic = headMic;
            if (spkMic != null) _selSpkMic = spkMic;
        }

        public void FillCombos(List<Device> plays, List<Device> mics)
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => FillCombos(plays, mics))); return; }
            _devices = plays;
            _mics = mics;

            List<string> pn = MakeNames(plays);
            _cbPlayHead.SetItems(pn, IndexOf(_cbPlayHead, plays, _selHead));
            _cbPlaySpk.SetItems(pn, IndexOf(_cbPlaySpk, plays, _selSpk));
            // 只同步播放这两个！
            // 原来这里调的是 SyncSelection()（四个一起 Pick），而第一次填充时
            // 麦克风下拉还没有索引，Pick() 返回 null，把 App 刚用 SetSelection()
            // 设好的麦克风初值清空了 —— 表现就是"修好播放，麦克风又都变成同一台"。
            SyncPlay();

            if (mics != null && _cbHeadMic != null && _cbSpkMic != null)
            {
                List<string> mn = MakeNames(mics);
                _cbHeadMic.SetItems(mn, IndexOf(_cbHeadMic, mics, _selHeadMic));
                _cbSpkMic.SetItems(mn, IndexOf(_cbSpkMic, mics, _selSpkMic));
                SyncMic();
            }
        }

        /// <summary>
        /// 生成下拉显示名：同名设备追加序号。
        /// 雷蛇这类耳机会暴露多个同名端点（Game/Chat），名字完全一样，
        /// 列表里两条一模一样，用户没法区分，按名字找索引也会选错。
        /// </summary>
        static List<string> MakeNames(List<Device> list)
        {
            var names = new List<string>();
            var seen = new Dictionary<string, int>();
            foreach (var d in list)
            {
                string n = string.IsNullOrEmpty(d.Name) ? "(未知设备)" : d.Name;
                int c;
                if (seen.TryGetValue(n, out c)) { c++; seen[n] = c; names.Add(n + "  (" + c + ")"); }
                else { seen[n] = 1; names.Add(n); }
            }
            return names;
        }

        /// <summary>
        /// 按设备 ID 找索引。按名字找会在同名端点（Game/Chat）上选错设备。
        /// 找不到（或无期望值）时返回 -1 ="未选择"。
        /// 原来返回 0，会把下拉静默指向列表第一项——首次打开时耳机/音响都被
        /// 选成同一台设备，之后的「保存并应用」还会把这个错值写回 config.ini。
        /// </summary>
        static int IndexOf(DarkCombo cb, List<Device> list, Device keep)
        {
            if (cb == null || list == null) return -1;
            if (keep != null)
            {
                for (int i = 0; i < list.Count; i++)
                    if (list[i].Id == keep.Id) return i;
            }
            return -1;
        }

        /// <summary>下拉选择变化后同步选中项</summary>
        /// <summary>只同步播放这两个，不碰麦克风</summary>
        void SyncPlay()
        {
            _selHead = Pick(_cbPlayHead, _devices);
            _selSpk = Pick(_cbPlaySpk, _devices);
        }

        /// <summary>只同步麦克风这两个</summary>
        void SyncMic()
        {
            _selHeadMic = Pick(_cbHeadMic, _mics);
            _selSpkMic = Pick(_cbSpkMic, _mics);
        }

        static Device Pick(DarkCombo cb, List<Device> list)
        {
            if (cb == null || list == null) return null;
            int i = cb.SelectedIndex;
            return (i >= 0 && i < list.Count) ? list[i] : null;
        }

        static void ApplySegState(WC.Border seg, bool active)
        {
            if (seg == null) return;
            seg.Background = new WM.SolidColorBrush(active ? Theme.Accent : Theme.CardHover);
            var t = seg.Child as WC.TextBlock;
            if (t != null) t.Foreground = new WM.SolidColorBrush(active ? WM.Colors.White : Theme.FgDim);
        }
    }
}

