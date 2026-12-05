using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Accessibility;

// Chromium exposes the same HTML range used by the desktop player's volume control
// through MSAA and IAccessible2, including while its hover tooltip is collapsed.
internal sealed class MusicAccessibility
{
    private static readonly string[] CloseNames = { "Закрыть", "Close", "Жабу", "Yopish" };
    private static readonly string[] MinimizeNames = { "Свернуть", "Hide", "Жасыру", "Kichaytirish" };
    private static readonly string[] ExpandNames = { "Развернуть", "Expand", "Жаю", "Kattaytirish" };
    private static readonly object WakeSync = new object();
    private static readonly Stopwatch WakeClock = Stopwatch.StartNew();
    private static IntPtr lastWakeWindow;
    private static long nextWakeAt;
    private static bool waking;
    private readonly IAccessibleValue slider;
    private readonly double minimum, maximum;

    private MusicAccessibility(IAccessibleValue slider)
    {
        this.slider = slider;
        minimum = Number(slider.GetMinimum());
        maximum = Number(slider.GetMaximum());
        if (maximum <= minimum) throw new InvalidOperationException("Invalid volume slider range.");
    }

    public int Read()
    {
        double fraction = (Number(slider.GetValue()) - minimum) / (maximum - minimum);
        return (int)Math.Round(Math.Max(0, Math.Min(1, fraction)) * 100);
    }

    public bool Write(int percent)
    {
        int target = Math.Max(0, Math.Min(100, percent));
        int before = Read();
        if (before == target) return true;
        double value = minimum + target / 100.0 * (maximum - minimum);
        slider.SetValue(value);
        // An occluded Electron window can publish the old accessible value until
        // its next accessibility action. Repeat only while that old value persists.
        for (int attempt = 0; attempt < 6; attempt++)
        {
            Thread.Sleep(attempt == 0 ? 24 : 75);
            int actual = Read();
            if (actual == target) return true;
            if (actual != before) return false;
            if (attempt == 2) slider.SetValue(value);
        }
        return false;
    }

    private static double Number(object value)
    {
        if (value == null) throw new InvalidOperationException("The volume slider is no longer available.");
        return Convert.ToDouble(value);
    }

    public static MusicAccessibility Find(IntPtr window)
    {
        MusicAccessibility slider = null;
        WalkWindow(window, (element, role) =>
        {
            if (role == 51 && IsVolumeName(element.get_accName(0)))
            {
                var value = QueryValue(element);
                if (value != null) slider = new MusicAccessibility(value);
            }
            return slider != null;
        });
        return slider;
    }

    private static IAccessible Root(IntPtr window)
    {
        if (!MusicWindows.IsResponsive(window)) return null;
        var renderer = MusicWindows.Renderer(window);
        return (renderer == IntPtr.Zero ? null : Client(renderer)) ?? Client(window);
    }

    private static IAccessible Client(IntPtr window)
    {
        var id = typeof(IAccessible).GUID;
        IAccessible root;
        return AccessibleObjectFromWindow(window, unchecked((uint)-4), ref id, out root) == 0 ? root : null;
    }

    internal static void Walk(IAccessible root, Func<IAccessible, int, bool> visit)
    {
        Walk(root, visit, false, IntPtr.Zero);
    }

    internal static void WalkWindow(IntPtr window, Func<IAccessible, int, bool> visit)
    {
        Walk(Root(window), visit, false, window);
    }

    internal static IAccessible FindWindowCloseButton(IntPtr window)
    {
        var renderer = MusicWindows.Renderer(window);
        IAccessible root = null;
        if (renderer != IntPtr.Zero && MusicWindows.IsResponsive(renderer)) root = Client(renderer);
        if (root == null)
        {
            // Chromium can expose the page directly through the main window without a renderer HWND.
            WalkWindow(window, (node, role) =>
            {
                if (role != 15 || node.accChildCount == 0) return false;
                root = node;
                return true;
            });
        }
        IAccessible close = null;
        Walk(root, (node, role) =>
        {
            if (role != 43 || Array.IndexOf(CloseNames, node.get_accName(0)) < 0) return false;
            int flags = Convert.ToInt32(node.get_accState(0));
            if ((flags & (1 | 32768 | 65536)) != 0) return false;

            // The web title bar groups these three buttons under the same element.
            // The renderer root excludes Windows' close button and the application menu.
            var parent = node.accParent as IAccessible;
            if (parent == null || parent.accChildCount != 3) return false;
            var siblings = new Stack<IAccessible>();
            AddChildren(parent, siblings, false);
            bool minimize = false, expand = false;
            foreach (var sibling in siblings)
            {
                if (Convert.ToInt32(sibling.get_accRole(0)) != 43) continue;
                var name = sibling.get_accName(0);
                minimize |= Array.IndexOf(MinimizeNames, name) >= 0;
                expand |= Array.IndexOf(ExpandNames, name) >= 0;
            }
            if (minimize && expand) close = node;
            return close != null;
        }, true, window);
        return close;
    }

    private static void Walk(IAccessible root, Func<IAccessible, int, bool> visit, bool documentOrder, IntPtr window)
    {
        if (root == null) return;
        var pending = new Stack<IAccessible>();
        var elapsed = Stopwatch.StartNew();
        int remaining = 320;
        pending.Push(root);
        while (pending.Count > 0 && remaining-- > 0 && elapsed.ElapsedMilliseconds < 350)
        {
            var element = pending.Pop();
            try
            {
                int role = Convert.ToInt32(element.get_accRole(0));
                if (visit(element, role)) return;
                if (role == 15 && element.accChildCount == 0)
                {
                    WakeDocument(element);
                    if (window != IntPtr.Zero && MusicWindows.IsWindowVisible(window)) RequestDocumentEvents(window);
                }
                AddChildren(element, pending, documentOrder);
            }
            catch (COMException) { } // Chromium can replace a node while we walk the tree.
            catch (InvalidCastException) { } // A replaced COM proxy can also fail interface marshaling.
        }
    }

    private static void RequestDocumentEvents(IntPtr window)
    {
        lock (WakeSync)
        {
            if (waking || (window == lastWakeWindow && WakeClock.ElapsedMilliseconds < nextWakeAt)) return;
            waking = true;
            lastWakeWindow = window;
        }
        Task.Run(() =>
        {
            try
            {
                // A UI Automation client subscribing to the web tree can activate it even when
                // Chromium's MSAA document is initially empty. Keep this off all control workers.
                var desktopWindow = AutomationElement.FromHandle(window);
                StructureChangedEventHandler onChange = (sender, args) => { };
                Automation.AddStructureChangedEventHandler(desktopWindow, TreeScope.Subtree, onChange);
                try
                {
                    desktopWindow.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                    Thread.Sleep(1200);
                }
                finally { Automation.RemoveStructureChangedEventHandler(desktopWindow, onChange); }
            }
            catch (Exception error) { Trace.WriteLine(error); }
            finally
            {
                lock (WakeSync)
                {
                    nextWakeAt = WakeClock.ElapsedMilliseconds + 4500;
                    waking = false;
                }
            }
        });
    }

    private static bool IsVolumeName(string name)
    {
        return string.Equals(name, "Управление громкостью", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "Manage volume", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "Дауыс деңгейін басқару", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "Tovush balandligini boshqarish", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "Volume control", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "Volume", StringComparison.OrdinalIgnoreCase);
    }

    private static IAccessibleValue QueryValue(IAccessible element)
    {
        IntPtr pointer = Service(element, typeof(IAccessibleValue).GUID);
        if (pointer == IntPtr.Zero) return null;
        try { return (IAccessibleValue)Marshal.GetObjectForIUnknown(pointer); }
        finally { Marshal.Release(pointer); }
    }

    private static void AddChildren(IAccessible element, Stack<IAccessible> pending, bool documentOrder)
    {
        int count = element.accChildCount;
        if (count == 0) return;
        var children = new object[count];
        int obtained;
        if (AccessibleChildren(element, 0, count, children, out obtained) < 0) return;
        for (int index = 0; index < obtained; index++)
        {
            var child = children[documentOrder ? obtained - index - 1 : index] as IAccessible;
            if (child != null) pending.Push(child);
        }
    }

    private static void WakeDocument(IAccessible document)
    {
        IntPtr pointer = Service(document, new Guid("E89F726E-C4F4-4C19-BB19-B647D7FA8478"));
        if (pointer == IntPtr.Zero) return;
        try
        {
            // IAccessible2::role follows IUnknown, IDispatch, IAccessible and three relation methods.
            // Querying the web document's role makes Chromium publish its content tree asynchronously.
            const int roleSlot = 3 + 4 + 21 + 3;
            var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(pointer), roleSlot * IntPtr.Size);
            var getRole = (GetRole)Marshal.GetDelegateForFunctionPointer(method, typeof(GetRole));
            int role;
            getRole(pointer, out role);
        }
        finally { Marshal.Release(pointer); }
    }

    private static IntPtr Service(IAccessible element, Guid iid)
    {
        var provider = element as IServiceProvider;
        if (provider == null) return IntPtr.Zero;
        var service = typeof(IAccessible).GUID;
        IntPtr pointer;
        return provider.QueryService(ref service, ref iid, out pointer) == 0 ? pointer : IntPtr.Zero;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetRole(IntPtr self, out int role);

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid iid, out IntPtr pointer);
    }

    [ComImport, Guid("35855B5B-C566-4FD0-A7B1-E65465600394"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAccessibleValue
    {
        [return: MarshalAs(UnmanagedType.Struct)] object GetValue();
        void SetValue([MarshalAs(UnmanagedType.Struct)] object value);
        [return: MarshalAs(UnmanagedType.Struct)] object GetMaximum();
        [return: MarshalAs(UnmanagedType.Struct)] object GetMinimum();
    }

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(IntPtr window, uint objectId, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible accessible);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(IAccessible parent, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int obtained);
}
