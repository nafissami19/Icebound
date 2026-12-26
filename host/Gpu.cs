using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Icebound
{
    /// <summary>The graphics driver restarted or the card changed. Everything must be created again.</summary>
    sealed class GpuLostException : Exception { public GpuLostException(int hr) : base("Graphics device lost: 0x" + hr.ToString("X8")) { } }

    /// <summary>
    /// The small part of Direct3D 11 the wallpaper needs, called directly so no extra library is loaded.
    /// Use from one thread only. The numbers in Call(...) are method positions from the Windows SDK headers.
    /// </summary>
    sealed class Gpu : IDisposable
    {
        public const uint RGBA8 = 28, BGRA8 = 87, RGBA16F = 10, RGBA32F = 2, RG8 = 49, R16F = 54;
        public enum Blend { None, Add, Over }

        public sealed class Texture
        {
            public IntPtr Tex, View, Target;
            public int W, H;
        }
        sealed class Shader { public IntPtr Vs, Ps; }

        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr software, uint flags, IntPtr levels, uint n, uint sdk, out IntPtr device, out int level, out IntPtr context);
        [DllImport("dcomp.dll")]
        static extern int DCompositionCreateDevice(IntPtr dxgiDevice, ref Guid iid, out IntPtr device);

        [StructLayout(LayoutKind.Sequential)] struct Data { public IntPtr P; public uint Pitch, Slice; }
        [StructLayout(LayoutKind.Sequential)] struct Viewport { public float X, Y, W, H, Near, Far; }

        delegate int DOut(IntPtr o, out IntPtr r);
        delegate int DInt(IntPtr o, uint a);
        delegate int DGuidOut(IntPtr o, ref Guid iid, out IntPtr r);
        delegate int DGetBuffer(IntPtr o, uint i, ref Guid iid, out IntPtr r);
        delegate int DDescOut(IntPtr o, uint[] desc, out IntPtr r);
        delegate int DDescDataOut(IntPtr o, uint[] desc, IntPtr data, out IntPtr r);
        delegate int DViewOut(IntPtr o, IntPtr res, IntPtr desc, out IntPtr r);
        delegate int DShaderOut(IntPtr o, byte[] code, IntPtr size, IntPtr link, out IntPtr r);
        delegate int DSwapOut(IntPtr o, IntPtr device, uint[] desc, IntPtr output, out IntPtr r);
        delegate int DTargetOut(IntPtr o, IntPtr hwnd, int topmost, out IntPtr r);
        delegate int DPtr(IntPtr o, IntPtr a);
        delegate int DNone(IntPtr o);
        delegate int DPresent(IntPtr o, uint sync, uint flags);
        delegate void VList(IntPtr o, uint start, uint n, IntPtr[] list);
        delegate void VShader(IntPtr o, IntPtr shader, IntPtr classes, uint n);
        delegate void VDraw(IntPtr o, uint n, uint start);
        delegate void VUint(IntPtr o, uint a);
        delegate void VPtr(IntPtr o, IntPtr a);
        delegate void VTargets(IntPtr o, uint n, IntPtr[] views, IntPtr depth);
        delegate void VBlend(IntPtr o, IntPtr state, float[] factor, uint mask);
        delegate void VViewports(IntPtr o, uint n, ref Viewport v);
        delegate void VScissors(IntPtr o, uint n, int[] r);
        delegate void VUpdate(IntPtr o, IntPtr res, uint sub, IntPtr box, float[] data, uint pitch, uint slice);
        delegate void VClear(IntPtr o, IntPtr view, float[] colour);
        delegate void VNone(IntPtr o);

        readonly Dictionary<string, Shader> shaders = new Dictionary<string, Shader>();
        readonly IntPtr[] blends = new IntPtr[3], one = new IntPtr[1], noViews = new IntPtr[8];
        readonly IntPtr[] bound = new IntPtr[8];
        IntPtr device, context, dxgi, swap, comp, compTarget, visual, constants, raster, sampler;
        Texture back;
        int constantFloats;

        VList setViews, setVsViews, setConstants, setVsConstants;
        VShader setPs, setVs;
        VDraw draw;
        VTargets setTargets;
        VBlend setBlend;
        VViewports setViewports;
        VScissors setScissors;
        VUpdate update;
        DPresent present;

        static T Call<T>(IntPtr o, int slot) where T : class
        {
            IntPtr table = Marshal.ReadIntPtr(o);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table, slot * IntPtr.Size), typeof(T));
        }

        static void Ok(int hr, string what)
        {
            if (hr >= 0) return;
            if (IsLost(hr)) throw new GpuLostException(hr);
            throw new InvalidOperationException(what + " failed: 0x" + hr.ToString("X8"));
        }
        static bool IsLost(int hr) { uint u = unchecked((uint)hr); return u == 0x887A0005 || u == 0x887A0006 || u == 0x887A0007 || u == 0x887A0020; }

        static IntPtr Query(IntPtr o, string iid)
        {
            var g = new Guid(iid); IntPtr r;
            Ok(Marshal.QueryInterface(o, ref g, out r), "QueryInterface");
            return r;
        }
        static void Free(ref IntPtr o) { if (o != IntPtr.Zero) Marshal.Release(o); o = IntPtr.Zero; }

        public Gpu(IntPtr window, int width, int height)
        {
            try { Create(window, width, height); } catch { Dispose(); throw; }
        }

        void Create(IntPtr window, int width, int height)
        {
            int level;
            // One thread, and no helper threads inside the driver: a wallpaper needs little speed, and each thread costs memory.
            Ok(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20 | 0x1 | 0x8, IntPtr.Zero, 0, 7, out device, out level, out context), "D3D11CreateDevice");
            if (level < 0xA000) throw new InvalidOperationException("This graphics card is too old");
            dxgi = Query(device, "77DB970F-6276-48BA-BA28-070143B4392C"); // IDXGIDevice1
            Call<DInt>(dxgi, 12)(dxgi, 1); // SetMaximumFrameLatency

            IntPtr adapter, factory;
            Ok(Call<DOut>(dxgi, 7)(dxgi, out adapter), "GetAdapter");
            var iid = new Guid("50C83A1C-E072-4C48-87B0-3630FA36A6D0"); // IDXGIFactory2
            int hr = Call<DGuidOut>(adapter, 6)(adapter, ref iid, out factory);
            Free(ref adapter);
            Ok(hr, "GetParent");
            // Two buffers, shown through DirectComposition: the Windows 11 24H2+ desktop does not show ordinary window drawing.
            hr = Call<DSwapOut>(factory, 24)(factory, device, new uint[] { (uint)width, (uint)height, BGRA8, 0, 1, 0, 0x20, 2, 0, 3, 3, 0 }, IntPtr.Zero, out swap);
            Free(ref factory);
            Ok(hr, "CreateSwapChainForComposition");
            present = Call<DPresent>(swap, 8);

            iid = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3"); // IDCompositionDevice
            Ok(DCompositionCreateDevice(dxgi, ref iid, out comp), "DCompositionCreateDevice");
            Ok(Call<DTargetOut>(comp, 6)(comp, window, 1, out compTarget), "CreateTargetForHwnd");
            Ok(Call<DOut>(comp, 7)(comp, out visual), "CreateVisual");
            Ok(Call<DPtr>(visual, 15)(visual, swap), "SetContent");
            Ok(Call<DPtr>(compTarget, 3)(compTarget, visual), "SetRoot");
            Ok(Call<DNone>(comp, 3)(comp), "Commit");

            back = new Texture { W = width, H = height };
            iid = new Guid("6F15AAF2-D208-4E89-9AB4-489535D34F9C"); // ID3D11Texture2D
            Ok(Call<DGetBuffer>(swap, 9)(swap, 0, ref iid, out back.Tex), "GetBuffer");
            Ok(Call<DViewOut>(device, 9)(device, back.Tex, IntPtr.Zero, out back.Target), "CreateRenderTargetView");

            foreach (Blend b in new[] { Blend.Add, Blend.Over })
            {
                var d = new uint[66];
                uint dst = b == Blend.Add ? 2u : 6u; // ONE or INV_SRC_ALPHA
                for (int i = 0; i < 8; i++) new uint[] { 1, 2, dst, 1, 2, dst, 1, 15 }.CopyTo(d, 2 + i * 8);
                Ok(Call<DDescOut>(device, 20)(device, d, out blends[(int)b]), "CreateBlendState");
            }
            Ok(Call<DDescOut>(device, 22)(device, new uint[] { 3, 1, 0, 0, 0, 0, 1, 1, 0, 0 }, out raster), "CreateRasterizerState");
            Ok(Call<DDescOut>(device, 23)(device, new uint[] { 0x15, 3, 3, 3, 0, 1, 1, 0, 0, 0, 0, 0, 0x7F7FFFFF }, out sampler), "CreateSamplerState");

            setConstants = Call<VList>(context, 16); setVsConstants = Call<VList>(context, 7);
            setViews = Call<VList>(context, 8); setVsViews = Call<VList>(context, 25);
            setPs = Call<VShader>(context, 9); setVs = Call<VShader>(context, 11);
            draw = Call<VDraw>(context, 13); setTargets = Call<VTargets>(context, 33); setBlend = Call<VBlend>(context, 35);
            setViewports = Call<VViewports>(context, 44); setScissors = Call<VScissors>(context, 45); update = Call<VUpdate>(context, 48);
            Call<VUint>(context, 24)(context, 4); // triangle list
            Call<VPtr>(context, 43)(context, raster);
            one[0] = sampler;
            Call<VList>(context, 10)(context, 0, 1, one); Call<VList>(context, 26)(context, 0, 1, one);
        }

        /// <summary>Loads the shaders that build.ps1 compiled: name, vertex code, pixel code, repeated.</summary>
        public void LoadShaders()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("shaders.bin"))
            using (var r = new BinaryReader(s))
                for (int n = r.ReadInt32(); n > 0; n--)
                {
                    var sh = new Shader();
                    string name = r.ReadString();
                    shaders[name] = sh;
                    byte[] code = r.ReadBytes(r.ReadInt32());
                    Ok(Call<DShaderOut>(device, 12)(device, code, new IntPtr(code.Length), IntPtr.Zero, out sh.Vs), "CreateVertexShader");
                    code = r.ReadBytes(r.ReadInt32());
                    Ok(Call<DShaderOut>(device, 15)(device, code, new IntPtr(code.Length), IntPtr.Zero, out sh.Ps), "CreatePixelShader");
                }
        }

        public Texture CreateTexture(int w, int h, uint format, bool target, byte[] pixels = null, int pitch = 0)
        {
            var t = new Texture { W = Math.Max(1, w), H = Math.Max(1, h) };
            var pin = pixels == null ? default(GCHandle) : GCHandle.Alloc(pixels, GCHandleType.Pinned);
            IntPtr data = IntPtr.Zero;
            try
            {
                if (pixels != null)
                {
                    data = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Data)));
                    Marshal.StructureToPtr(new Data { P = pin.AddrOfPinnedObject(), Pitch = (uint)pitch }, data, false);
                }
                Ok(Call<DDescDataOut>(device, 5)(device, new uint[] { (uint)t.W, (uint)t.H, 1, 1, format, 1, 0, 0, target ? 0x28u : 8u, 0, 0 }, data, out t.Tex), "CreateTexture2D");
                Ok(Call<DViewOut>(device, 7)(device, t.Tex, IntPtr.Zero, out t.View), "CreateShaderResourceView");
                if (target) Ok(Call<DViewOut>(device, 9)(device, t.Tex, IntPtr.Zero, out t.Target), "CreateRenderTargetView");
                if (target) Call<VClear>(context, 50)(context, t.Target, new float[4]);
                return t;
            }
            catch { Release(ref t); throw; }
            finally { if (data != IntPtr.Zero) Marshal.FreeHGlobal(data); if (pixels != null) pin.Free(); }
        }

        public void Release(ref Texture t)
        {
            if (t == null) return;
            if (setViews != null) Unbind();
            Free(ref t.View); Free(ref t.Target); Free(ref t.Tex);
            t = null;
        }

        void Unbind() { setViews(context, 0, 8, noViews); setVsViews(context, 0, 8, noViews); Array.Clear(bound, 0, 8); }

        public void Upload(Texture t, float[] data, int pitch) { update(context, t.Tex, 0, IntPtr.Zero, data, (uint)pitch, 0); }

        public void SetConstants(float[] c)
        {
            if (constants == IntPtr.Zero)
            {
                constantFloats = c.Length;
                Ok(Call<DDescDataOut>(device, 3)(device, new uint[] { (uint)c.Length * 4, 0, 4, 0, 0, 0 }, IntPtr.Zero, out constants), "CreateBuffer");
                one[0] = constants;
                setConstants(context, 0, 1, one); setVsConstants(context, 0, 1, one);
            }
            if (c.Length != constantFloats) throw new ArgumentException("constants");
            update(context, constants, 0, IntPtr.Zero, c, 0, 0);
        }

        /// <summary>Selects where to draw (null = the screen), with what, and which pictures the shader reads.</summary>
        public void Begin(string shader, Texture target, Blend blend, params Texture[] inputs)
        {
            Unbind();
            target = target ?? back;
            one[0] = target.Target;
            setTargets(context, 1, one, IntPtr.Zero);
            var v = new Viewport { W = target.W, H = target.H, Far = 1 };
            setViewports(context, 1, ref v);
            Clip(0, 0, target.W, target.H);
            setBlend(context, blends[(int)blend], null, 0xFFFFFFFF);
            var s = shaders[shader];
            setVs(context, s.Vs, IntPtr.Zero, 0); setPs(context, s.Ps, IntPtr.Zero, 0);
            for (int i = 0; i < inputs.Length; i++) bound[i] = inputs[i] == null ? IntPtr.Zero : inputs[i].View;
            setViews(context, 0, 8, bound); setVsViews(context, 0, 8, bound);
        }

        readonly int[] area = new int[4];
        public void Clip(int left, int top, int right, int bottom) { area[0] = left; area[1] = top; area[2] = right; area[3] = bottom; setScissors(context, 1, area); }
        public void Draw(int vertices) { draw(context, (uint)vertices, 0); }

        /// <summary>Shows the frame on every nth screen refresh. False when nobody can see it.</summary>
        public bool Present(int every)
        {
            int hr = present(swap, (uint)every, 0);
            Ok(hr, "Present");
            return hr != 0x087A0001; // DXGI_STATUS_OCCLUDED
        }

        /// <summary>Gives memory the driver keeps for later back to Windows.</summary>
        public void Trim()
        {
            Call<VNone>(context, 111)(context); // Flush
            var iid = new Guid("6007896C-3244-4AFD-BF18-A6D3BEDA5023"); // IDXGIDevice3
            IntPtr d3;
            if (Marshal.QueryInterface(device, ref iid, out d3) < 0) return;
            Call<VNone>(d3, 17)(d3);
            Marshal.Release(d3);
        }

        public void Dispose()
        {
            if (context != IntPtr.Zero) Call<VNone>(context, 110)(context); // ClearState
            foreach (var s in shaders.Values) { Free(ref s.Vs); Free(ref s.Ps); }
            shaders.Clear();
            setViews = null;
            Release(ref back);
            for (int i = 0; i < blends.Length; i++) Free(ref blends[i]);
            Free(ref constants); Free(ref raster); Free(ref sampler);
            Free(ref visual); Free(ref compTarget); Free(ref comp); Free(ref swap); Free(ref dxgi);
            if (context != IntPtr.Zero) Call<VNone>(context, 111)(context);
            Free(ref context); Free(ref device);
        }
    }
}
