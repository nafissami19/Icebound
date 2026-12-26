using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Icebound Setup")]
[assembly: AssemblyProduct("Icebound")]
[assembly: AssemblyVersion("1.2.1.0")]

// One file that installs and uninstalls Icebound for the current user. No administrator rights needed.
//   IceboundSetup.exe                              the installer window
//   IceboundSetup.exe /quiet [/desktop] [/startup] [/run]
//   Uninstall.exe --uninstall [/quiet [/deletesettings]]
namespace IceboundSetup
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Func<string, bool> has = a => args.Contains(a, StringComparer.OrdinalIgnoreCase);
            bool quiet = has("/quiet");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                if (has("--uninstall"))
                {
                    // A program cannot delete itself while it runs, so carry on from a temporary copy.
                    if (Setup.RunningFromInstallFolder) { Setup.ContinueFromTemp(args); return 0; }
                    try
                    {
                        if (!quiet) { Application.Run(new SetupForm(true)); return 0; }
                        Setup.Uninstall(has("/deletesettings"));
                        return 0;
                    }
                    finally { Setup.RemoveTempCopy(); }
                }
                if (quiet)
                {
                    Setup.CopyFiles();
                    Setup.Register(has("/desktop"), has("/startup"));
                    if (has("/run")) Setup.StartApp(false);
                    return 0;
                }
                Application.Run(new SetupForm(false));
                return 0;
            }
            catch (Exception e)
            {
                if (quiet) return 1;
                MessageBox.Show(e.Message, "Icebound Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
    }

    static class Setup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Icebound";
        const string TempPrefix = "IceboundUninstall-";
        static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static readonly string Target = Path.Combine(Local, @"Programs\Icebound");
        static readonly string Data = Path.Combine(Local, "Icebound");
        static readonly string Exe = Path.Combine(Target, "Icebound.exe");
        static readonly string Uninstaller = Path.Combine(Target, "Uninstall.exe");
        static readonly string StartMenuLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Icebound.lnk");
        static readonly string DesktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Icebound.lnk");
        static readonly string Self = Application.ExecutablePath;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern void SHChangeNotify(int e, uint flags, string path, IntPtr b);

        public static bool Installed { get { return File.Exists(Exe); } }
        public static bool HasDesktopLink { get { return File.Exists(DesktopLink); } }
        public static bool StartsWithWindows { get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("Icebound") != null; } }
        public static string Version { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }
        public static bool RunningFromInstallFolder { get { return Self.StartsWith(Target + "\\", StringComparison.OrdinalIgnoreCase); } }

        /// <summary>The settings window uses Microsoft Edge WebView2, which comes with Windows 11 and most Windows 10 PCs.</summary>
        public static bool HasWebView2
        {
            get
            {
                const string id = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
                foreach (string key in new[] { @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\" + id, @"HKEY_LOCAL_MACHINE\SOFTWARE\" + id, @"HKEY_CURRENT_USER\Software\" + id })
                {
                    var v = Registry.GetValue(key, "pv", null) as string;
                    if (!string.IsNullOrEmpty(v) && v != "0.0.0.0") return true;
                }
                return false;
            }
        }

        static void CloseApp()
        {
            var running = Process.GetProcessesByName("Icebound");
            if (running.Length == 0) return;
            EventWaitHandle exit;
            if (EventWaitHandle.TryOpenExisting(@"Local\Icebound.Exit", out exit)) using (exit) exit.Set();
            var clock = Stopwatch.StartNew();
            foreach (var p in running)
                using (p)
                    if (!p.WaitForExit((int)Math.Max(1, 15000 - clock.ElapsedMilliseconds)))
                        throw new IOException("Icebound is still running. Right-click its snowflake icon near the clock, choose Exit, then try again.");
        }

        /// <summary>Helper processes can hold files for a moment after the app closes, so try a few times.</summary>
        static void Retry(Action action)
        {
            for (int i = 0; ; i++)
            {
                try { action(); return; }
                catch (Exception e)
                {
                    if (i == 12 || !(e is IOException || e is UnauthorizedAccessException)) throw;
                    Thread.Sleep(400);
                }
            }
        }

        static void DeleteFolder(string dir) { Retry(() => { if (Directory.Exists(dir)) Directory.Delete(dir, true); }); }

        /// <summary>Unpacks next to the old version and swaps at the end, so a failed update leaves the old one working.</summary>
        public static void CopyFiles()
        {
            string fresh = Target + ".new", old = Target + ".old";
            DeleteFolder(fresh);
            Directory.CreateDirectory(fresh);
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
            using (var zip = new ZipArchive(s, ZipArchiveMode.Read)) zip.ExtractToDirectory(fresh);
            File.Copy(Self, Path.Combine(fresh, "Uninstall.exe"));
            CloseApp();
            DeleteFolder(old);
            if (Directory.Exists(Target)) Retry(() => Directory.Move(Target, old));
            try { Retry(() => Directory.Move(fresh, Target)); }
            catch { if (Directory.Exists(old) && !Directory.Exists(Target)) Directory.Move(old, Target); throw; }
            try { DeleteFolder(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        public static void Register(bool desktop, bool startup)
        {
            Link(StartMenuLink);
            if (desktop) Link(DesktopLink); else RemoveLink(DesktopLink);
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (startup) k.SetValue("Icebound", "\"" + Exe + "\" --quiet"); else k.DeleteValue("Icebound", false);
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "Icebound");
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", "Icebound");
                k.SetValue("DisplayIcon", Exe);
                k.SetValue("InstallLocation", Target);
                k.SetValue("UninstallString", "\"" + Uninstaller + "\" --uninstall");
                k.SetValue("QuietUninstallString", "\"" + Uninstaller + "\" --uninstall /quiet");
                k.SetValue("EstimatedSize", (int)(new DirectoryInfo(Target).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        public static void Uninstall(bool deleteSettings)
        {
            CloseApp();
            RemoveLink(StartMenuLink);
            RemoveLink(DesktopLink);
            DeleteFolder(Target);
            if (deleteSettings) DeleteFolder(Data);
            else DeleteFolder(Path.Combine(Data, "browser")); // cache only
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) k.DeleteValue("Icebound", false);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        }

        public static void StartApp(bool showSettings) { Process.Start(new ProcessStartInfo(Exe, showSettings ? "" : "--quiet") { WorkingDirectory = Target, UseShellExecute = false }); }

        static void Link(string file)
        {
            Type type = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(type);
            object link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { file });
            Action<string, string> set = (n, v) => link.GetType().InvokeMember(n, BindingFlags.SetProperty, null, link, new object[] { v });
            set("TargetPath", Exe); set("WorkingDirectory", Target); set("Description", "Live snow wallpaper");
            link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            SHChangeNotify(2, 0x1005, file, IntPtr.Zero);
        }

        static void RemoveLink(string file)
        {
            if (!File.Exists(file)) return;
            File.Delete(file);
            SHChangeNotify(4, 0x1005, file, IntPtr.Zero);
        }

        public static void ContinueFromTemp(string[] args)
        {
            string dir = Path.Combine(Path.GetTempPath(), TempPrefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string copy = Path.Combine(dir, "Uninstall.exe");
            File.Copy(Self, copy);
            Process.Start(new ProcessStartInfo(copy, string.Join(" ", args)) { WorkingDirectory = dir, UseShellExecute = false }).Dispose();
        }

        /// <summary>Removes the temporary copy a moment after this program has closed.</summary>
        public static void RemoveTempCopy()
        {
            string dir = Path.GetDirectoryName(Self);
            if (!Path.GetFileName(dir).StartsWith(TempPrefix, StringComparison.Ordinal)) return;
            Process.Start(new ProcessStartInfo("cmd.exe", "/d /c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"" + dir + "\"")
            { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
        }
    }

    sealed class SetupForm : Form
    {
        static readonly Color Ink = Color.FromArgb(23, 56, 75), Soft = Color.FromArgb(75, 105, 122), Ice = Color.FromArgb(31, 111, 154);
        readonly float k;
        readonly bool removing;
        readonly Label title, text;
        readonly CheckBox first, second;
        readonly Button go, close;
        readonly ProgressBar bar;
        readonly Image banner;
        bool done, busy;

        int S(int v) { return (int)Math.Round(v * k); }

        public SetupForm(bool uninstall)
        {
            removing = uninstall;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
            Text = uninstall ? "Uninstall Icebound" : "Icebound Setup";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(S(560), S(430));
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White; ForeColor = Ink;
            Font = new Font("Segoe UI", 10f);
            DoubleBuffered = true;
            banner = Image.FromStream(Assembly.GetExecutingAssembly().GetManifestResourceStream("banner.png"));

            title = new Label { Location = new Point(S(28), S(218)), Size = new Size(S(504), S(32)), Font = new Font("Segoe UI Semibold", 14f) };
            text = new Label { Location = new Point(S(29), S(252)), Size = new Size(S(504), S(46)), ForeColor = Soft };
            first = Box(302); second = Box(332);
            bar = new ProgressBar { Location = new Point(S(30), S(314)), Size = new Size(S(500), S(8)), Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 25, Visible = false };
            go = Button_(396, true); close = Button_(260, false);
            Controls.AddRange(new Control[] { title, text, first, second, bar, go, close });
            AcceptButton = go; CancelButton = close;
            go.Click += async (s, e) => { if (done) Finish(); else await Work(); };
            close.Click += (s, e) => Close();
            close.Text = "Cancel";

            if (uninstall)
            {
                title.Text = "Remove Icebound?";
                text.Text = "This removes the app and its shortcuts. Your own Windows wallpaper comes back, and your files and folders are not touched.";
                first.Text = "Also delete my Icebound settings";
                second.Visible = false;
                go.Text = "Uninstall";
            }
            else
            {
                bool update = Setup.Installed;
                title.Text = update ? "Update Icebound" : "Install Icebound";
                text.Text = update ? "Icebound is already on this PC. This installs version " + Setup.Version + " over it and keeps your settings."
                    : "A live snow wallpaper with ice under your folders. It installs just for you and needs no administrator password.";
                first.Text = "Put a shortcut on the desktop"; first.Checked = !update || Setup.HasDesktopLink;
                second.Text = "Start Icebound when Windows starts"; second.Checked = Setup.StartsWithWindows;
                go.Text = update ? "Update" : "Install";
            }
            ActiveControl = go;
        }

        CheckBox Box(int y) { return new CheckBox { Location = new Point(S(31), S(y)), Size = new Size(S(500), S(28)), FlatStyle = FlatStyle.System }; }

        Button Button_(int x, bool main)
        {
            var b = new Button { Location = new Point(S(x), S(378)), Size = new Size(S(main ? 136 : 124), S(34)), FlatStyle = FlatStyle.Flat,
                BackColor = main ? Ice : Color.White, ForeColor = main ? Color.White : Ink, UseVisualStyleBackColor = false };
            b.FlatAppearance.BorderColor = main ? Ice : Color.FromArgb(185, 207, 219);
            b.FlatAppearance.MouseOverBackColor = main ? Color.FromArgb(24, 92, 129) : Color.FromArgb(234, 243, 248);
            return b;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            e.Graphics.DrawImage(banner, 0, 0, ClientSize.Width, S(200));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; // finish the copy first
            base.OnFormClosing(e);
        }

        async Task Work()
        {
            string oldTitle = title.Text, oldText = text.Text;
            bool a = first.Checked, b = second.Checked;
            SetBusy(true);
            title.Text = removing ? "Removing Icebound..." : "Installing Icebound...";
            text.Text = "This takes a few seconds.";
            Exception error = null;
            try
            {
                if (removing) await Task.Run(() => Setup.Uninstall(a));
                else { await Task.Run(() => Setup.CopyFiles()); Setup.Register(a, b); }
            }
            catch (Exception e) { error = e; }
            SetBusy(false);
            if (error != null)
            {
                title.Text = oldTitle; text.Text = oldText;
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            done = true;
            first.Visible = second.Visible = false;
            if (removing)
            {
                title.Text = "Icebound is removed";
                text.Text = "Your Windows wallpaper is back.";
                go.Text = "Close"; close.Visible = false;
            }
            else if (!Setup.HasWebView2)
            {
                title.Text = "One more thing is needed";
                text.Text = "Icebound is installed, but its settings window needs Microsoft's free WebView2 Runtime, which is missing on this PC. Get it from Microsoft, then open Icebound.";
                go.Text = "Get WebView2"; close.Text = "Close";
            }
            else
            {
                title.Text = "Icebound is installed";
                text.Text = "Click the snowflake near the clock to change the settings. To remove Icebound, use Settings > Apps > Installed apps.";
                go.Text = "Open Icebound"; close.Text = "Close";
            }
            go.Focus();
        }

        void SetBusy(bool on)
        {
            busy = on;
            bar.Visible = on;
            go.Enabled = close.Enabled = !on;
            first.Visible = !on; second.Visible = !on && !removing;
        }

        void Finish()
        {
            if (!removing)
            {
                if (Setup.HasWebView2) Setup.StartApp(true);
                else Process.Start("https://developer.microsoft.com/microsoft-edge/webview2/#download-section");
            }
            Close();
        }
    }
}
