using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("FocusGod")]
[assembly: System.Reflection.AssemblyProduct("FocusGod")]

namespace FocusGod
{
    public sealed class Settings
    {
        public string[] Domains = { "bilibili.com", "douyin.com", "zhihu.com" };
        public string[] Processes = { "bilibili", "douyin", "zhihu" };
        public bool CloseBrowserWindow = false;
        public int WarningSeconds = 5;
    }

    public static class Rules
    {
        public static readonly string[] Browsers = { "chrome", "msedge", "firefox", "brave", "vivaldi", "opera", "qqbrowser", "360chrome", "360se", "sogouexplorer" };
        public static string NormalizeDomain(string input)
        {
            string value = (input ?? "").Trim().TrimEnd('.').ToLowerInvariant();
            if (value.Length == 0) return "";
            Uri uri;
            if (!Uri.TryCreate(value.Contains("://") ? value : "https://" + value, UriKind.Absolute, out uri)
                || (uri.Scheme != "http" && uri.Scheme != "https") || !uri.Host.Contains(".")
                || Uri.CheckHostName(uri.Host) == UriHostNameType.Unknown)
                throw new ArgumentException("网站格式不正确：" + input);
            return uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        }
        public static string HostFromAddress(string value)
        {
            if (String.IsNullOrWhiteSpace(value) || value.Trim().Contains(" ")) return "";
            try { return NormalizeDomain(value); } catch { return ""; }
        }
        public static bool IsWeChatArticleUrl(string value)
        {
            Uri uri;
            if (String.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out uri)) return false;
            if (uri.Scheme != "http" && uri.Scheme != "https") return false;
            if (!String.Equals(uri.IdnHost, "mp.weixin.qq.com", StringComparison.OrdinalIgnoreCase)) return false;
            // /s/<id> and legacy /s?__biz=... are public-account article links.
            return uri.AbsolutePath.StartsWith("/s/", StringComparison.OrdinalIgnoreCase)
                || (String.Equals(uri.AbsolutePath, "/s", StringComparison.OrdinalIgnoreCase) && uri.Query.Length > 1);
        }
        public static string MatchBrowser(string address, string title, IEnumerable<string> domains)
        {
            // Temporarily exclude public-account articles, including when a broad custom domain rule matches.
            if (IsWeChatArticleUrl(address)) return null;
            string host = HostFromAddress(address);
            return host.Length > 0 ? MatchHost(host, domains) : MatchTitle(title, domains);
        }
        public static string MatchHost(string host, IEnumerable<string> domains)
        {
            host = (host ?? "").TrimEnd('.').ToLowerInvariant();
            return domains.FirstOrDefault(d => host == d || host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));
        }
        public static string NormalizeProcess(string input)
        {
            string value = (input ?? "").Trim();
            if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) value = value.Substring(0, value.Length - 4);
            if (value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || value.Contains(" "))
                throw new ArgumentException("请填写进程名，例如 douyin.exe，而不是文件路径：" + input);
            return value.ToLowerInvariant();
        }
        // Only recognizable site suffixes are used when the browser does not expose its URL.
        public static string MatchTitle(string title, IEnumerable<string> domains)
        {
            string t = Regex.Replace(title ?? "", @"\s*[-–—]\s*(Google Chrome|Microsoft Edge|Mozilla Firefox|Brave|Vivaldi|Opera)(\s.*)?$", "", RegexOptions.IgnoreCase);
            foreach (string d in domains)
            {
                string pattern = null;
                if (d == "bilibili.com") pattern = @"(^|[_\-–—|\s])(哔哩哔哩(?:\s*[-_]?\s*bilibili)?|bilibili)(\s*[-_]\s*哔哩哔哩)?$";
                if (d == "douyin.com") pattern = @"(^|[_\-–—|\s])抖音(?:\s*[-_，,]\s*记录美好生活)?$";
                if (d == "zhihu.com") pattern = @"(^|[_\-–—|\s])知乎(?:\s*[-_]\s*有问题，就会有答案)?$";
                if (pattern != null && Regex.IsMatch(t.Trim(), pattern, RegexOptions.IgnoreCase)) return d;
            }
            return null;
        }
    }

    internal static class Native
    {
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
        [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] internal static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public INPUTUNION data; }
        [StructLayout(LayoutKind.Explicit)] struct INPUTUNION
        {
            [FieldOffset(0)] public KEYBDINPUT keyboard;
            [FieldOffset(0)] public MOUSEINPUT mouse;
        }
        [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public UIntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int x, y; public uint data, flags, time; public UIntPtr extra; }
        static INPUT Key(ushort code, bool up) { return new INPUT { type = 1, data = new INPUTUNION { keyboard = new KEYBDINPUT { vk = code, flags = up ? 2u : 0u } } }; }
        internal static string Title(IntPtr h) { var s = new StringBuilder(2048); GetWindowText(h, s, s.Capacity); return s.ToString(); }
        internal static string ProcessName(IntPtr h)
        {
            uint id; GetWindowThreadProcessId(h, out id);
            try { using (var p = Process.GetProcessById((int)id)) return p.ProcessName.ToLowerInvariant(); } catch { return ""; }
        }
        internal static bool CloseTab(IntPtr target)
        {
            if (GetForegroundWindow() != target || !IsWindow(target)) return false;
            // Never combine our shortcut with keys the user is holding.
            foreach (int key in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }) if (GetAsyncKeyState(key) < 0) return false;
            INPUT[] keys = { Key(0x11, false), Key(0x57, false), Key(0x57, true), Key(0x11, true) };
            uint sent = SendInput((uint)keys.Length, keys, Marshal.SizeOf(typeof(INPUT)));
            if (sent != keys.Length)
            {
                INPUT[] release = { Key(0x57, true), Key(0x11, true) };
                SendInput(2, release, Marshal.SizeOf(typeof(INPUT)));
                return false;
            }
            return true;
        }
    }

    internal sealed class Detection
    {
        public IntPtr Window;
        public string Title, Process, Rule, Address;
        public bool Browser;
    }

    internal static class Detector
    {
        // Read browser chrome only: do not inspect page contents or screenshots.
        static string Address(IntPtr window)
        {
            try
            {
                var root = AutomationElement.FromHandle(window);
                var queue = new Queue<Tuple<AutomationElement, int>>();
                queue.Enqueue(Tuple.Create(root, 0));
                var walker = TreeWalker.ControlViewWalker;
                int count = 0;
                while (queue.Count > 0 && count++ < 240)
                {
                    var item = queue.Dequeue();
                    var element = item.Item1;
                    var info = element.Current;
                    if (info.ControlType == ControlType.Document) continue;
                    if (info.ControlType == ControlType.Edit || info.ControlType == ControlType.ComboBox)
                    {
                        string name = (info.Name + " " + info.AutomationId).ToLowerInvariant();
                        if (name.Contains("address") || name.Contains("地址") || name.Contains("urlbar") || name.Contains("omnibox") || name.Contains("location"))
                        {
                            object pattern;
                            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
                            {
                                string value = ((ValuePattern)pattern).Current.Value;
                                if (Rules.HostFromAddress(value).Length > 0) return value;
                            }
                        }
                    }
                    if (item.Item2 >= 9) continue;
                    var child = walker.GetFirstChild(element);
                    int siblings = 0;
                    while (child != null && siblings++ < 60 && queue.Count < 240)
                    {
                        queue.Enqueue(Tuple.Create(child, item.Item2 + 1));
                        child = walker.GetNextSibling(child);
                    }
                }
            }
            catch (Exception) { /* Some browsers/elevated apps do not provide accessibility. */ }
            return "";
        }
        public static Detection Inspect(IntPtr window, Settings settings)
        {
            string process = Native.ProcessName(window);
            bool browser = Rules.Browsers.Contains(process);
            string title = Native.Title(window);
            if (browser)
            {
                string address = Address(window);
                string match = Rules.MatchBrowser(address, title, settings.Domains);
                if (match != null) return new Detection { Window = window, Title = title, Process = process, Browser = true, Rule = match, Address = address };
            }
            else if (process != "weixin" && process != "wechat" && settings.Processes.Contains(process)
                && process != Process.GetCurrentProcess().ProcessName.ToLowerInvariant())
                return new Detection { Window = window, Title = title, Process = process, Browser = false, Rule = process + ".exe", Address = "" };
            return null;
        }
    }

    internal sealed class WarningForm : Form
    {
        Label countdown;
        internal bool Skip;
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000; return p; } }
        internal WarningForm(string rule, bool tab)
        {
            Text = "FocusGod · 娱乐提醒"; FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(380, 185); BackColor = Color.FromArgb(25, 36, 54);
            ForeColor = Color.White; Font = new Font("Microsoft YaHei UI", 10);
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(area.Right - Width - 24, area.Bottom - Height - 24);
            Controls.Add(new Label { Text = "该回到专注状态了", Font = new Font(Font.FontFamily, 16, FontStyle.Bold), Location = new Point(20, 16), AutoSize = true });
            Controls.Add(new Label { Text = "检测到：" + rule, Location = new Point(20, 57), Size = new Size(340, 25), AutoEllipsis = true });
            countdown = new Label { Location = new Point(20, 89), Size = new Size(340, 25) };
            Controls.Add(countdown);
            var skip = new Button { Text = "本次放行 5 分钟", Location = new Point(20, 130), Size = new Size(165, 34), FlatStyle = FlatStyle.Flat };
            skip.Click += delegate { Skip = true; }; Controls.Add(skip);
            Controls.Add(new Label { Text = "切换窗口可取消", Location = new Point(205, 138), AutoSize = true, ForeColor = Color.LightGray });
            Tag = tab;
        }
        internal void UpdateTime(int seconds) { countdown.Text = seconds + " 秒后关闭" + ((bool)Tag ? "当前娱乐标签页" : "该应用窗口"); }
    }

    internal sealed class MainForm : Form
    {
        static readonly string DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FocusGod");
        static readonly string SettingsPath = Path.Combine(DataDirectory, "settings.json");
        static readonly string LegacySettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FocusGuard", "settings.json");
        Settings settings;
        TextBox domains, processes;
        ComboBox action;
        NumericUpDown delay;
        Label state, detail;
        Button toggle;
        ListBox events;
        NotifyIcon tray;
        System.Windows.Forms.Timer timer;
        Task<Detection> scan;
        bool monitoring, exiting, closingAction;
        Detection pending;
        WarningForm warning;
        DateTime deadline, nextScan;
        readonly Dictionary<string, DateTime> exemptions = new Dictionary<string, DateTime>();
        int generation, scanGeneration;

        public MainForm()
        {
            settings = LoadSettings();
            Text = "FocusGod"; StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(820, 740); MinimumSize = new Size(790, 750);
            Font = new Font("Microsoft YaHei UI", 10); BackColor = Color.FromArgb(244, 247, 251);
            ForeColor = Color.FromArgb(30, 45, 65); AutoScaleMode = AutoScaleMode.Dpi;
            BuildUI();
            tray = new NotifyIcon { Icon = SystemIcons.Shield, Text = "FocusGod · 已暂停", Visible = true };
            var menu = new ContextMenuStrip();
            menu.Items.Add("打开控制面板", null, delegate { Restore(); });
            menu.Items.Add("开始 / 暂停检测", null, delegate { Toggle(); });
            menu.Items.Add("退出", null, delegate { exiting = true; Close(); });
            tray.ContextMenuStrip = menu; tray.DoubleClick += delegate { Restore(); };
            timer = new System.Windows.Forms.Timer { Interval = 250 };
            timer.Tick += Tick; timer.Start();
            FormClosing += OnClosing;
            Log("准备就绪。点击“开始检测”后生效；仅检测前台窗口。");
        }
        void BuildUI()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(28, 20, 28, 20), ColumnCount = 1, RowCount = 7 };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 93));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 235));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);
            var heading = new Panel { Dock = DockStyle.Fill };
            heading.Controls.Add(new Label { Text = "FocusGod", Font = new Font(Font.FontFamily, 25, FontStyle.Bold), AutoSize = true, Location = new Point(0, 0) });
            heading.Controls.Add(new Label { Text = "少一点分心，把时间留给重要的事。", AutoSize = true, Location = new Point(3, 50), ForeColor = Color.SlateGray });
            root.Controls.Add(heading, 0, 0);
            var statusPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(228, 236, 248), Margin = new Padding(0, 0, 0, 16) };
            state = new Label { Text = "● 已暂停", Font = new Font(Font.FontFamily, 14, FontStyle.Bold), AutoSize = true, Location = new Point(16, 10) };
            detail = new Label { Text = "开始后，自动检查当前正在使用的应用或网页。", AutoSize = true, Location = new Point(18, 44) };
            statusPanel.Controls.Add(state); statusPanel.Controls.Add(detail); root.Controls.Add(statusPanel, 0, 1);
            var lists = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
            lists.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); lists.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            domains = RuleEditor(lists, 0, "限制的网站", "每行一个域名，包含其所有子域名", settings.Domains);
            processes = RuleEditor(lists, 1, "限制的桌面应用", "每行一个进程名，可在任务管理器中查看", settings.Processes);
            root.Controls.Add(lists, 0, 2);
            var options = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(0, 8, 0, 0) };
            options.Controls.Add(new Label { Text = "浏览器处理", AutoSize = true, Margin = new Padding(0, 7, 8, 0) });
            action = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210 };
            action.Items.AddRange(new object[] { "只关闭当前娱乐标签页", "关闭整个浏览器窗口" }); action.SelectedIndex = settings.CloseBrowserWindow ? 1 : 0; options.Controls.Add(action);
            options.Controls.Add(new Label { Text = "提醒倒计时", AutoSize = true, Margin = new Padding(18, 7, 8, 0) });
            delay = new NumericUpDown { Minimum = 2, Maximum = 30, Value = Math.Max(2, Math.Min(30, settings.WarningSeconds)), Width = 65 };
            options.Controls.Add(delay); options.Controls.Add(new Label { Text = "秒", AutoSize = true, Margin = new Padding(4, 7, 0, 0) });
            options.SetFlowBreak(options.Controls[options.Controls.Count - 1], true);
            options.Controls.Add(new Label { Text = "检测方式：地址栏优先；不可读取时，仅对预设网站使用标题后缀识别。", AutoSize = true, ForeColor = Color.SlateGray, Margin = new Padding(0, 4, 0, 0) });
            root.Controls.Add(options, 0, 3);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0) };
            toggle = new Button { Text = "开始检测", Size = new Size(160, 40), BackColor = Color.FromArgb(37, 99, 235), ForeColor = Color.White, FlatStyle = FlatStyle.Flat }; toggle.FlatAppearance.BorderSize = 0;
            toggle.Click += delegate { Toggle(); }; buttons.Controls.Add(toggle);
            var save = new Button { Text = "保存设置", Size = new Size(120, 40), FlatStyle = FlatStyle.Flat, Margin = new Padding(12, 3, 3, 3) };
            save.Click += delegate { Save(); }; buttons.Controls.Add(save);
            var exit = new Button { Text = "退出软件", Size = new Size(120, 40), FlatStyle = FlatStyle.Flat, Margin = new Padding(12, 3, 3, 3) };
            exit.Click += delegate { exiting = true; Close(); }; buttons.Controls.Add(exit); root.Controls.Add(buttons, 0, 4);
            root.Controls.Add(new Label { Text = "活动记录（仅本次运行，保存在内存中）", AutoSize = true, Margin = new Padding(0, 5, 0, 0) }, 0, 5);
            events = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Color.White, HorizontalScrollbar = true, IntegralHeight = false, Margin = new Padding(0, 4, 0, 0) }; root.Controls.Add(events, 0, 6);
        }
        TextBox RuleEditor(TableLayoutPanel parent, int column, string title, string hint, string[] values)
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(column == 0 ? 0 : 10, 0, column == 0 ? 10 : 0, 10) };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30)); panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 28)); panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.Controls.Add(new Label { Text = title, Font = new Font(Font.FontFamily, 12, FontStyle.Bold), AutoSize = true }, 0, 0);
            panel.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = Color.SlateGray, Font = new Font(Font.FontFamily, 9) }, 0, 1);
            var box = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, Text = String.Join(Environment.NewLine, values), BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0), Font = new Font("Consolas", 12) };
            panel.Controls.Add(box, 0, 2); parent.Controls.Add(panel, column, 0); return box;
        }
        static Settings LoadSettings()
        {
            try
            {
                string source = File.Exists(SettingsPath) ? SettingsPath : LegacySettingsPath;
                if (File.Exists(source))
                {
                    var s = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(source));
                    if (s == null || s.Domains == null || s.Processes == null) throw new InvalidDataException();
                    s.Domains = s.Domains.Select(Rules.NormalizeDomain).Where(x => x.Length > 0).Distinct().ToArray();
                    s.Processes = s.Processes.Select(Rules.NormalizeProcess).Where(x => x.Length > 0).Distinct().ToArray();
                    return s;
                }
            }
            catch (Exception ex) { MessageBox.Show("设置文件无法读取，将使用默认设置。\n" + ex.Message, "FocusGod"); }
            return new Settings();
        }
        bool Save()
        {
            try
            {
                var s = new Settings {
                    Domains = domains.Lines.Select(Rules.NormalizeDomain).Where(x => x.Length > 0).Distinct().ToArray(),
                    Processes = processes.Lines.Select(Rules.NormalizeProcess).Where(x => x.Length > 0).Distinct().ToArray(),
                    CloseBrowserWindow = action.SelectedIndex == 1, WarningSeconds = (int)delay.Value
                };
                var forbidden = new[] { "explorer", "dwm", "csrss", "winlogon", "taskmgr", "focusguard", "weixin", "wechat" };
                if (s.Processes.Any(x => forbidden.Contains(x) || Rules.Browsers.Contains(x)))
                    throw new ArgumentException("请勿把浏览器、微信或系统进程加入应用名单。浏览器请通过左侧域名设置限制。");
                Directory.CreateDirectory(DataDirectory);
                string temporary = SettingsPath + ".tmp";
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(s), new UTF8Encoding(false));
                if (File.Exists(SettingsPath)) File.Replace(temporary, SettingsPath, null); else File.Move(temporary, SettingsPath);
                settings = s; generation++; CancelWarning(); exemptions.Clear(); Log("设置已保存。"); return true;
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "未能保存设置", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
        }
        void Toggle()
        {
            if (!monitoring && !Save()) return;
            monitoring = !monitoring; generation++; CancelWarning();
            state.Text = monitoring ? "● 正在守护专注" : "● 已暂停";
            detail.Text = monitoring ? "只检测前台窗口；关闭面板后继续在系统托盘运行。" : "开始后，自动检查当前正在使用的应用或网页。";
            toggle.Text = monitoring ? "暂停检测" : "开始检测";
            tray.Text = monitoring ? "FocusGod · 检测中" : "FocusGod · 已暂停";
            Log(monitoring ? "已开始检测。" : "已暂停检测。");
        }
        string ExemptionKey(Detection d) { return d.Window.ToInt64() + "|" + d.Rule; }
        void Tick(object sender, EventArgs e)
        {
            if (closingAction) return;
            if (pending != null)
            {
                if (warning.Skip)
                {
                    exemptions[ExemptionKey(pending)] = DateTime.UtcNow.AddMinutes(5);
                    Log("已放行 5 分钟：" + pending.Rule); CancelWarning(); return;
                }
                if (warning.IsDisposed || Native.GetForegroundWindow() != pending.Window || Native.Title(pending.Window) != pending.Title)
                { CancelWarning(); nextScan = DateTime.UtcNow.AddSeconds(1); return; }
                int seconds = (int)Math.Ceiling((deadline - DateTime.UtcNow).TotalSeconds);
                warning.UpdateTime(Math.Max(0, seconds));
                if (seconds <= 0) CompleteClose();
                return;
            }
            if (scan != null)
            {
                if (!scan.IsCompleted) return;
                Detection result = scan.Status == TaskStatus.RanToCompletion ? scan.Result : null;
                scan = null;
                if (!monitoring || scanGeneration != generation || result == null) return;
                if (Native.GetForegroundWindow() != result.Window || Native.Title(result.Window) != result.Title) return;
                DateTime until;
                if (exemptions.TryGetValue(ExemptionKey(result), out until) && until > DateTime.UtcNow) return;
                pending = result; deadline = DateTime.UtcNow.AddSeconds(settings.WarningSeconds);
                warning = new WarningForm(result.Rule, result.Browser && !settings.CloseBrowserWindow);
                warning.UpdateTime(settings.WarningSeconds); warning.Show();
                Log("发现娱乐活动：" + result.Rule + (result.Browser && result.Address.Length == 0 ? "（标题识别）" : ""));
                return;
            }
            if (!monitoring || DateTime.UtcNow < nextScan) return;
            IntPtr window = Native.GetForegroundWindow();
            if (window == IntPtr.Zero || Native.ProcessName(window) == Process.GetCurrentProcess().ProcessName.ToLowerInvariant()) return;
            scanGeneration = generation; var snapshot = settings;
            scan = Task.Run(delegate { return Detector.Inspect(window, snapshot); });
            nextScan = DateTime.UtcNow.AddMilliseconds(1000);
        }
        async void CompleteClose()
        {
            var target = pending; int version = generation;
            closingAction = true; CancelWarning();
            try
            {
                // Re-read the URL immediately before acting, including single-page tab navigation.
                var check = await Task.Run(delegate { return Detector.Inspect(target.Window, settings); });
                if (!monitoring || version != generation || check == null || check.Rule != target.Rule || check.Title != target.Title || Native.GetForegroundWindow() != target.Window)
                { Log("窗口或网页已变化，取消关闭。"); return; }
                bool sent = target.Browser && !settings.CloseBrowserWindow ? Native.CloseTab(target.Window)
                    : Native.IsWindow(target.Window) && Native.GetForegroundWindow() == target.Window && Native.PostMessage(target.Window, 0x0010, IntPtr.Zero, IntPtr.Zero);
                Log(sent ? (target.Browser && !settings.CloseBrowserWindow ? "已发送关闭当前标签页指令：" : "已发送关闭窗口请求：") + target.Rule
                    : "未能发送关闭指令（可能正在按住快捷键，或目标以管理员权限运行）：" + target.Rule);
                nextScan = DateTime.UtcNow.AddSeconds(sent ? 3 : 8);
            }
            catch (Exception ex) { Log("关闭未完成：" + ex.Message); nextScan = DateTime.UtcNow.AddSeconds(8); }
            finally { closingAction = false; }
        }
        void CancelWarning() { pending = null; if (warning != null) { warning.Close(); warning.Dispose(); warning = null; } }
        void Log(string message) { events.Items.Insert(0, DateTime.Now.ToString("HH:mm:ss") + "  " + message); while (events.Items.Count > 150) events.Items.RemoveAt(events.Items.Count - 1); }
        void Restore() { Show(); WindowState = FormWindowState.Normal; Activate(); }
        void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true; Hide();
                tray.ShowBalloonTip(2500, "FocusGod", monitoring ? "正在后台检测。双击托盘图标打开面板，右键可暂停或退出。" : "检测已暂停。双击托盘图标打开面板。", ToolTipIcon.Info);
                return;
            }
            monitoring = false; generation++; timer.Stop(); CancelWarning(); tray.Visible = false; tray.Dispose();
        }
        internal void RenderPreview(string path)
        {
            using (var bitmap = new Bitmap(Width, Height)) { DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size)); bitmap.Save(path); }
        }
    }

    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--self-test") return SelfTest.Run(args.Length > 1 ? args[1] : "test-results.txt");
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            bool created;
            using (var mutex = new Mutex(true, "Local\\FocusGod.Desktop.Singleton", out created))
            {
                if (!created) { MessageBox.Show("FocusGod 已经在运行，请双击系统托盘中的图标打开。", "FocusGod"); return 0; }
                var form = new MainForm();
                if (args.Length > 1 && args[0] == "--preview")
                {
                    form.Show(); Application.DoEvents(); form.RenderPreview(Path.GetFullPath(args[1])); form.Dispose(); return 0;
                }
                Application.Run(form);
            }
            return 0;
        }
    }

    internal static class SelfTest
    {
        static int passed;
        static void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); passed++; }
        internal static int Run(string output)
        {
            try
            {
                Check(Rules.NormalizeDomain("https://WWW.BILIBILI.COM/video/123") == "www.bilibili.com", "URL normalization");
                Check(Rules.MatchHost("www.bilibili.com", new[] { "bilibili.com" }) != null, "subdomain");
                Check(Rules.MatchHost("bilibili.com", new[] { "bilibili.com" }) != null, "exact host");
                Check(Rules.MatchHost("notbilibili.com", new[] { "bilibili.com" }) == null, "domain boundary");
                Check(Rules.MatchHost("bilibili.com.example.org", new[] { "bilibili.com" }) == null, "spoofed suffix");
                Check(Rules.HostFromAddress("search for bilibili.com") == "", "search is not a URL");
                Check(Rules.HostFromAddress("about:blank") == "", "internal URL");
                Check(Rules.NormalizeProcess("Douyin.EXE") == "douyin", "process normalization");
                Check(Rules.MatchTitle("视频_哔哩哔哩_bilibili - Google Chrome", new[] { "bilibili.com" }) != null, "bilibili title");
                Check(Rules.MatchTitle("问题 - 知乎 - Microsoft Edge", new[] { "zhihu.com" }) != null, "zhihu title");
                Check(Rules.MatchTitle("抖音 - 记录美好生活 - Google Chrome", new[] { "douyin.com" }) != null, "douyin title");
                Check(Rules.MatchTitle("bilibili - Google 搜索 - Google Chrome", new[] { "bilibili.com" }) == null, "Google search not blocked");
                Check(Rules.MatchTitle("知乎使用教程 - GitHub - Google Chrome", new[] { "zhihu.com" }) == null, "unrelated title");
                Check(Rules.MatchTitle("问题 - 知乎 - Microsoft Edge", new[] { "bilibili.com" }) == null, "disabled rule");
                Check(Rules.IsWeChatArticleUrl("https://mp.weixin.qq.com/s/abc123"), "WeChat article URL");
                Check(Rules.IsWeChatArticleUrl("https://mp.weixin.qq.com/s?__biz=abc&mid=123"), "legacy WeChat article URL");
                Check(!Rules.IsWeChatArticleUrl("https://mp.weixin.qq.com/cgi-bin/home"), "WeChat publisher dashboard ignored");
                Check(!Rules.IsWeChatArticleUrl("https://mp.weixin.qq.com.evil.test/s/abc"), "WeChat spoofed host ignored");
                Check(!Rules.IsWeChatArticleUrl("https://mp.weixin.qq.com/s"), "WeChat listing ignored");
                Check(!Rules.IsWeChatArticleUrl("file:///s/abc"), "local path ignored");
                Check(Rules.MatchBrowser("https://mp.weixin.qq.com/s/abc123", "知乎 - Google Chrome", new[] { "weixin.qq.com", "zhihu.com" }) == null,
                    "WeChat article excluded even with broad domain or title rule");
                Check(Rules.MatchBrowser("https://mp.weixin.qq.com/cgi-bin/home", "后台 - Google Chrome", new[] { "weixin.qq.com" }) != null,
                    "other WeChat pages can still follow explicit domain rules");
                Check(!Native.CloseTab(IntPtr.Zero), "no shortcut without matching foreground window");
                var s = new Settings();
                var restored = new JavaScriptSerializer().Deserialize<Settings>(new JavaScriptSerializer().Serialize(s));
                Check(restored.Domains.Length == 3 && !restored.CloseBrowserWindow, "settings roundtrip and safe default");
                var legacy = new JavaScriptSerializer().Deserialize<Settings>(
                    "{\"Domains\":[\"bilibili.com\"],\"Processes\":[\"douyin\"],\"BlockWeChatArticles\":true}");
                Check(legacy.Domains.Length == 1, "old WeChat setting is ignored");
                File.WriteAllText(output, "PASS: " + passed + " checks" + Environment.NewLine); return 0;
            }
            catch (Exception ex) { File.WriteAllText(output, ex.ToString()); return 1; }
        }
    }
}
