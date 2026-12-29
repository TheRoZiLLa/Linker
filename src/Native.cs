using System.Runtime.InteropServices;
using System.Text;

namespace MouseBridge;

internal static class Native
{
    /// <summary>Marks the input that we inject, so our own hooks let it through.</summary>
    public const nuint Tag = 0x4D425247;

    public const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    public const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104, WM_CLIPBOARDUPDATE = 0x31D;
    public const int WM_MOUSEMOVE = 0x200, WM_MOUSEWHEEL = 0x20A, WM_MOUSEHWHEEL = 0x20E;
    public const uint EVENT_SYSTEM_DESKTOPSWITCH = 0x20;
    public const int VK_ESCAPE = 0x1B, VK_F12 = 0x7B, VK_PACKET = 0xE7;
    private const uint MONITOR_DEFAULTTONULL = 0, MONITOR_DEFAULTTONEAREST = 2;
    private const uint KEYEVENTF_EXTENDEDKEY = 1, KEYEVENTF_KEYUP = 2, KEYEVENTF_SCANCODE = 8;
    private const uint MOUSEEVENTF_MOVE = 1, MOUSEEVENTF_WHEEL = 0x800, MOUSEEVENTF_HWHEEL = 0x1000,
        MOUSEEVENTF_VIRTUALDESK = 0x4000, MOUSEEVENTF_ABSOLUTE = 0x8000;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public nuint extra; }

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT { public uint vk, scan, flags, time; public nuint extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, flags, time; public nuint extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public nuint extra; }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mouse; [FieldOffset(0)] public KEYBDINPUT key; }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public INPUTUNION data; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int size; public RECT monitor, work; public uint flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int size, flags;
        public nint active, focus, capture, menuOwner, moveSize, caret;
        public RECT caretRect;
    }

    public delegate nint HookProc(int code, nint wParam, nint lParam);
    public delegate void WinEventProc(nint hook, uint ev, nint hwnd, int obj, int child, uint thread, uint time);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern nint SetWindowsHookExW(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")]
    public static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")]
    public static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")]
    public static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll")]
    public static extern bool UnhookWinEvent(nint hook);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);
    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint FindWindowExW(nint parent, nint after, string? className, string? title);
    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")]
    public static extern bool AddClipboardFormatListener(nint hwnd);

    public static bool TryGetCursor(out Point p)
    {
        bool ok = GetCursorPos(out var raw);
        p = new(raw.X, raw.Y);
        return ok;
    }

    public static Rectangle Desktop => new(
        GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    public static bool OnAnyMonitor(Point p) =>
        MonitorFromPoint(new() { X = p.X, Y = p.Y }, MONITOR_DEFAULTTONULL) != 0;

    public static Rectangle NearestMonitor(Point p)
    {
        var info = new MONITORINFO { size = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfoW(MonitorFromPoint(new() { X = p.X, Y = p.Y }, MONITOR_DEFAULTTONEAREST), ref info);
        return Rectangle.FromLTRB(info.monitor.left, info.monitor.top, info.monitor.right, info.monitor.bottom);
    }

    /// <summary>True when moving from one point to the other leaves the desktop through this side.</summary>
    public static bool LeavesDesktop(Side side, Point from, Point to) =>
        !OnAnyMonitor(to) && Geometry.Beyond(side, to, NearestMonitor(from));

    public static nint RootWindowAt(Point p) => GetAncestor(WindowFromPoint(new() { X = p.X, Y = p.Y }), 2);

    public static string ClassName(nint hwnd)
    {
        var name = new StringBuilder(256);
        GetClassNameW(hwnd, name, name.Capacity);
        return name.ToString();
    }

    /// <summary>OLE captures the mouse with this window class while the foreground program drags and drops.</summary>
    public static bool IsDragInProgress()
    {
        var info = new GUITHREADINFO { size = Marshal.SizeOf<GUITHREADINFO>() };
        return GetGUIThreadInfo(0, ref info) && ClassName(info.capture) == "CLIPBRDWNDCLASS";
    }

    public static void MoveTo(Point p, nuint tag = Tag)
    {
        var d = Desktop;
        // Round up: Windows rounds down when it converts back to pixels.
        SendMouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, 0,
            (int)(((long)(p.X - d.Left) * 65536 + d.Width - 1) / d.Width),
            (int)(((long)(p.Y - d.Top) * 65536 + d.Height - 1) / d.Height), tag);
    }

    public static void MoveBy(int dx, int dy, nuint tag) => SendMouse(MOUSEEVENTF_MOVE, 0, dx, dy, tag);

    /// <param name="button">0 left, 1 right, 2 middle, 3 and 4 the side buttons.</param>
    public static void Button(int button, bool down, nuint tag = Tag)
    {
        uint flag = button switch { 0 => 0x2u, 1 => 0x8u, 2 => 0x20u, _ => 0x80u };
        SendMouse(down ? flag : flag << 1, button >= 3 ? button - 2 : 0, 0, 0, tag);
    }

    public static void Wheel(int delta, bool horizontal) =>
        SendMouse(horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL, delta, 0, 0, Tag);

    /// <summary>Sends the physical key, so the layout and Caps Lock of this machine decide the character.</summary>
    public static void Key(int vk, int scan, bool extended, bool down, nuint tag = Tag)
    {
        // 0x45 is both Pause and Num Lock, and media keys may have no scan code: only the virtual key is clear.
        bool useVk = scan is 0 or 0x45;
        // Hooks report Right Shift as extended, but keyboards do not send it that way.
        if (scan == 0x36) extended = false;
        uint flags = (useVk ? 0 : KEYEVENTF_SCANCODE) | (extended ? KEYEVENTF_EXTENDEDKEY : 0) | (down ? 0 : KEYEVENTF_KEYUP);
        var input = new INPUT { type = 1 };
        input.data.key = new() { vk = useVk ? (ushort)vk : (ushort)0, scan = (ushort)scan, flags = flags, extra = tag };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    private static void SendMouse(uint flags, int data, int dx, int dy, nuint tag)
    {
        var input = new INPUT { type = 0 };
        input.data.mouse = new() { dx = dx, dy = dy, mouseData = (uint)data, flags = flags, extra = tag };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }
}
