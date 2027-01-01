using System.Runtime.InteropServices;
using System.Text;

namespace Tower.Hammer;

internal static class Windows
{
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] internal static extern nint GetParent(nint hwnd);
    [DllImport("user32.dll")] internal static extern int GetDlgCtrlID(nint hwnd);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint hwnd, Native.WindowCallback callback, nint context);
    [DllImport("user32.dll")] internal static extern nint GetMenu(nint hwnd);
    [DllImport("user32.dll")] internal static extern nint GetSubMenu(nint menu, int pos);
    [DllImport("user32.dll")] internal static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll")] internal static extern int GetMenuItemID(nint menu, int pos);
    [DllImport("user32.dll")] internal static extern int GetMenuState(nint menu, int pos, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetMenuStringW(nint menu, int pos, StringBuilder text, int capacity, uint flags);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint ReadText(nint hwnd, uint msg, nuint count, StringBuilder text, uint flags, uint timeout, out nuint result);

    [DllImport("user32.dll", SetLastError = true)] internal static extern bool PostMessageW(nint hwnd, uint msg, nuint wp, nint lp);
    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size; public uint Time; }
    public static uint LastInputTime()
    {
        var info = new LastInput { Size = 8 };
        if (!GetLastInputInfo(ref info)) throw new IOException("Cannot monitor interruptions.");
        return info.Time;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint StringMessage(nint hwnd, uint msg, nuint wp, string value, uint flags, uint timeout, out nuint result);

    internal static bool ContainsMaterial(nint list, string material)
    {
        // LB_FINDSTRINGEXACT is a read-only query, starting before index zero.
        if (StringMessage(list, 0x01A2, nuint.MaxValue, material, Native.TimeoutFlags, 1500, out var result) == 0)
            throw new IOException("Material list query failed.");
        return unchecked((int)result) >= 0;
    }

    internal static void TypePath(nint field, string path)
    {
        if (StringMessage(field, 0x0C, 0, path, Native.TimeoutFlags, 1500, out var result) == 0 ||
            result == 0 || Text(field) != path) throw new IOException("The file name field did not match.");
    }

    public static int Pid(nint hwnd)
    {
        Native.GetWindowThreadProcessId(hwnd, out int pid);
        return pid;
    }

    public static string Class(nint hwnd)
    {
        var buffer = new StringBuilder(256);
        Native.GetClassNameW(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    public static string Title(nint hwnd)
    {
        var buffer = new StringBuilder(1024);
        Native.GetWindowTextW(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    public static string Text(nint hwnd)
    {
        var buffer = new StringBuilder(1024);
        if (ReadText(hwnd, 0x0D, (nuint)buffer.Capacity, buffer, Native.TimeoutFlags, 1500, out _) == 0)
            throw new IOException("Control text could not be read.");
        return buffer.ToString();
    }

    public static string MenuLabel(nint menu, int index)
    {
        var buffer = new StringBuilder(256);
        GetMenuStringW(menu, index, buffer, buffer.Capacity, 0x400);
        return buffer.ToString().Replace("&", "").Split('\t')[0].Trim();
    }

    public static IEnumerable<int> Items(nint menu) => Enumerable.Range(0, Math.Max(0, GetMenuItemCount(menu)));

    public static List<nint> TopLevel(int pid)
    {
        var list = new List<nint>();
        Native.EnumWindows((h, _) => { if (Pid(h) == pid && IsWindowVisible(h)) list.Add(h); return true; }, 0);
        return list;
    }

    public static List<nint> Children(nint parent, bool recursive = false)
    {
        if (parent == 0) throw new ArgumentException("Missing parent.");
        var list = new List<nint>();
        EnumChildWindows(parent, (h, _) =>
        {
            if (recursive || GetParent(h) == parent) list.Add(h);
            return true;
        }, 0);
        return list;
    }

    public static nint Send(nint hwnd, uint message, nuint wParam = 0, nint lParam = 0, uint timeout = 2000)
    {
        if (hwnd == 0 || Native.SendMessageTimeoutW(hwnd, message, wParam, lParam, Native.TimeoutFlags,
            timeout, out nuint reply) == 0)
            throw new IOException($"Editor message 0x{message:X} delivery uncertain. No retry.");
        return (nint)reply;
    }
}
