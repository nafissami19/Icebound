using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Icebound")]
[assembly: System.Reflection.AssemblyProduct("Icebound")]
[assembly: System.Reflection.AssemblyVersion("1.2.1.0")]

namespace Icebound
{
    static class Program
    {
        public static readonly string Data = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Icebound");

        [STAThread]
        static int Main(string[] args)
        {
            bool first;
            using (var mutex = new Mutex(true, @"Local\Icebound.Running", out first))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Icebound.Show"))
            using (var exit = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Icebound.Exit"))
            {
                if (args.Contains("--exit")) { if (!first) exit.Set(); return 0; }
                if (!first) { show.Set(); return 0; }

                Directory.CreateDirectory(Data);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => Log("Error: " + e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log("Fatal: " + e.ExceptionObject);
                using (var app = new App(args, show, exit)) Application.Run(app);
                GC.KeepAlive(mutex);
                return 0;
            }
        }

        public static void Log(string text)
        {
            try
            {
                string f = Path.Combine(Data, "log.txt");
                if (File.Exists(f) && new FileInfo(f).Length > 200000) File.Delete(f);
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + text + Environment.NewLine);
            }
            catch (IOException) { }
        }
    }

    /// <summary>Owns the tray icon, the wallpaper window, the settings window and the shared settings.</summary>
    sealed class App : ApplicationContext
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        readonly string settingsFile = Path.Combine(Program.Data, "settings.json");
        readonly NotifyIcon tray;
        readonly MenuItem pauseItem;
        readonly Hub hub;
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 16 };
        readonly System.Windows.Forms.Timer rebuild = new System.Windows.Forms.Timer { Interval = 1500 };
        readonly Thread iconThread;
        readonly Icon icon;
        volatile bool closing;
        Task<CoreWebView2Environment> environment;
        Dictionary<string, object> settings = new Dictionary<string, object>();
        WallpaperForm wallpaper;
        SettingsForm settingsForm;
        List<Cell> icons = new List<Cell>();
        bool useBrowser;         // true when Direct3D does not work here: draw the wallpaper in a browser view instead
        readonly bool testing;   // writes status.json for tools\apptest.mjs
        bool userPaused, locked, covered, sentPause, cursorOn;
        Point lastCursor;
        int ticks;

        public App(string[] args, EventWaitHandle show, EventWaitHandle exit)
        {
            useBrowser = args.Contains("--browser");
            testing = args.Contains("--test");
            icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            LoadSettings();
            try { RepairStartup(); } catch (Exception e) { Program.Log("Startup entry: " + e.Message); }
            hub = new Hub();
            hub.ExplorerRestarted += () => { Program.Log("Explorer restarted"); rebuild.Stop(); rebuild.Start(); };
            var ignore = hub.Handle;

            pauseItem = new MenuItem("Pause", (s, e) => { userPaused = !userPaused; pauseItem.Checked = userPaused; UpdatePause(); });
            tray = new NotifyIcon
            {
                Icon = icon, Text = "Icebound", Visible = true,
                ContextMenu = new ContextMenu(new[] { new MenuItem("Settings", (s, e) => ShowSettings()) { DefaultItem = true }, pauseItem,
                    new MenuItem("-"), new MenuItem("Exit", (s, e) => Quit()) })
            };
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };

            rebuild.Tick += (s, e) => { rebuild.Stop(); CreateWallpaper(); };
            tick.Tick += (s, e) => Tick();
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            SystemEvents.SessionSwitch += OnSession;
            ThreadPool.RegisterWaitForSingleObject(show, (s, t) => Post(ShowSettings), null, -1, false);
            ThreadPool.RegisterWaitForSingleObject(exit, (s, t) => Post(Quit), null, -1, false);

            CreateWallpaper();
            tick.Start();
            iconThread = new Thread(WatchIcons) { IsBackground = true, Name = "Icon watcher" };
            iconThread.SetApartmentState(ApartmentState.STA);
            iconThread.Start();
            if (!args.Contains("--quiet")) ShowSettings();
        }

        void Post(Action a) { if (!closing && hub.IsHandleCreated) hub.BeginInvoke(a); }

        // ------------------------------------------------------------ settings
        void LoadSettings()
        {
            try { if (File.Exists(settingsFile)) settings = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(settingsFile)) ?? settings; }
            catch (Exception e) { Program.Log("Settings could not be read, using defaults: " + e.Message); }
        }

        void SaveSettings()
        {
            string temp = settingsFile + ".new";
            File.WriteAllText(temp, json.Serialize(settings));
            if (File.Exists(settingsFile)) File.Replace(temp, settingsFile, null); else File.Move(temp, settingsFile);
        }

        bool Setting(string name, bool fallback)
        {
            object v;
            return settings.TryGetValue(name, out v) && v is bool ? (bool)v : fallback;
        }

        static string StartupCommand { get { return "\"" + Application.ExecutablePath + "\" --quiet"; } }
        static bool StartsWithWindows
        {
            // True for any copy of Icebound, so the switch never shows "off" while another copy starts with Windows.
            get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("Icebound") != null; }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (value) k.SetValue("Icebound", StartupCommand); else k.DeleteValue("Icebound", false);
            }
        }

        /// <summary>If the app folder was moved, point "Start with Windows" at the new place.</summary>
        static void RepairStartup()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                string v = k == null ? null : k.GetValue("Icebound") as string;
                if (v == null || v == StartupCommand) return;
                string[] parts = v.Split('"');
                string old = parts.Length > 1 ? parts[1] : v;
                if (!File.Exists(old)) { k.SetValue("Icebound", StartupCommand); Program.Log("Startup entry moved to this folder"); }
            }
        }

        // ------------------------------------------------------------ windows
        public Task<CoreWebView2Environment> Environment_()
        {
            if (environment == null || environment.IsFaulted)
                environment = CoreWebView2Environment.CreateAsync(null, Path.Combine(Program.Data, "browser"), new CoreWebView2EnvironmentOptions(
                    "--disable-features=CalculateNativeWinOcclusion --disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows"));
            return environment;
        }

        void CreateWallpaper()
        {
            if (closing) return;
            if (wallpaper != null) wallpaper.Dispose();
            wallpaper = new WallpaperForm(this);
            sentPause = false;
            if (!wallpaper.Attach()) { Program.Log("Desktop not ready, trying again"); rebuild.Start(); return; }
            if (useBrowser) { wallpaper.Load_("wallpaper.html"); return; }
            var form = wallpaper;
            form.Draw(error => Post(() =>
            {
                Program.Log("Direct drawing failed, using the browser instead: " + error.Message);
                useBrowser = true;
                if (form == wallpaper) CreateWallpaper();
            }));
            wallpaper.SetSettings(settings);
            wallpaper.SetIcons(icons);
            UpdatePause();
            Program.Log("Wallpaper ready");
        }

        /// <summary>The shared browser process is gone, so nothing can be drawn. Start again with a new one.</summary>
        public void BrowserLost()
        {
            Post(() =>
            {
                environment = null;
                if (settingsForm != null) settingsForm.Close();
                if (useBrowser) { rebuild.Stop(); rebuild.Start(); }
            });
        }

        void ShowSettings()
        {
            if (settingsForm == null || settingsForm.IsDisposed)
            {
                settingsForm = new SettingsForm(this) { Icon = icon };
                settingsForm.FormClosed += (s, e) => { settingsForm.Dispose(); settingsForm = null;
                    // The browser is only needed for this window. Without any view it closes by itself.
                    if (!useBrowser) environment = null;
                    var later = new System.Windows.Forms.Timer { Interval = 2500 };
                    later.Tick += (t, u) => { later.Dispose(); if (settingsForm == null) Native.TrimMemory(); };
                    later.Start();
                };
                settingsForm.Show();
                settingsForm.Load_("settings.html");
            }
            if (settingsForm.WindowState == FormWindowState.Minimized) settingsForm.WindowState = FormWindowState.Normal;
            settingsForm.Activate();
        }

        public void OnMessage(WebForm from, string raw)
        {
            var m = json.Deserialize<Dictionary<string, object>>(raw);
            object type;
            if (m == null || !m.TryGetValue("type", out type)) return;
            switch (type as string)
            {
                case "ready":
                    if (from == wallpaper)
                    {
                        wallpaper.SetSettings(settings);
                        wallpaper.SetIcons(icons);
                        sentPause = false; UpdatePause();
                        Program.Log("Wallpaper ready");
                    }
                    else
                    {
                        Rectangle b = Screen.PrimaryScreen.Bounds;
                        string[] fonts;
                        using (var f = new InstalledFontCollection()) fonts = f.Families.Select(x => x.Name).ToArray();
                        from.Send(json.Serialize(new { type = "init", settings, width = b.Width, height = b.Height, startup = StartsWithWindows, fonts }));
                        from.SendIcons(icons);
                    }
                    break;
                case "save":
                    var next = m["settings"] as Dictionary<string, object>;
                    if (next == null) break;
                    settings = next;
                    if (wallpaper != null) wallpaper.SetSettings(settings);
                    try { SaveSettings(); } catch (Exception e) { Program.Log("Settings could not be saved: " + e.Message); }
                    break;
                case "startup":
                    try { StartsWithWindows = m["value"] is bool && (bool)m["value"]; } catch (Exception e) { Program.Log("Startup: " + e.Message); }
                    from.Send("{\"type\":\"startup\",\"value\":" + (StartsWithWindows ? "true" : "false") + "}");
                    break;
                case "stats":
                    if (from == wallpaper) wallpaper.BrowserFrames = Convert.ToInt32(m["frames"]);
                    break;
                case "error": Program.Log("Page error: " + m["message"]); break;
            }
        }

        // ------------------------------------------------------------ desktop state
        void Tick()
        {
            // Never ask a lost window for its handle: that would quietly create a new, unattached window.
            bool lost = wallpaper == null || wallpaper.IsDisposed || !wallpaper.IsHandleCreated;
            if (++ticks % 30 == 0)
            {
                if (lost || !Native.IsWindow(wallpaper.Handle)) { if (!rebuild.Enabled && !closing) { Program.Log("Wallpaper window lost, rebuilding"); rebuild.Start(); } return; }
                covered = Setting("pauseCovered", true) && Native.DesktopCovered(Screen.PrimaryScreen.WorkingArea);
                UpdatePause();
                if (testing) WriteStatus();
            }
            if (lost || sentPause) return;
            Point p = Cursor.Position;
            if (p == lastCursor) return;
            lastCursor = p;
            Rectangle b = Screen.PrimaryScreen.Bounds;
            bool on = b.Contains(p) && Native.IsDesktopAt(p);
            if (!on && !cursorOn) return;
            cursorOn = on;
            wallpaper.SetCursor(p.X - b.X, p.Y - b.Y, on);
        }

        void WriteStatus()
        {
            var r = wallpaper.Renderer;
            if (r == null) return;
            try
            {
                File.WriteAllText(Path.Combine(Program.Data, "status.json"), json.Serialize(new { frames = r.Frames, paused = r.IsPaused, ice = r.IceCount, text = r.TextNow, icons, settings = new Settings(settings).All }));
            }
            catch (IOException) { }
        }

        void UpdatePause()
        {
            bool pause = userPaused || locked || covered;
            if (pause == sentPause || wallpaper == null) return;
            if (wallpaper.SetPaused(pause)) sentPause = pause;
        }

        void OnDisplayChanged(object s, EventArgs e) { Post(() => { rebuild.Stop(); rebuild.Start(); }); }
        void OnSession(object s, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock) Post(() => { locked = true; UpdatePause(); });
            if (e.Reason == SessionSwitchReason.SessionUnlock) Post(() => { locked = false; UpdatePause(); });
        }

        /// <summary>Runs on its own thread so a slow Explorer can never freeze the app.</summary>
        void WatchIcons()
        {
            var desktop = new DesktopIcons();
            List<Cell> last = null;
            int failures = 0, rounds = 0;
            while (!closing)
            {
                // Left alone, .NET lets tens of megabytes of leftovers pile up first. This takes about a millisecond.
                if (++rounds % 80 == 0) GC.Collect();
                try
                {
                    var now = new List<Cell>();
                    if (Native.IconsVisible())
                    {
                        var snap = desktop.Read();
                        Rectangle v = SystemInformation.VirtualScreen, b = Screen.PrimaryScreen.Bounds;
                        int size = IconSize(snap.IconSize);
                        foreach (var i in snap.Icons)
                        {
                            // The shell reports where the picture starts; the ice covers the whole grid cell.
                            int x = i.X - (snap.SpacingX - size) / 2 + v.X - b.X, y = i.Y - 2 + v.Y - b.Y;
                            if (x + snap.SpacingX < 0 || y + snap.SpacingY < 0 || x > b.Width || y > b.Height) continue;
                            now.Add(new Cell { X = x, Y = y, W = snap.SpacingX, H = snap.SpacingY, Folder = i.Folder });
                        }
                    }
                    if (last == null || !now.SequenceEqual(last))
                    {
                        last = now;
                        Post(() =>
                        {
                            icons = now;
                            if (wallpaper != null) wallpaper.SetIcons(now);
                            if (settingsForm != null) settingsForm.SendIcons(now);
                        });
                    }
                    failures = 0;
                    Thread.Sleep(250);
                }
                catch (Exception e)
                {
                    if (failures++ == 0) Program.Log("Icons: " + e.Message);
                    desktop.Reset();
                    Thread.Sleep(1500);
                }
            }
        }

        static int IconSize(int live)
        {
            int logical = 48;
            if (live >= 16 && live <= 256) logical = live;
            else using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Bags\1\Desktop"))
                if (k != null && k.GetValue("IconSize") is int) logical = (int)k.GetValue("IconSize");
            return logical * Native.DesktopDpi() / 96;
        }

        void Quit()
        {
            if (closing) return;
            closing = true;
            tick.Stop(); rebuild.Stop();
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            SystemEvents.SessionSwitch -= OnSession;
            tray.Visible = false;
            if (settingsForm != null) settingsForm.Close();
            if (wallpaper != null) { Program.Log("Closing after " + wallpaper.Frames + " frames"); wallpaper.Dispose(); }
            Native.RepaintDesktop();
            tray.Dispose();
            ExitThread();
        }
    }

    /// <summary>Hidden window: runs work on the UI thread and hears when Explorer restarts.</summary>
    sealed class Hub : Control
    {
        public event Action ExplorerRestarted;
        readonly uint taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
        public Hub() { Text = "Icebound hub"; }
        // Top-level on purpose: message-only windows do not get broadcasts.
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.Style = unchecked((int)0x80000000); p.ExStyle = 0x80; p.Parent = IntPtr.Zero; return p; } }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == taskbarCreated && ExplorerRestarted != null) ExplorerRestarted();
            base.WndProc(ref m);
        }
    }

    class WebForm : Form
    {
        const string Origin = "https://icebound.example/";
        protected readonly App App;
        WebView2 view; // created only when a page is shown

        public WebForm(App app) { App = app; BackColor = Color.FromArgb(238, 244, 248); }

        public async void Load_(string page)
        {
            try
            {
                view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
                Controls.Add(view);
                await view.EnsureCoreWebView2Async(await App.Environment_());
                var core = view.CoreWebView2;
                var s = core.Settings;
                s.AreDefaultContextMenusEnabled = s.AreDevToolsEnabled = s.IsStatusBarEnabled = s.IsZoomControlEnabled = s.AreBrowserAcceleratorKeysEnabled = false;
                core.SetVirtualHostNameToFolderMapping("icebound.example", Path.Combine(Application.StartupPath, "web"), CoreWebView2HostResourceAccessKind.DenyCors);
                core.NavigationStarting += (o, e) => { if (!e.Uri.StartsWith(Origin, StringComparison.Ordinal)) e.Cancel = true; };
                core.NewWindowRequested += (o, e) => e.Handled = true;
                core.WebMessageReceived += (o, e) => { if (e.Source.StartsWith(Origin, StringComparison.Ordinal)) App.OnMessage(this, e.WebMessageAsJson); };
                core.ProcessFailed += (o, e) =>
                {
                    Program.Log("Browser process: " + e.ProcessFailedKind);
                    if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) core.Reload();
                    else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) App.BrowserLost();
                };
                core.Navigate(Origin + page);
            }
            catch (ObjectDisposedException) { }
            catch (WebView2RuntimeNotFoundException)
            {
                MessageBox.Show("Icebound needs the Microsoft Edge WebView2 Runtime, which is missing on this PC.", "Icebound");
            }
            catch (Exception e) { Program.Log(page + ": " + e); }
        }

        public bool Send(string message)
        {
            if (IsDisposed || view == null || view.CoreWebView2 == null) return false;
            try { view.CoreWebView2.PostWebMessageAsJson(message); return true; }
            catch (InvalidOperationException) { return false; } // the page is gone, for example after Explorer restarted
            catch (COMException) { return false; }
        }

        public void SendIcons(List<Cell> icons)
        {
            Send("{\"type\":\"icons\",\"icons\":[" + string.Join(",", icons.Select(i => "{\"x\":" + i.X + ",\"y\":" + i.Y + ",\"w\":" + i.W + ",\"h\":" + i.H + ",\"folder\":" + (i.Folder ? "true" : "false") + "}")) + "]}");
        }
    }

    sealed class SettingsForm : WebForm
    {
        public SettingsForm(App app) : base(app)
        {
            Text = "Icebound";
            AutoScaleMode = AutoScaleMode.Dpi;
            Rectangle a = Screen.PrimaryScreen.WorkingArea;
            float k = Native.DesktopDpi() / 96f;
            ClientSize = new Size((int)Math.Min(1180 * k, a.Width * .95f), (int)Math.Min(820 * k, a.Height * .9f));
            MinimumSize = new Size((int)(560 * k), (int)(480 * k));
            StartPosition = FormStartPosition.CenterScreen;
        }
    }

    /// <summary>The window that sits between the Windows wallpaper and the desktop icons.</summary>
    sealed class WallpaperForm : WebForm
    {
        public Renderer Renderer { get; private set; }
        public int BrowserFrames;
        public int Frames { get { return Renderer != null ? Renderer.Frames : BrowserFrames; } }

        public void Draw(Action<Exception> failed)
        {
            Renderer = new Renderer(Handle, Width, Height, failed);
            Renderer.Start();
        }

        // Each of these goes to the direct drawing, or to the page when the browser is used.
        public void SetSettings(Dictionary<string, object> s)
        {
            if (Renderer != null) Renderer.SetSettings(s);
            else Send("{\"type\":\"settings\",\"settings\":" + new JavaScriptSerializer().Serialize(s) + "}");
        }
        public void SetIcons(List<Cell> icons) { if (Renderer != null) Renderer.SetIcons(icons); else SendIcons(icons); }
        public void SetCursor(int x, int y, bool on)
        {
            if (Renderer != null) Renderer.SetCursor(x, y, on);
            else Send("{\"type\":\"cursor\",\"x\":" + x + ",\"y\":" + y + ",\"on\":" + (on ? "true" : "false") + "}");
        }
        public bool SetPaused(bool p)
        {
            if (Renderer != null) { Renderer.SetPaused(p); return true; }
            return Send("{\"type\":\"pause\",\"value\":" + (p ? "true" : "false") + "}");
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && Renderer != null) Renderer.Dispose(); // stop drawing before the window goes
            base.Dispose(disposing);
        }
        protected override void OnPaintBackground(PaintEventArgs e) { if (Renderer == null) base.OnPaintBackground(e); }

        public WallpaperForm(App app) : base(app)
        {
            Text = "Icebound wallpaper";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = Screen.PrimaryScreen.Bounds;
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        // Tool window, never takes focus, layered (needed under the Windows 11 24H2+ desktop).
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x80 | 0x08000000 | 0x80000; return p; } }

        public bool Attach()
        {
            Rectangle b = Screen.PrimaryScreen.Bounds;
            Native.SetLayeredWindowAttributes(Handle, 0, 255, 2);
            if (!Native.PutBehindIcons(Handle, b)) return false;
            Visible = true;
            return Native.PutBehindIcons(Handle, b);
        }
    }
}
