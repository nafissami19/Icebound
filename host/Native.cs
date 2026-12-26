using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace Icebound
{
    static class Native
    {
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string s);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr after, string c, string t);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetParent(IntPtr h, IntPtr p);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint f);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(PT p);
        [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref PT p);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h, IntPtr r, IntPtr rgn, uint flags);
        [DllImport("user32.dll")] static extern uint GetDpiForSystem();
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT v, int size);

        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int i);
        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr p, IntPtr min, IntPtr max);

        /// <summary>How many times a second the main screen refreshes.</summary>
        public static int RefreshRate()
        {
            IntPtr dc = GetDC(IntPtr.Zero);
            int hz = GetDeviceCaps(dc, 116);
            ReleaseDC(IntPtr.Zero, dc);
            return hz < 20 ? 60 : hz;
        }

        /// <summary>Cleans up and hands memory that was only needed for starting back to Windows.</summary>
        public static void TrimMemory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            SetProcessWorkingSetSize(new IntPtr(-1), new IntPtr(-1), new IntPtr(-1));
        }

        const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        const uint NOSIZE = 1, NOMOVE = 2, NOACTIVATE = 0x10;

        [ThreadStatic] static StringBuilder name; // reused, because this runs for every window twice a second
        static string Class(IntPtr h) { name = name ?? new StringBuilder(64); name.Length = 0; GetClassName(h, name, 64); return name.ToString(); }
        public static int DesktopDpi() { return (int)GetDpiForSystem(); }

        static IntPtr IconLayer(out IntPtr owner)
        {
            IntPtr progman = FindWindow("Progman", null);
            IntPtr view = progman == IntPtr.Zero ? progman : FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            IntPtr top = progman;
            if (view == IntPtr.Zero)
                EnumWindows((h, l) =>
                {
                    IntPtr v = FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (v == IntPtr.Zero) return true;
                    view = v; top = h; return false;
                }, IntPtr.Zero);
            owner = top;
            return view;
        }

        public static bool IconsVisible()
        {
            IntPtr owner, view = IconLayer(out owner);
            if (view == IntPtr.Zero) throw new InvalidOperationException("Desktop is not ready");
            IntPtr list = FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
            return list != IntPtr.Zero && IsWindowVisible(list);
        }

        /// <summary>Makes the window a child of the desktop, directly beneath the icons.</summary>
        public static bool PutBehindIcons(IntPtr window, Rectangle bounds)
        {
            IntPtr progman = FindWindow("Progman", null), ignored;
            if (progman == IntPtr.Zero) return false;
            // Asks Explorer to create the layer behind the icons. Harmless if it already exists.
            SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 0, 1000, out ignored);
            IntPtr owner, view = IconLayer(out owner);
            if (view == IntPtr.Zero) return false;

            // Windows 11 24H2 and later keep the icons inside Progman. Older versions use a separate WorkerW.
            bool modern = owner == progman && (GetWindowLong(progman, GWL_EXSTYLE) & 0x200000) != 0;
            IntPtr parent = modern ? progman : owner == progman ? progman : FindWindowEx(IntPtr.Zero, owner, "WorkerW", null);
            if (parent == IntPtr.Zero) return false;

            if (GetAncestor(window, 1) != parent)
            {
                int style = GetWindowLong(window, GWL_STYLE);
                SetWindowLong(window, GWL_STYLE, (style & ~unchecked((int)0x80000000)) | 0x40000000); // popup -> child
                if (SetParent(window, parent) == IntPtr.Zero && Marshal.GetLastWin32Error() != 0)
                {
                    Program.Log("SetParent failed: " + Marshal.GetLastWin32Error());
                    return false;
                }
            }
            var p = new PT { X = bounds.X, Y = bounds.Y };
            ScreenToClient(parent, ref p);
            SetWindowPos(window, parent == owner ? view : IntPtr.Zero, p.X, p.Y, bounds.Width, bounds.Height, NOACTIVATE);
            IntPtr worker = parent == progman ? FindWindowEx(progman, IntPtr.Zero, "WorkerW", null) : IntPtr.Zero;
            if (worker != IntPtr.Zero) SetWindowPos(worker, window, 0, 0, 0, 0, NOSIZE | NOMOVE | NOACTIVATE);
            return true;
        }

        public static bool IsDesktopAt(Point p)
        {
            string c = Class(GetAncestor(WindowFromPoint(new PT { X = p.X, Y = p.Y }), 2));
            return c == "Progman" || c == "WorkerW";
        }

        /// <summary>True when ordinary windows together hide the whole desktop, so nobody can see the wallpaper.</summary>
        public static bool DesktopCovered(Rectangle area)
        {
            const int Cols = 48, Rows = 24;
            var hidden = new bool[Cols * Rows];
            int left = Cols * Rows;
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                int ex = GetWindowLong(h, GWL_EXSTYLE), cloaked;
                // Skip see-through overlays and tool windows.
                if ((ex & (0x20 | 0x80 | 0x80000 | 0x08000000)) != 0) return true;
                if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                string c = Class(h);
                if (c == "Progman" || c == "WorkerW") return true;
                RECT r; // the visible frame, without the invisible resize border
                if (DwmGetWindowAttribute(h, 9, out r, 16) != 0 && !GetWindowRect(h, out r)) return true;
                // The desktop is split into a grid. A cell is hidden when its centre lies inside a window.
                int c0 = Math.Max(0, (int)Math.Ceiling((r.L - area.Left) * Cols / (double)area.Width - .5));
                int c1 = Math.Min(Cols - 1, (int)Math.Floor((r.R - area.Left) * Cols / (double)area.Width - .5));
                int r0 = Math.Max(0, (int)Math.Ceiling((r.T - area.Top) * Rows / (double)area.Height - .5));
                int r1 = Math.Min(Rows - 1, (int)Math.Floor((r.B - area.Top) * Rows / (double)area.Height - .5));
                for (int y = r0; y <= r1; y++)
                    for (int x = c0; x <= c1; x++)
                        if (!hidden[y * Cols + x]) { hidden[y * Cols + x] = true; left--; }
                return left > 0;
            }, IntPtr.Zero);
            return left == 0;
        }

        public static void RepaintDesktop()
        {
            IntPtr progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero) RedrawWindow(progman, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0080 | 0x0100);
        }
    }
}
