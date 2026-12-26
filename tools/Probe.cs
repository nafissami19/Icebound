using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Icebound;

// Read-only diagnostic: prints icon positions (no names) and the desktop window tree.
static class Probe
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("user32.dll")] static extern IntPtr FindWindow(string c, string t);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    struct RECT { public int L, T, R, B; }

    static string Name(IntPtr h) { var s = new StringBuilder(200); GetClassName(h, s, 200); return s.ToString(); }
    static void Dump(IntPtr h, int depth)
    {
        RECT r; GetWindowRect(h, out r);
        Console.WriteLine(new string(' ', depth * 2) + Name(h) + " vis=" + IsWindowVisible(h) + " ex=0x" + GetWindowLong(h, -20).ToString("X") + " [" + r.L + "," + r.T + "," + r.R + "," + r.B + "]");
        for (IntPtr c = GetWindow(h, 5); c != IntPtr.Zero; c = GetWindow(c, 2)) Dump(c, depth + 1);
    }

    [STAThread]
    static void Main()
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        Dump(FindWindow("Progman", null), 0);
        EnumWindows((h, l) => { if (Name(h) == "WorkerW" && GetWindow(h, 5) != IntPtr.Zero) Dump(h, 0); return true; }, IntPtr.Zero);
        var d = new DesktopIcons();
        var sw = Stopwatch.StartNew();
        var s = d.Read();
        Console.WriteLine("icons=" + s.Icons.Count + " spacing=" + s.SpacingX + "x" + s.SpacingY + " iconSize=" + s.IconSize + " autoArrange=" + s.AutoArrange + " first=" + sw.ElapsedMilliseconds + "ms");
        sw.Restart(); d.Read(); Console.WriteLine("second read=" + sw.ElapsedMilliseconds + "ms");
        foreach (var i in s.Icons) Console.Write("(" + i.X + "," + i.Y + (i.Folder ? ",F" : "") + ") ");
        Console.WriteLine();
    }
}
