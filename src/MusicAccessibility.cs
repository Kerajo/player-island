using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Accessibility;

// Chromium exposes the same HTML range used by the desktop player's volume control
// through MSAA and IAccessible2, including while its hover tooltip is collapsed.
internal sealed class MusicAccessibility
{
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
        Walk(Root(window), (element, role) =>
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

    internal static IAccessible Root(IntPtr window)
    {
        var id = typeof(IAccessible).GUID;
        IAccessible root;
        return AccessibleObjectFromWindow(window, unchecked((uint)-4), ref id, out root) == 0 ? root : null;
    }

    internal static void Walk(IAccessible root, Func<IAccessible, int, bool> visit)
    {
        if (root == null) return;
        var pending = new Stack<IAccessible>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var element = pending.Pop();
            try
            {
                int role = Convert.ToInt32(element.get_accRole(0));
                if (visit(element, role)) return;
                if (role == 15 && element.accChildCount == 0) WakeDocument(element);
                AddChildren(element, pending);
            }
            catch (COMException) { } // Chromium can replace a node while we walk the tree.
        }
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

    private static void AddChildren(IAccessible element, Stack<IAccessible> pending)
    {
        int count = element.accChildCount;
        if (count == 0) return;
        var children = new object[count];
        int obtained;
        if (AccessibleChildren(element, 0, count, children, out obtained) < 0) return;
        for (int index = 0; index < obtained; index++)
        {
            var child = children[index] as IAccessible;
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
