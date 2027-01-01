using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Tower.Hammer;

public enum Reply { NotSent, Accepted, Rejected, Unknown }

public enum VersionSignal { NotSent, Zero, Nonzero, Unknown }
public sealed record SessionResult(Reply Begin, VersionSignal Version, Reply End)
{
    public bool Completed => Begin == Reply.Accepted && Version is VersionSignal.Zero or VersionSignal.Nonzero && End == Reply.Accepted;
}

public static partial class StockHammer
{
    public static bool IsLabTarget(Probe editor, string executable, string path)
    {
        const StringComparison match = StringComparison.OrdinalIgnoreCase;
        string name = Path.GetFileName(path);
        if (!Regex.IsMatch(name, @"\Atower_base_[a-f0-9]{12}\.vmf\z") ||
            !string.Equals(executable, editor.Executable, match) ||
            !Path.IsPathFullyQualified(path) || editor.EndpointCount != 1 || !editor.Responding)
            return false;

        string prefix = $"Hammer (Garry's Mod) - {path} - ";
        return editor.WindowTitle.StartsWith(prefix, match) &&
               editor.WindowTitle[prefix.Length..] is "Front" or "Side" or "Top" or "Camera" or "Textured" or "Textured Shaded";
    }

    // Match the displayed lab path. Titles alone cannot reveal unsaved changes. Never guess a map version.
    public static SessionResult CheckFixture(string executable, string path)
    {
        var list = Inspect();
        if (list.Count != 1 || !IsLabTarget(list[0], executable, path))
            throw new ArgumentException("Expected one responsive stock Hammer showing the lab VMF.");
        int pid = list[0].Pid;
        using var editor = System.Diagnostics.Process.GetProcessById(pid);
        if (!IsWindowEnabled(editor.MainWindowHandle) || editor.MainWindowTitle != list[0].WindowTitle)
            throw new IOException("The editor is busy or its displayed map changed.");
        return ExchangeFixture(pid, path, 1, 1, () => { });
    }

    internal static SessionResult ExchangeFixture(int pid, string path, int revision, int query, Action guard)
    {
        guard();
        var windows = Channels(pid);
        if (windows.Count != 1) throw new IOException("The editor endpoint changed.");
        nint channel = windows[0];
        string map = Path.GetFileNameWithoutExtension(path);

        Reply Exchange(string command)
        {
            Native.GetWindowThreadProcessId(channel, out var current);
            if (current != pid) return Reply.Unknown;
            byte[] bytes = Encoding.ASCII.GetBytes(command + "\0");
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var packet = new CopyData { Size = bytes.Length, Bytes = handle.AddrOfPinnedObject() };
                nint delivered = SendMessageTimeoutW(channel, 0x004A, 0, ref packet, Native.TimeoutFlags, 2500, out var reply);
                return delivered == 0 ? Reply.Unknown : reply == 0 ? Reply.Rejected : Reply.Accepted;
            }
            finally { handle.Free(); }
        }

        return RunSession(map, Exchange, revision, query);
    }

    internal static SessionResult RunSession(string map, Func<string, Reply> exchange, int revision = 1, int query = 1)
    {
        var begin = exchange($"session_begin {map} {revision}");
        if (begin != Reply.Accepted) return new(begin, VersionSignal.NotSent, Reply.NotSent);

        Reply version, end;
        try { version = exchange($"map_check_version {map} {query}"); }
        finally { end = exchange("session_end"); }
        return new(begin, version switch { Reply.Accepted => VersionSignal.Nonzero, Reply.Rejected => VersionSignal.Zero, _ => VersionSignal.Unknown }, end);
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint window);

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyData
    {
        public nuint Tag;
        public int Size;
        public nint Bytes;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nuint wParam,
        ref CopyData packet, uint flags, uint timeout, out nuint reply);
}
