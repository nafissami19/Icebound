using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Icebound
{
    /// <summary>One desktop icon, in physical screen pixels.</summary>
    public struct IconInfo
    {
        public int X, Y;
        public bool Folder;
    }

    public sealed class IconSnapshot
    {
        public List<IconInfo> Icons = new List<IconInfo>();
        public int SpacingX, SpacingY;
        public int IconSize; // 0 when Windows does not report it
        public bool AutoArrange;
    }

    /// <summary>
    /// Reads desktop icon positions through the shell's own IFolderView interface.
    /// Read-only: it never touches Explorer's memory and never moves an icon.
    /// </summary>
    public sealed class DesktopIcons
    {
        const uint SFGAO_FOLDER = 0x20000000, SFGAO_STREAM = 0x00400000, SFGAO_LINK = 0x00010000;
        IFolderView view;
        IShellFolder folder;

        public void Reset() { view = null; folder = null; }

        void Connect()
        {
            if (view != null) return;
            var windows = (IShellWindows)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")));
            object loc = 0, root = null; // CSIDL_DESKTOP
            int hwnd;
            object disp = windows.FindWindowSW(ref loc, ref root, 8 /*SWC_DESKTOP*/, out hwnd, 1 /*NEEDDISPATCH*/);
            if (disp == null) throw new InvalidOperationException("Desktop view not found");
            Guid sid = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            Guid iidBrowser = typeof(IShellBrowser).GUID;
            object browser;
            ((IServiceProviderCom)disp).QueryService(ref sid, ref iidBrowser, out browser);
            object shellView;
            ((IShellBrowser)browser).QueryActiveShellView(out shellView);
            view = (IFolderView)shellView;
            Guid iidFolder = typeof(IShellFolder).GUID;
            object f;
            view.GetFolder(ref iidFolder, out f);
            folder = (IShellFolder)f;
        }

        public IconSnapshot Read()
        {
            Connect();
            var snap = new IconSnapshot();
            POINT sp;
            view.GetSpacing(out sp);
            snap.SpacingX = sp.X; snap.SpacingY = sp.Y;
            snap.AutoArrange = view.GetAutoArrange() == 0;
            var v2 = view as IFolderView2;
            int mode, size;
            if (v2 != null && v2.GetViewModeAndIconSize(out mode, out size) == 0) snap.IconSize = size;
            int count;
            view.ItemCount(2 /*SVGIO_ALLVIEW*/, out count);
            for (int i = 0; i < count; i++)
            {
                IntPtr pidl;
                if (view.Item(i, out pidl) != 0 || pidl == IntPtr.Zero) continue;
                try
                {
                    POINT p;
                    if (view.GetItemPosition(pidl, out p) != 0) continue;
                    uint attr = SFGAO_FOLDER | SFGAO_STREAM | SFGAO_LINK;
                    folder.GetAttributesOf(1, new[] { pidl }, ref attr);
                    snap.Icons.Add(new IconInfo
                    {
                        X = p.X,
                        Y = p.Y,
                        Folder = (attr & SFGAO_FOLDER) != 0 && (attr & SFGAO_STREAM) == 0
                    });
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
            return snap;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        interface IShellWindows
        {
            int Count { get; }
            [return: MarshalAs(UnmanagedType.IDispatch)] object Item([MarshalAs(UnmanagedType.Struct)] object index);
            [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
            int Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass);
            int RegisterPending(int threadId, ref object loc, ref object root, int swClass);
            void Revoke(int cookie);
            void OnNavigate(int cookie, ref object loc);
            void OnActivated(int cookie, [MarshalAs(UnmanagedType.VariantBool)] bool active);
            [return: MarshalAs(UnmanagedType.IDispatch)]
            object FindWindowSW(ref object loc, ref object root, int swClass, out int hwnd, int options);
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IServiceProviderCom
        {
            void QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
        }

        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellBrowser
        {
            void GetWindow(out IntPtr hwnd);
            void ContextSensitiveHelp(int enter);
            void InsertMenusSB(IntPtr a, IntPtr b);
            void SetMenuSB(IntPtr a, IntPtr b, IntPtr c);
            void RemoveMenusSB(IntPtr a);
            void SetStatusTextSB(IntPtr a);
            void EnableModelessSB(int a);
            void TranslateAcceleratorSB(IntPtr a, ushort b);
            void BrowseObject(IntPtr a, uint b);
            void GetViewStateStream(uint a, IntPtr b);
            void GetControlWindow(uint a, out IntPtr b);
            void SendControlMsg(uint a, uint b, IntPtr c, IntPtr d, IntPtr e);
            void QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object view);
        }

        [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFolderView
        {
            void GetCurrentViewMode(out uint mode);
            void SetCurrentViewMode(uint mode);
            void GetFolder(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
            [PreserveSig] int Item(int index, out IntPtr pidl);
            void ItemCount(uint flags, out int count);
            void Items(uint flags, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
            void GetSelectionMarkedItem(out int item);
            void GetFocusedItem(out int item);
            [PreserveSig] int GetItemPosition(IntPtr pidl, out POINT p);
            void GetSpacing(out POINT p);
            void GetDefaultSpacing(out POINT p);
            [PreserveSig] int GetAutoArrange();
        }

        // Only the last method is used. The placeholders keep it in its real slot: 14 from IFolderView, then 19.
        [ComImport, Guid("1AF3A467-214F-4298-908E-06B03E0B39F9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFolderView2
        {
            void a01(); void a02(); void a03(); void a04(); void a05(); void a06(); void a07();
            void a08(); void a09(); void a10(); void a11(); void a12(); void a13(); void a14();
            void b01(); void b02(); void b03(); void b04(); void b05(); void b06(); void b07(); void b08(); void b09(); void b10();
            void b11(); void b12(); void b13(); void b14(); void b15(); void b16(); void b17(); void b18(); void b19();
            [PreserveSig] int GetViewModeAndIconSize(out int mode, out int size);
        }

        [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellFolder
        {
            void ParseDisplayName(IntPtr a, IntPtr b, IntPtr c, IntPtr d, IntPtr e, IntPtr f);
            void EnumObjects(IntPtr a, uint b, IntPtr c);
            void BindToObject(IntPtr a, IntPtr b, IntPtr c, IntPtr d);
            void BindToStorage(IntPtr a, IntPtr b, IntPtr c, IntPtr d);
            void CompareIDs(IntPtr a, IntPtr b, IntPtr c);
            void CreateViewObject(IntPtr a, IntPtr b, IntPtr c);
            [PreserveSig] int GetAttributesOf(uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, ref uint attr);
        }
    }
}
