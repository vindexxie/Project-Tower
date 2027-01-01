using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Tower.Hammer;

public sealed record Probe(int Pid, string? Executable, string WindowTitle, int EndpointCount, bool Responding);

public static partial class StockHammer
{
    private const string Shell = "Worldcraft_ShellMessageWnd";

    public static IReadOnlyList<Probe> Inspect()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Hammer requires Windows.");
        var results = new List<Probe>();
        foreach (var process in Process.GetProcessesByName("hammer"))
        {
            using var editor = process;
            try
            {
                var endpoints = Channels(editor.Id);
                var alive = endpoints.Count == 1 && Ping(endpoints[0]);
                results.Add(new(editor.Id, editor.MainModule?.FileName, editor.MainWindowTitle, endpoints.Count, alive));
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                results.Add(new(editor.Id, null, "", 0, false));
            }
        }
        return results;
    }

    private static List<nint> Channels(int pid)
    {
        var result = new List<nint>();
        Native.EnumWindows((window, _) =>
        {
            Native.GetWindowThreadProcessId(window, out var owner);
            if (owner != pid) return true;
            var name = new StringBuilder(256);
            Native.GetClassNameW(window, name, name.Capacity);
            if (name.ToString() != Shell) return true;
            Native.GetWindowTextW(window, name, name.Capacity);
            if (name.ToString() == Shell) result.Add(window);
            return true;
        }, 0);
        return result;
    }

    // WM_NULL tests responsiveness only, without opening an edit session.
    private static bool Ping(nint window) =>
        Native.SendMessageTimeoutW(window, 0, 0, 0, Native.TimeoutFlags, 1000, out _) != 0;
}

internal static class Native
{
    internal const uint TimeoutFlags = 0x01 | 0x02 | 0x20; // BLOCK, ABORTIFHUNG, ERRORONEXIT
    internal delegate bool WindowCallback(nint window, nint context);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(WindowCallback callback, nint context);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetClassNameW(nint window, StringBuilder buffer, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowTextW(nint window, StringBuilder buffer, int length);
    [DllImport("user32.dll", SetLastError = true)]
    internal static extern nint SendMessageTimeoutW(
        nint window, uint message, nuint wParam, nint lParam, uint flags, uint timeout, out nuint reply);
}
