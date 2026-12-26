using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Icebound;

// End-to-end check on the real desktop. "shot <png>" only takes a picture of the desktop layer.
// "move <dir>" makes one temporary folder, moves only that folder, removes it again, and
// confirms that every other icon is exactly where it was.
static class DesktopTest
{
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string n, IntPtr bc, out IntPtr pidl, uint i, out uint o);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern void SHChangeNotify(int e, uint flags, string path, IntPtr b);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rectangle r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string s);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("shell32.dll")] static extern IntPtr ILFindLastID(IntPtr pidl);

    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFolderViewMove
    {
        void a1(); void a2(); void a3(); void a4(); void a5(); void a6(); void a7(); void a8(); void a9(); void b1(); void b2(); void b3(); void b4();
        void SelectAndPositionItems(uint n, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, [MarshalAs(UnmanagedType.LPArray)] DesktopIcons.POINT[] pts, uint flags);
    }

    static void Shot(string file)
    {
        using (var bmp = new Bitmap(GetSystemMetrics(78), GetSystemMetrics(79)))
        {
            using (var g = Graphics.FromImage(bmp)) { IntPtr dc = g.GetHdc(); PrintWindow(FindWindow("Progman", null), dc, 2); g.ReleaseHdc(dc); }
            bmp.Save(file, ImageFormat.Png);
        }
    }

    static string Key(IconInfo i) { return i.X + "," + i.Y; }

    [STAThread]
    static int Main(string[] a)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        if (a[0] == "shot") { Shot(a[1]); return 0; }
        if (a[0] == "explorer")
        {
            // Tells only Icebound that Explorer restarted, without restarting anything.
            IntPtr hub = FindWindow(null, "Icebound hub");
            if (hub == IntPtr.Zero) { Console.WriteLine("FAILED: Icebound is not running"); return 1; }
            PostMessage(hub, RegisterWindowMessage("TaskbarCreated"), IntPtr.Zero, IntPtr.Zero);
            return 0;
        }
        if (a[0] == "window")
        {
            IntPtr h = FindWindow(null, "Icebound"); Rectangle w; // Width/Height hold right/bottom here
            if (h == IntPtr.Zero || !GetWindowRect(h, out w)) { Console.WriteLine("FAILED: no settings window"); return 1; }
            using (var bmp = new Bitmap(w.Width - w.X, w.Height - w.Y))
            {
                using (var g = Graphics.FromImage(bmp)) { IntPtr dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc); }
                bmp.Save(a[1], ImageFormat.Png);
            }
            return 0;
        }
        string dir = a[1];
        var desk = new DesktopIcons();
        var before = desk.Read().Icons.Select(Key).OrderBy(x => x).ToList();
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "icebound-test-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        Directory.CreateDirectory(path);
        SHChangeNotify(8, 0x1005, path, IntPtr.Zero); // some PCs do not refresh the desktop by themselves
        try
        {
            IntPtr full; uint o;
            Marshal.ThrowExceptionForHR(SHParseDisplayName(path, IntPtr.Zero, out full, 0, out o));
            for (int i = 0; i < 30 && desk.Read().Icons.Count <= before.Count; i++) Thread.Sleep(100);
            if (desk.Read().Icons.Count != before.Count + 1) { Console.WriteLine("FAILED: the test folder never appeared"); return 1; }
            var view = (IFolderViewMove)typeof(DesktopIcons).GetField("view", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(desk);
            Action<int, int> move = (x, y) => view.SelectAndPositionItems(1, new[] { ILFindLastID(full) }, new[] { new DesktopIcons.POINT { X = x, Y = y } }, 0x80);
            move(700, 400); Thread.Sleep(4500); Shot(Path.Combine(dir, "1-placed.png")); Console.WriteLine("placed: " + string.Join(" ", desk.Read().Icons.Select(Key).Except(before)));
            move(1500, 800); Thread.Sleep(1600); Shot(Path.Combine(dir, "2-moving.png"));
            Thread.Sleep(7500); Shot(Path.Combine(dir, "3-moved.png")); Console.WriteLine("moved: " + string.Join(" ", desk.Read().Icons.Select(Key).Except(before)));
            Marshal.FreeCoTaskMem(full);
        }
        finally { Directory.Delete(path, false); SHChangeNotify(16, 0x1005, path, IntPtr.Zero); } // refuses if anything was put inside
        Thread.Sleep(1500);
        var after = desk.Read().Icons.Select(Key).OrderBy(x => x).ToList();
        bool same = before.SequenceEqual(after);
        Console.WriteLine("Other icons unchanged: " + same + " (" + before.Count + " -> " + after.Count + ")");
        return same ? 0 : 1;
    }
}
