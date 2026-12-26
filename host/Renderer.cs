using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Icebound
{
    /// <summary>One icon's grid cell, in pixels from the top-left of the main screen.</summary>
    public struct Cell { public int X, Y, W, H; public bool Folder; }

    /// <summary>All settings with their starting values. web\defaults.js holds the same list for the settings window.</summary>
    sealed class Settings
    {
        static readonly Dictionary<string, object> Defaults = new Dictionary<string, object> {
            { "theme", "white" }, { "customIce", false }, { "iceColor", "#2f86b5" },
            { "iceFor", "all" }, { "icePad", 10.0 }, { "roughness", .5 }, { "cracks", .5 }, { "frost", .5 }, { "growSeconds", 2.5 }, { "meltSeconds", 5.0 },
            { "snow", true }, { "snowAmount", .45 }, { "snowSize", .45 }, { "snowSpeed", .4 }, { "wind", .2 }, { "flakes", "mixed" }, { "blizzard", false },
            { "textOn", true }, { "text", "Let it snow" }, { "subText", "" }, { "clock", false }, { "date", false }, { "hour24", false },
            { "countdown", false }, { "countdownDate", DateTime.Now.Year + 1 + "-01-01" }, { "countdownName", "New Year" },
            { "textStyle", "carved" }, { "font", "Segoe UI" }, { "bold", true }, { "textSize", 170.0 }, { "textX", .5 }, { "textY", .45 },
            { "trail", true }, { "trailSize", 26.0 }, { "trailSeconds", 14.0 }, { "fps", 60.0 }, { "detail", 1.0 }, { "pauseCovered", true } };
        readonly Dictionary<string, object> v = new Dictionary<string, object>(Defaults);

        public Settings(Dictionary<string, object> saved)
        {
            if (saved == null) return;
            foreach (var p in saved)
            {
                object d;
                if (p.Value == null || !Defaults.TryGetValue(p.Key, out d)) continue;
                if (d is double) { if (p.Value is int || p.Value is double || p.Value is decimal) v[p.Key] = Convert.ToDouble(p.Value, CultureInfo.InvariantCulture); }
                else if (p.Value.GetType() == d.GetType()) v[p.Key] = p.Value;
            }
        }
        public float N(string k) { return (float)(double)v[k]; }
        public bool B(string k) { return (bool)v[k]; }
        public string S(string k) { return (string)v[k]; }
        public Dictionary<string, object> All { get { return v; } }
    }

    /// <summary>Draws the wallpaper on its own thread. The public methods may be called from any thread.</summary>
    sealed class Renderer : IDisposable
    {
        sealed class Slab { public float X, Y, W, H, G, Fresh, Wet, Seed; public bool Dying; }
        sealed class Theme { public float[] Lit, Shade, Deep, Light, Flake, Halo, Ink; public float HaloAmt, Aurora, Glint; }

        const int MaxIcons = 512;
        const double TimeLoop = 512 * Math.PI; // see step256 in shaders.hlsl
        readonly IntPtr window;
        readonly int w, h;
        readonly Action<Exception> failed;
        readonly object gate = new object();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly Thread thread;
        readonly Random random = new Random();

        // Shared with other threads, guarded by "gate"
        Settings nextSettings;
        List<Cell> nextIcons;
        bool paused, closing;
        float curX = -9999, curY = -9999, preX = -9999, preY = -9999, power;
        bool curOn, curMoved;

        // Render thread only
        Settings s = new Settings(null);
        List<Cell> icons = new List<Cell>();
        readonly Dictionary<long, Slab> slabs = new Dictionary<long, Slab>();
        readonly float[] iconData = new float[MaxIcons * 2 * 4], c = new float[13 * 4];
        Gpu gpu;
        Gpu.Texture noise, scene, field, trailA, trailB, aurora, iconTex, text;
        RectangleF textBox, textArea;
        List<Rectangle> iceAreas;
        string textKey = "";
        bool hasText, first = true, fieldDirty, sceneDirty, textDirty;
        double time, driftX, driftY, trailLeft, trailWait, quiet;
        int minute = -1;

        public volatile int Frames;
        public volatile bool IsPaused;
        public int IceCount { get { return slabs.Count; } }
        public string TextNow { get { return textKey; } }

        public Renderer(IntPtr window, int width, int height, Action<Exception> failed)
        {
            this.window = window; w = width; h = height; this.failed = failed;
            thread = new Thread(Run, 512 * 1024) { IsBackground = true, Name = "Wallpaper" };
        }
        public void Start() { thread.Start(); }

        // ------------------------------------------------------------ inputs
        public void SetSettings(Dictionary<string, object> saved) { lock (gate) nextSettings = new Settings(saved); }
        public void SetIcons(List<Cell> list) { lock (gate) nextIcons = list; }
        public void SetPaused(bool p) { lock (gate) paused = p; wake.Set(); }
        public void SetCursor(int x, int y, bool on)
        {
            lock (gate)
            {
                if (on && (x != curX || y != curY))
                {
                    if (!curOn) { preX = x; preY = y; }
                    curMoved = true;
                    if (curX > -9000) power = Math.Min(1, power + (float)Math.Sqrt((x - curX) * (x - curX) + (y - curY) * (y - curY)) / 260);
                }
                if (on) { curX = x; curY = y; }
                curOn = on;
            }
        }
        public void Dispose()
        {
            lock (gate) closing = true;
            wake.Set();
            if (thread.IsAlive) thread.Join(3000);
        }

        // ------------------------------------------------------------ main loop
        void Run()
        {
            for (int tries = 0; ; tries++)
            {
                try { Loop(); return; }
                catch (GpuLostException e)
                {
                    Program.Log(e.Message + ", starting again");
                    if (tries > 20) { failed(e); return; }
                    if (Frames > 0) tries = 0;
                }
                catch (Exception e) { failed(e); return; }
                finally { Free(); }
                if (wake.WaitOne(1500)) wake.Set(); // after a driver restart
                lock (gate) if (closing) return;
            }
        }

        void Loop()
        {
            gpu = new Gpu(window, w, h);
            gpu.LoadShaders();
            iconTex = gpu.CreateTexture(MaxIcons, 2, Gpu.RGBA32F, false);
            CreateScene();
            var clock = Stopwatch.StartNew();
            double last = 0;
            int hz = Native.RefreshRate();
            bool tidied = false;
            while (true)
            {
                bool rest;
                lock (gate) { if (closing) return; rest = paused; }
                IsPaused = rest;
                if (rest)
                {
                    // Nobody can see the wallpaper. After a few seconds, give back what is not needed until it shows again.
                    if (!wake.WaitOne(tidied ? Timeout.Infinite : 4000)) { Tidy(); tidied = true; }
                    last = 0;
                    continue;
                }
                double now = clock.Elapsed.TotalSeconds;
                float dt = last == 0 ? 0 : (float)Math.Min(now - last, .1);
                last = now;
                Render(dt);
                // Draw on every nth screen refresh, so frames are evenly spaced.
                int every = Math.Max(1, (int)Math.Round(hz / s.N("fps")));
                bool seen = gpu.Present(Math.Min(every, 4));
                Frames++;
                if (every > 4) Thread.Sleep((every - 4) * 1000 / hz);
                if (!seen) Thread.Sleep(100);
                // Tidy once after starting, and again when a busy spell is over.
                quiet += dt;
                if (quiet > 6 && !tidied) { Tidy(); tidied = true; }
                if (quiet < 6) tidied = false;
            }
        }

        /// <summary>Frees the pictures that are only needed while the snow or ice changes. They are made again when needed.</summary>
        void Tidy()
        {
            gpu.Release(ref noise);
            if (trailLeft <= 0) { gpu.Release(ref trailA); gpu.Release(ref trailB); }
            gpu.Trim();
            Native.TrimMemory();
        }

        void Free()
        {
            if (gpu == null) return;
            foreach (var free in new Action[] { () => gpu.Release(ref noise), () => gpu.Release(ref scene), () => gpu.Release(ref field), () => gpu.Release(ref trailA), () => gpu.Release(ref trailB),
                () => gpu.Release(ref aurora), () => gpu.Release(ref iconTex), () => gpu.Release(ref text) }) free();
            gpu.Dispose(); gpu = null;
        }

        void CreateScene()
        {
            gpu.Release(ref noise); gpu.Release(ref scene); gpu.Release(ref field);
            float k = s.N("detail");
            scene = gpu.CreateTexture((int)(w * k), (int)(h * k), Gpu.RGBA8, true);
            field = gpu.CreateTexture(w / 4, h / 4, Gpu.RGBA16F, true);
            fieldDirty = sceneDirty = textDirty = true;
        }

        void TakeInputs()
        {
            Settings ns; List<Cell> ni;
            lock (gate) { ns = nextSettings; ni = nextIcons; nextSettings = null; nextIcons = null; }
            if (ns != null)
            {
                Settings old = s; s = ns;
                if (s.N("detail") != old.N("detail")) CreateScene();
                textDirty = sceneDirty = fieldDirty = true;
                if (s.N("icePad") != old.N("icePad") || s.S("iceFor") != old.S("iceFor")) PlaceIcons(true);
                if (!s.B("trail")) trailLeft = 0;
            }
            if (ni != null) { icons = ni; PlaceIcons(false); }
        }

        void PlaceIcons(bool instant)
        {
            bool foldersOnly = s.S("iceFor") == "folders";
            float pad = s.N("icePad");
            var seen = new HashSet<long>();
            foreach (var i in icons.Where(i => i.Folder || !foldersOnly).Take(MaxIcons / 2))
            {
                long key = ((long)i.X << 32) ^ (uint)i.Y;
                seen.Add(key);
                Slab a;
                if (!slabs.TryGetValue(key, out a)) slabs[key] = a = new Slab { G = instant || first ? 1 : 0, Seed = (float)random.NextDouble() };
                else if (a.Dying) { a.Dying = false; a.Wet = 0; }
                a.X = i.X + i.W / 2f; a.Y = i.Y + i.H / 2f; a.W = i.W / 2f + pad; a.H = i.H / 2f + pad;
            }
            foreach (long key in slabs.Keys.Where(k => !seen.Contains(k)).ToList())
                if (instant) slabs.Remove(key); else slabs[key].Dying = true;
            if (icons.Count > 0) first = false;
            fieldDirty = true; iceAreas = null;
        }

        void UpdateIce(float dt)
        {
            bool busy = false; int n = 0; List<long> gone = null;
            foreach (var p in slabs)
            {
                Slab a = p.Value;
                if (a.Dying)
                {
                    busy = true;
                    if (a.G > 0) { a.G = Math.Max(0, a.G - dt / s.N("meltSeconds")); a.Wet = Math.Min(1, a.Wet + dt * 1.5f); }
                    else { a.Wet -= dt / 3; if (a.Wet <= 0) { (gone = gone ?? new List<long>()).Add(p.Key); continue; } }
                }
                else if (a.G < 1) { busy = true; a.Fresh = 1; a.G = Math.Min(1, a.G + dt / s.N("growSeconds")); }
                else if (a.Fresh > 0) { busy = true; a.Fresh = Math.Max(0, a.Fresh - dt / 2.5f); }
                if (n >= MaxIcons) continue;
                int o = n * 4, q = (MaxIcons + n) * 4;
                iconData[o] = a.X; iconData[o + 1] = a.Y; iconData[o + 2] = a.W; iconData[o + 3] = a.H;
                iconData[q] = a.Dying ? (float)Math.Pow(a.G, .7) : 1 - (float)Math.Pow(1 - a.G, 3);
                iconData[q + 1] = a.Fresh; iconData[q + 2] = a.Wet; iconData[q + 3] = a.Seed;
                n++;
            }
            if (gone != null) { foreach (long k in gone) slabs.Remove(k); iceAreas = null; }
            if (!busy && !fieldDirty) return;
            gpu.Upload(iconTex, iconData, MaxIcons * 16);
            c[51] = n;
            Pass("Field", field, iconTex);
            fieldDirty = false; sceneDirty = true;
        }

        void UpdateTrail(float dt)
        {
            float x, y, px, py; bool moved;
            lock (gate)
            {
                x = curX; y = curY; px = preX; py = preY; moved = curMoved;
                curMoved = false; preX = x; preY = y;
                c[48] = x; c[49] = y; c[50] = power;
                power *= (float)Math.Exp(-dt * 2.2);
            }
            bool stamp = moved && s.B("trail");
            float seconds = s.N("trailSeconds");
            if (stamp) trailLeft = seconds;
            if (trailLeft <= 0) return;
            trailLeft -= dt; trailWait += dt;
            // While the trail only fades, 20 updates a second are plenty.
            if (!stamp && trailWait <= .05 && trailLeft > 0) return;
            if (trailA == null) { trailA = gpu.CreateTexture(w / 4, h / 4, Gpu.R16F, true); trailB = gpu.CreateTexture(w / 4, h / 4, Gpu.R16F, true); }
            c[36] = px; c[37] = py; c[38] = x; c[39] = y;
            c[40] = s.N("trailSize"); c[41] = trailLeft <= 0 ? 1 : (float)(trailWait / seconds); c[42] = stamp ? 1 : 0;
            Pass("Trail", trailB, trailA);
            var t = trailA; trailA = trailB; trailB = t;
            trailWait = 0; sceneDirty = true;
        }

        void Pass(string shader, Gpu.Texture target, params Gpu.Texture[] inputs)
        {
            gpu.SetConstants(c);
            gpu.Begin(shader, target, Gpu.Blend.None, inputs);
            gpu.Draw(3);
        }

        void Render(float dt)
        {
            TakeInputs();
            time += dt;
            DateTime now = DateTime.Now;
            if (now.Minute != minute)
            {
                minute = now.Minute;
                if (Key(TextLines(now)) != textKey) textDirty = true;
                if (s.S("theme") == "auto") sceneDirty = true;
            }
            Theme th = ThemeNow(now);
            c[0] = w; c[1] = h; c[2] = (float)(time % TimeLoop); c[3] = 1;
            Put(4, th.Lit, s.N("roughness") * 30); Put(8, th.Shade, s.N("cracks") * 1.3f); Put(12, th.Deep, s.N("frost"));
            Put(20, th.Ink, 0); Put(24, th.Flake, th.Aurora); Put(28, th.Halo, th.HaloAmt); c[47] = th.Glint;
            if (textDirty) { DrawText(now); textDirty = false; sceneDirty = true; }
            Put(16, th.Light, !hasText ? 0 : s.S("textStyle") == "carved" ? 1 : s.S("textStyle") == "ice" ? 2 : 3);
            c[32] = textArea.X; c[33] = textArea.Y; c[34] = textArea.Width; c[35] = textArea.Height;
            UpdateIce(dt);
            UpdateTrail(dt);
            if (sceneDirty)
            {
                if (noise == null) { noise = gpu.CreateTexture(scene.W, scene.H, Gpu.RGBA16F, true); Pass("Bake", noise); }
                c[23] = trailLeft > 0 ? 1 : 0;
                Pass("Scene", scene, noise, field, trailA, text);
                sceneDirty = false; quiet = 0;
            }

            // Every frame: the finished picture as it is, then small moving parts on top.
            Snowfall(dt);
            if (th.Aurora > .001f)
            {
                if (aurora == null) aurora = gpu.CreateTexture(w / 4, h / 4, Gpu.RGBA8, true);
                Pass("Aurora", aurora);
                Pass("Comp", null, scene, aurora);
            }
            else { if (aurora != null) gpu.Release(ref aurora); Pass("Copy", null, scene); }
            gpu.Begin("Shine", null, Gpu.Blend.Add, scene);
            foreach (Rectangle r in IceAreas()) { gpu.Clip(r.Left, r.Top, r.Right, r.Bottom); gpu.Draw(3); }
            gpu.Begin("Spark", null, Gpu.Blend.Add, scene);
            gpu.Draw((int)((long)w * h / 8250) * 6);
            if (flakes > 0) { gpu.Begin("Flake", null, Gpu.Blend.Over); gpu.Draw(flakes * 6); }
        }

        int flakes;
        void Snowfall(float dt)
        {
            bool storm = s.B("blizzard");
            flakes = 0;
            if (!storm && !s.B("snow")) return;
            float wind = s.N("wind"), amount = s.N("snowAmount");
            double gust = 1 + .35 * Math.Sin(time * .31) * Math.Sin(time * .13 + 1);
            driftX += (storm ? (wind < 0 ? -1 : 1) * (520 + Math.Abs(wind) * 500) : wind * 360) * gust * dt;
            driftY += (30 + s.N("snowSpeed") * 260) * (storm ? 2.2 : 1) * dt;
            if (storm) amount = Math.Max(.85f, amount);
            flakes = (int)Math.Round(amount * amount * 4200.0 * w * h / (3440 * 1440)) + (amount > 0 ? 30 : 0);
            // Start over after a whole number of screens, so the numbers stay small and the motion stays smooth for weeks.
            c[44] = (float)(driftX % ((w + 160) * 256.0)); c[45] = (float)(driftY % ((h + 160) * 256.0)); c[46] = s.N("snowSize");
            c[43] = s.S("flakes") == "soft" ? 1 : s.S("flakes") == "crystal" ? 2 : 0;
        }

        /// <summary>Parts of the screen that hold ice, as rectangles that never overlap.</summary>
        List<Rectangle> IceAreas()
        {
            if (iceAreas != null) return iceAreas;
            const int C = 128, M = 36;
            int cols = (w + C - 1) / C, rows = (h + C - 1) / C;
            var on = new bool[cols, rows];
            var boxes = slabs.Values.Select(a => RectangleF.FromLTRB(a.X - a.W, a.Y - a.H, a.X + a.W, a.Y + a.H)).ToList();
            if (hasText && s.S("textStyle") == "ice") boxes.Add(textBox);
            foreach (var b in boxes)
                for (int y = Math.Max(0, (int)Math.Floor((b.Top - M) / C)); y <= Math.Min(rows - 1, (int)Math.Floor((b.Bottom + M) / C)); y++)
                    for (int x = Math.Max(0, (int)Math.Floor((b.Left - M) / C)); x <= Math.Min(cols - 1, (int)Math.Floor((b.Right + M) / C)); x++) on[x, y] = true;
            iceAreas = new List<Rectangle>();
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < cols; x++)
                {
                    if (!on[x, y]) continue;
                    int e = x;
                    while (e + 1 < cols && on[e + 1, y]) e++;
                    iceAreas.Add(Rectangle.FromLTRB(x * C, y * C, (e + 1) * C, (y + 1) * C));
                    x = e;
                }
            return iceAreas;
        }

        // ------------------------------------------------------------ colours
        static float[] Hex(string s) { int v = int.Parse(s.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture); return new[] { (v >> 16 & 255) / 255f, (v >> 8 & 255) / 255f, (v & 255) / 255f }; }
        static float[] Mix(float[] a, float[] b, float t) { return a.Select((v, i) => v + (b[i] - v) * t).ToArray(); }
        void Put(int at, float[] rgb, float last) { c[at] = rgb[0]; c[at + 1] = rgb[1]; c[at + 2] = rgb[2]; c[at + 3] = last; }

        static Theme Make(string lit, string shade, string deep, string light, string flake, string halo, float haloAmt, float aurora, float glint, string ink)
        {
            return new Theme { Lit = Hex(lit), Shade = Hex(shade), Deep = Hex(deep), Light = Hex(light), Flake = Hex(flake), Halo = Hex(halo), HaloAmt = haloAmt, Aurora = aurora, Glint = glint, Ink = Hex(ink) };
        }
        static readonly Dictionary<string, Theme> Themes = new Dictionary<string, Theme> {
            { "white", Make("#ffffff", "#cfdfec", "#22749f", "#b9e3f3", "#ffffff", "#7fa3bf", .5f, 0, .9f, "#2a4a60") },
            { "glacier", Make("#eef8fc", "#9fc5da", "#0e557f", "#93d3ea", "#ffffff", "#5c8dab", .45f, 0, 1, "#123f5c") },
            { "dusk", Make("#ffe9df", "#ad9ccb", "#3f4a92", "#dcc6ec", "#fff7f2", "#8674ae", .42f, 0, .9f, "#443a72") },
            { "night", Make("#3f5d85", "#101f38", "#0b2f52", "#5cb4d2", "#e6f1ff", "#0d1c33", .2f, 1, .8f, "#dcebff") } };

        Settings themeSettings; int themeMinute = -1; Theme themeNow;
        Theme ThemeNow(DateTime now)
        {
            if (themeSettings == s && themeMinute == now.Minute) return themeNow;
            themeSettings = s; themeMinute = now.Minute;
            Theme t;
            if (!Themes.TryGetValue(s.S("theme"), out t))
            {
                // Auto: white by day, dusk around sunrise and sunset, night after dark.
                float hour = now.Hour + now.Minute / 60f;
                float[] at = { 0, 6, 7.2f, 9, 16, 18, 20, 24 };
                string[] look = { "night", "night", "dusk", "white", "white", "dusk", "night", "night" };
                int i = 0;
                while (i < 6 && hour >= at[i + 1]) i++;
                Theme a = Themes[look[i]], b = Themes[look[i + 1]];
                float f = (hour - at[i]) / (at[i + 1] - at[i]);
                Func<float, float, float> m = (x, y) => x + (y - x) * f;
                t = new Theme { Lit = Mix(a.Lit, b.Lit, f), Shade = Mix(a.Shade, b.Shade, f), Deep = Mix(a.Deep, b.Deep, f), Light = Mix(a.Light, b.Light, f), Flake = Mix(a.Flake, b.Flake, f),
                    Halo = Mix(a.Halo, b.Halo, f), Ink = Mix(a.Ink, b.Ink, f), HaloAmt = m(a.HaloAmt, b.HaloAmt), Aurora = m(a.Aurora, b.Aurora), Glint = m(a.Glint, b.Glint) };
            }
            if (s.B("customIce"))
            {
                float[] ice;
                try { ice = Hex(s.S("iceColor")); } catch (FormatException) { ice = t.Deep; }
                // Keep the middle of the ice dark enough for Windows' white icon names.
                float lum = .3f * ice[0] + .59f * ice[1] + .11f * ice[2], dim = Math.Min(1, .42f / Math.Max(lum, .01f));
                t = new Theme { Lit = t.Lit, Shade = t.Shade, Deep = ice.Select(x => x * dim).ToArray(), Light = Mix(ice, new[] { 1f, 1f, 1f }, .68f), Flake = t.Flake, Halo = t.Halo, Ink = t.Ink, HaloAmt = t.HaloAmt, Aurora = t.Aurora, Glint = t.Glint };
            }
            return themeNow = t;
        }

        // ------------------------------------------------------------ text
        static string Key(List<KeyValuePair<string, float>> lines) { return string.Join("\n", lines.Select(l => l.Key)); }

        List<KeyValuePair<string, float>> TextLines(DateTime now)
        {
            var l = new List<KeyValuePair<string, float>>();
            Action<string, float> add = (t, r) => l.Add(new KeyValuePair<string, float>(t, r));
            if (!s.B("textOn")) return l;
            CultureInfo ci = CultureInfo.CurrentUICulture;
            string main = s.S("text").Trim(), sub = s.S("subText").Trim();
            if (s.B("clock")) add(s.B("hour24") ? now.ToString("HH:mm", CultureInfo.InvariantCulture) : now.ToString("h:mm tt", ci.DateTimeFormat.AMDesignator == "" ? CultureInfo.InvariantCulture : ci), 1);
            if (s.B("date")) add(now.ToString("dddd, " + ci.DateTimeFormat.MonthDayPattern, ci), .36f);
            if (main != "") add(main, s.B("clock") ? .55f : 1);
            DateTime day;
            if (s.B("countdown") && DateTime.TryParseExact(s.S("countdownDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                int days = (day - now.Date).Days;
                string name = s.S("countdownName").Trim();
                if (name == "") name = "the big day";
                if (days >= 0) add(days > 0 ? days + " day" + (days == 1 ? "" : "s") + " until " + name : name + " is today", l.Count > 0 ? .36f : .6f);
            }
            if (sub != "") add(sub, .32f);
            return l;
        }

        static FontFamily Family(string name)
        {
            try { return new FontFamily(name); } catch (ArgumentException) { return new FontFamily("Segoe UI"); }
        }

        void DrawText(DateTime now)
        {
            var lines = TextLines(now);
            textKey = Key(lines);
            hasText = lines.Count > 0;
            iceAreas = null;
            gpu.Release(ref text);
            if (!hasText) return;
            float k = s.N("detail"), size = s.N("textSize");
            using (var family = Family(s.S("font")))
            using (var format = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center })
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                FontStyle style = s.B("bold") ? FontStyle.Bold : FontStyle.Regular;
                if (!family.IsStyleAvailable(style)) style = new[] { FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic }.First(family.IsStyleAvailable);
                float ascent = family.GetCellAscent(style) / (float)family.GetEmHeight(style);
                float widest = 0;
                using (var tiny = new Bitmap(1, 1))
                using (var g = Graphics.FromImage(tiny))
                {
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    foreach (var l in lines) using (var f = new Font(family, size * l.Value, style, GraphicsUnit.Pixel)) widest = Math.Max(widest, g.MeasureString(l.Key, f, PointF.Empty, format).Width);
                }
                // Shrink long text so it always fits on the screen.
                if (widest > w * .94f) { size *= w * .94f / widest; widest = w * .94f; }
                const float lead = 1.16f;
                float total = lines.Sum(l => l.Value) * size * lead;
                float cx = Math.Min(Math.Max(s.N("textX") * w, widest / 2 + 12), w - widest / 2 - 12);
                float top = Math.Min(Math.Max(s.N("textY") * h - total / 2, 8), Math.Max(8, h - total - 8));
                textBox = new RectangleF(cx - widest / 2, top, widest, total);

                // Only the part of the screen with text is drawn. The margin leaves room for the soft edge and overhanging letters.
                float m = 14 + size * .12f;
                textArea = new RectangleF((float)Math.Floor(textBox.X - m), (float)Math.Floor(top - m), (float)Math.Ceiling(widest + 2 * m), (float)Math.Ceiling(total + 2 * m));
                int bw = (int)Math.Ceiling(textArea.Width * k), bh = (int)Math.Ceiling(textArea.Height * k);
                byte[] rg;
                using (var bmp = new Bitmap(bw, bh, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.ScaleTransform(bw / textArea.Width, bh / textArea.Height);
                        g.TranslateTransform(-textArea.X, -textArea.Y);
                        float y = top;
                        foreach (var l in lines)
                        {
                            float lh = l.Value * size * lead, z = l.Value * size;
                            using (var path = new GraphicsPath(FillMode.Winding))
                            {
                                path.AddString(l.Key, family, (int)style, z, new PointF(cx, y + lh / 2 + (.28f - ascent) * z), format);
                                g.FillPath(Brushes.White, path);
                            }
                            y += lh;
                        }
                    }
                    rg = SoftAndSharp(bmp, Math.Min(3.2f, size / 40) * k);
                }
                text = gpu.CreateTexture(bw, bh, Gpu.RG8, false, rg, bw * 2);
            }
        }

        /// <summary>Two values per pixel: a blurred copy of the text, then the text itself.</summary>
        static byte[] SoftAndSharp(Bitmap bmp, float sigma)
        {
            int bw = bmp.Width, bh = bmp.Height;
            var sharp = new byte[bw * bh];
            var d = bmp.LockBits(new Rectangle(0, 0, bw, bh), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            var row = new byte[d.Stride];
            for (int y = 0; y < bh; y++) { Marshal.Copy(d.Scan0 + y * d.Stride, row, 0, row.Length); for (int x = 0; x < bw; x++) sharp[y * bw + x] = row[x * 3]; }
            bmp.UnlockBits(d);
            sigma = Math.Max(sigma, .3f);
            int r = (int)Math.Ceiling(sigma * 3);
            var kernel = Enumerable.Range(-r, 2 * r + 1).Select(i => (float)Math.Exp(-i * i / (2 * sigma * sigma))).ToArray();
            float sum = kernel.Sum();
            for (int i = 0; i < kernel.Length; i++) kernel[i] /= sum;
            var half = new byte[bw * bh]; var o = new byte[bw * bh * 2];
            for (int y = r; y < bh - r; y++)
                for (int x = r; x < bw - r; x++) { float v = .5f; for (int i = -r, p = y * bw + x - r; i <= r; i++, p++) v += sharp[p] * kernel[i + r]; half[y * bw + x] = (byte)v; }
            for (int y = r; y < bh - r; y++)
                for (int x = r; x < bw - r; x++) { float v = .5f; for (int i = -r, p = (y - r) * bw + x; i <= r; i++, p += bw) v += half[p] * kernel[i + r]; o[(y * bw + x) * 2] = (byte)v; }
            for (int i = 0; i < sharp.Length; i++) o[i * 2 + 1] = sharp[i];
            return o;
        }
    }
}
