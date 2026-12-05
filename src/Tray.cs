using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

internal sealed class TrayIcon : IDisposable
{
    private const int Callback = 0x8001;
    private const uint IconId = 1;
    private static readonly Guid IconGuid = new Guid("C1F8F9A4-BAFF-40F2-9B6F-DCC4B85ADF37");
    private readonly HwndSource receiver;
    private readonly IntPtr icon;
    private readonly int taskbarCreated;
    private readonly DispatcherTimer retryRegistration = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
    private bool registered;

    public event Action<Point> Hover;
    public event Action<Point, bool> Open;
    public event Action<Point> Menu;

    public TrayIcon()
    {
        taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        receiver = new HwndSource(new HwndSourceParameters("MusicMiniPlayer tray")
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = 0x80
        });
        receiver.AddHook(HandleMessage);
        icon = CreateIcon();
        retryRegistration.Tick += (sender, args) => Register();
        Register();
    }

    private void Register()
    {
        if (registered) return;
        var data = Data();
        registered = Shell_NotifyIcon(0, ref data); // NIM_ADD.
        if (registered)
        {
            Shell_NotifyIcon(4, ref data); // NIM_SETVERSION.
            retryRegistration.Stop();
        }
        else retryRegistration.Start();
    }

    public Rectangle? Location()
    {
        var id = new NotifyIconIdentifier
        {
            Size = Marshal.SizeOf(typeof(NotifyIconIdentifier)), Window = receiver.Handle,
            Id = IconId, Guid = IconGuid
        };
        NativeRect rect;
        if (Shell_NotifyIconGetRect(ref id, out rect) != 0 || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            return null;
        return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    public const uint ToggleFrostedGlassCommand = 3;
    public const int FirstDesignCommand = 10;
    public const int FirstAnimationCommand = 20;

    public uint ShowMenu(Point point, int selectedDesign, RevealAnimation selectedAnimation, bool frostedGlass)
    {
        var menu = CreateMenu(selectedDesign, selectedAnimation, frostedGlass);
        if (menu == IntPtr.Zero) return 0;
        try
        {
            SetForegroundWindow(receiver.Handle);
            var result = TrackPopupMenu(menu, 0x0102, point.X, point.Y, 0, receiver.Handle, IntPtr.Zero);
            PostMessage(receiver.Handle, 0, IntPtr.Zero, IntPtr.Zero);
            return result;
        }
        finally { DestroyMenu(menu); }
    }

    private static IntPtr CreateMenu(int selectedDesign, RevealAnimation selectedAnimation, bool frostedGlass)
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return menu;
        AppendMenu(menu, 0, new UIntPtr(1), "Открыть мини-плеер");
        AppendChoices(menu, "Оформление", PlayerDesign.Names, FirstDesignCommand, selectedDesign);
        AppendChoices(menu, "Анимация", PlayerRevealMotion.Names, FirstAnimationCommand, (int)selectedAnimation);
        if (selectedDesign == PlayerDesign.IslandIndex)
            AppendMenu(menu, frostedGlass ? 0x8u : 0u, new UIntPtr(ToggleFrostedGlassCommand), "Матовое стекло");
        AppendMenu(menu, 0x800, UIntPtr.Zero, null); // MF_SEPARATOR.
        AppendMenu(menu, 0, new UIntPtr(2), "Выход");
        return menu;
    }

    private static void AppendChoices(IntPtr menu, string title, string[] choices, int firstCommand, int selected)
    {
        var submenu = CreatePopupMenu();
        if (submenu == IntPtr.Zero) return;
        for (int i = 0; i < choices.Length; i++)
            AppendMenu(submenu, i == selected ? 0x8u : 0u, new UIntPtr((uint)(firstCommand + i)), choices[i]);
        if (!AppendMenu(menu, 0x10, new UIntPtr(unchecked((ulong)submenu.ToInt64())), title)) DestroyMenu(submenu);
    }

    public void Dispose()
    {
        retryRegistration.Stop();
        var data = Data();
        if (registered) Shell_NotifyIcon(2, ref data); // NIM_DELETE.
        receiver.Dispose();
        DestroyIcon(icon);
    }

    private IntPtr HandleMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == taskbarCreated)
        {
            registered = false;
            Register();
        }
        if (message == Callback)
        {
            handled = true;
            var point = System.Windows.Forms.Cursor.Position;
            switch ((int)(lParam.ToInt64() & 0xffff))
            {
                case 0x0200: // WM_MOUSEMOVE.
                case 0x0406: // NIN_POPUPOPEN.
                    if (Hover != null) Hover(point);
                    break;
                case 0x0400: // NIN_SELECT.
                    if (Open != null) Open(point, false);
                    break;
                case 0x0401: // NIN_KEYSELECT.
                    if (Open != null) Open(point, true);
                    break;
                case 0x007b: // WM_CONTEXTMENU.
                    var position = wParam.ToInt64();
                    var anchor = new Point(unchecked((short)(position & 0xffff)), unchecked((short)((position >> 16) & 0xffff)));
                    if (Menu != null) Menu(anchor.X == -1 && anchor.Y == -1 ? point : anchor);
                    break;
            }
        }
        return IntPtr.Zero;
    }

    private NotifyIconData Data()
    {
        return new NotifyIconData
        {
            Size = Marshal.SizeOf(typeof(NotifyIconData)), Window = receiver.Handle, Id = IconId,
            Flags = 0x01 | 0x02 | 0x04 | 0x20, Callback = Callback, Icon = icon,
            Tip = "Мини-плеер Яндекс Музыки", Version = 4, Guid = IconGuid
        };
    }

    private static IntPtr CreateIcon()
    {
        // Ask the shell for the small, system-sized frame of our executable's icon.
        IntPtr small;
        uint count = ExtractIconEx(Assembly.GetExecutingAssembly().Location, 0, IntPtr.Zero, out small, 1);
        if (count != 1 || small == IntPtr.Zero)
            throw new InvalidOperationException("Не удалось загрузить значок мини-плеера.");
        return small;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public IntPtr Window;
        public uint Id, Flags;
        public int Callback;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconIdentifier
    {
        public int Size;
        public IntPtr Window;
        public uint Id;
        public Guid Guid;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int operation, ref NotifyIconData data);

    [DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(ref NotifyIconIdentifier id, out NativeRect rect);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr large, out IntPtr small, uint count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string message);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string label);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr window, IntPtr rect);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);
}
