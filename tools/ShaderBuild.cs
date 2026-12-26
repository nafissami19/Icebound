using System;
using System.IO;
using System.Runtime.InteropServices;

// Used by build.ps1: compiles host\shaders.hlsl into one file that is stored inside Icebound.exe.
// Doing it here means the running app never has to load the shader compiler.
static class ShaderBuild
{
    [DllImport("d3dcompiler_47.dll")]
    static extern int D3DCompile(byte[] src, IntPtr size, [MarshalAs(UnmanagedType.LPStr)] string name, IntPtr defines, IntPtr include,
        [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags, uint flags2, out IntPtr code, out IntPtr errors);
    delegate IntPtr Get(IntPtr blob);

    static byte[] Bytes(IntPtr blob)
    {
        if (blob == IntPtr.Zero) return new byte[0];
        Func<int, IntPtr> call = slot => ((Get)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(blob), slot * IntPtr.Size), typeof(Get)))(blob);
        var b = new byte[call(4).ToInt64()];
        Marshal.Copy(call(3), b, 0, b.Length);
        Marshal.Release(blob);
        return b;
    }

    static int Main(string[] a)
    {
        byte[] src = File.ReadAllBytes(a[0]);
        string[] names = { "Bake", "Field", "Trail", "Scene", "Aurora", "Copy", "Comp", "Shine", "Spark", "Flake" };
        using (var w = new BinaryWriter(File.Create(a[1])))
        {
            w.Write(names.Length);
            foreach (string n in names)
            {
                w.Write(n);
                foreach (string part in new[] { "VS", "PS" })
                {
                    string entry = part == "VS" && n != "Spark" && n != "Flake" ? "QuadVS" : n + part;
                    IntPtr code, errors;
                    int hr = D3DCompile(src, new IntPtr(src.Length), a[0], IntPtr.Zero, IntPtr.Zero, entry, part.ToLower() + "_4_0", 1 << 15, 0, out code, out errors);
                    string text = System.Text.Encoding.ASCII.GetString(Bytes(errors)).Trim('\0', '\n');
                    if (text != "") Console.WriteLine(text);
                    if (hr < 0) return 1;
                    byte[] b = Bytes(code);
                    w.Write(b.Length); w.Write(b);
                }
            }
        }
        return 0;
    }
}
