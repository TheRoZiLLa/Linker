using System.Runtime.InteropServices;
using static MouseBridge.Native;

namespace MouseBridge;

/// <summary>
/// Two independent halves. The hooks send this machine's physical input to the peer while its mouse is there.
/// Handle() injects the input that the peer sends here. Both directions can be active at once.
/// </summary>
internal sealed class InputEngine : IDisposable
{
    private const int LeftButton = 0;
    private const int MouseRoute = 0x1000; // Button ids start here, above every scan code.

    private readonly Lock _gate = new();
    private readonly Action<Task<string[]>> _dropFiles;
    private Thread? _hookThread;
    private ApplicationContext? _hookLoop;

    // Sending half, guarded by _gate.
    private Action<byte[]>? _send;
    private bool _remote;
    private int _buttons;
    private nint _pressedWindow;
    private Task<string[]>? _carry;
    /// <summary>Where each held key or button went down: true is the peer. Its release must go to the same place.</summary>
    private readonly Dictionary<int, bool> _routes = [];

    // Receiving half, used only by the session thread.
    private bool _controlled;
    private Side _entrySide;
    private readonly HashSet<int> _heldButtons = [];
    private readonly Dictionary<int, (int Vk, int Scan, bool Extended)> _heldKeys = [];

    public volatile Side Side;

    /// <summary>What the peer's user is dragging over this machine. Empty when the drag ends.</summary>
    public event Action<string>? CarryChanged;

    /// <param name="dropFiles">Called when the user drops files on the peer. Must not block.</param>
    public InputEngine(Action<Task<string[]>> dropFiles) => _dropFiles = dropFiles;

    public bool IsRemote { get { lock (_gate) return _remote; } }

    public void Attach(Action<byte[]> send) { lock (_gate) _send = send; }

    public void Detach()
    {
        lock (_gate)
        {
            _send = null;
            GoLocal();
        }
        EndControl();
        ReleaseHeld();
    }

    private void GoLocal()
    {
        _remote = false;
        if (_carry == null) return;
        _carry = null;
        SendCarry("");
    }

    private void SendCarry(string text) => _send?.Invoke(Message.Create(MessageType.Carry, text));

    private void EndControl()
    {
        _controlled = false;
        CarryChanged?.Invoke("");
    }

    // ---- Hooks ----

    public void InstallHooks()
    {
        var ready = new TaskCompletionSource();
        // A thread of its own: Windows drops hooks that answer slowly, and the UI thread can be busy.
        _hookThread = new Thread(() =>
        {
            HookProc mouse = MouseHook, keyboard = KeyboardHook;
            WinEventProc desktopSwitch = (_, _, _, _, _, _, _) => OnDesktopSwitch();
            nint module = GetModuleHandleW(null);
            nint mouseHook = SetWindowsHookExW(WH_MOUSE_LL, mouse, module, 0);
            nint keyboardHook = SetWindowsHookExW(WH_KEYBOARD_LL, keyboard, module, 0);
            nint eventHook = SetWinEventHook(EVENT_SYSTEM_DESKTOPSWITCH, EVENT_SYSTEM_DESKTOPSWITCH, 0, desktopSwitch, 0, 0, 0);
            if (mouseHook == 0 || keyboardHook == 0)
                ready.SetException(new InvalidOperationException("Windows refused the input hooks."));
            else
            {
                _hookLoop = new ApplicationContext();
                ready.SetResult();
                Application.Run(_hookLoop);
            }
            UnhookWindowsHookEx(mouseHook);
            UnhookWindowsHookEx(keyboardHook);
            UnhookWinEvent(eventHook);
            GC.KeepAlive(mouse);
            GC.KeepAlive(keyboard);
            GC.KeepAlive(desktopSwitch);
        }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Input hooks" };
        _hookThread.SetApartmentState(ApartmentState.STA);
        _hookThread.Start();
        ready.Task.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        _hookLoop?.ExitThread();
        _hookThread?.Join(1000);
    }

    private nint MouseHook(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            // Check the tag before taking the lock: injection waits for this hook.
            if (m.extra != Tag && OnMouse((int)wParam, m)) return 1;
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    private nint KeyboardHook(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if (k.extra != Tag && OnKey((int)wParam is WM_KEYDOWN or WM_SYSKEYDOWN, k)) return 1;
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    /// <returns>True to hide the event from this machine.</returns>
    private bool OnMouse(int message, in MSLLHOOKSTRUCT m)
    {
        lock (_gate)
        {
            var target = new Point(m.pt.X, m.pt.Y);
            switch (message)
            {
                case WM_MOUSEMOVE:
                    return OnMove(target);
                case WM_MOUSEWHEEL or WM_MOUSEHWHEEL:
                    if (_remote) Send(MessageType.Wheel, (short)(m.mouseData >> 16), message == WM_MOUSEHWHEEL ? 1 : 0);
                    return _remote;
            }

            (int button, bool down) = message switch
            {
                0x201 or 0x202 => (LeftButton, message == 0x201),
                0x204 or 0x205 => (1, message == 0x204),
                0x207 or 0x208 => (2, message == 0x207),
                0x20B or 0x20C => (2 + (int)(m.mouseData >> 16), message == 0x20B),
                _ => (-1, false),
            };
            if (button < 0) return _remote;

            if (down)
            {
                _buttons |= 1 << button;
                _routes[MouseRoute + button] = _remote;
                if (button == LeftButton && !_remote) _pressedWindow = RootWindowAt(target);
                if (_remote) Send(MessageType.Button, button, 1);
                return _remote;
            }

            _buttons &= ~(1 << button);
            _routes.Remove(MouseRoute + button, out bool sent);
            if (button == LeftButton && _carry is { } files)
            {
                _carry = null;
                SendCarry("");
                _dropFiles(files);
                return true;
            }
            if (sent) Send(MessageType.Button, button, 0);
            return sent;
        }
    }

    private bool OnMove(Point target)
    {
        if (!TryGetCursor(out var cursor)) return false;
        if (_remote)
        {
            // The event is hidden, so the cursor stays put and the difference is this movement.
            if (target != cursor) Send(MessageType.Move, target.X - cursor.X, target.Y - cursor.Y);
            return true;
        }

        if (_send == null || !LeavesDesktop(Side, cursor, target)) return false;
        if (_buttons != 0)
        {
            // Text selections and window drags stay here. Only files can cross with a button held.
            if (_buttons != 1 << LeftButton || !IsDragInProgress() || !Explorer.CanDragFrom(_pressedWindow)) return false;
            nint source = _pressedWindow;
            _carry = Sta.Run(() => TakeDraggedFiles(source));
        }
        _remote = true;
        Send(MessageType.Enter, (int)Side.Opposite(), Geometry.Ratio(Side, target, Desktop));
        if (_carry is { } files)
        {
            SendCarry("กำลังลากไฟล์"); // Show something at once: reading the names takes a moment.
            files.ContinueWith(ShowCarriedNames);
        }
        return true;
    }

    private void ShowCarriedNames(Task<string[]> files)
    {
        string text = files.IsCompletedSuccessfully ? DescribeFiles(files.Result) : "";
        lock (_gate)
            if (_carry == files) SendCarry(text);
    }

    internal static string DescribeFiles(string[] paths) => paths.Length switch
    {
        0 => "",
        1 => Path.GetFileName(paths[0]),
        _ => $"{Path.GetFileName(paths[0])} และอีก {paths.Length - 1} รายการ",
    };

    /// <summary>Cancels the local drag, then reads which files it held. They are still selected.</summary>
    private static string[] TakeDraggedFiles(nint source)
    {
        Key(VK_ESCAPE, 1, false, true);
        Key(VK_ESCAPE, 1, false, false);
        Thread.Sleep(100); // Let the drag end first, or the button release would drop the files here.
        Button(LeftButton, false);
        Thread.Sleep(50);
        return Explorer.SelectedPaths(source);
    }

    private bool OnKey(bool down, in KBDLLHOOKSTRUCT k)
    {
        lock (_gate)
        {
            if (k.vk == VK_PACKET) return false; // Text from another program, not a key.
            if (k.scan > 0xFF) return _remote; // Extra Ctrl that Windows invents for AltGr.

            bool extended = (k.flags & 1) != 0;
            int id = RouteId(k.vk, k.scan, extended);
            bool toPeer;
            if (down)
            {
                if (_remote && k.vk == VK_F12 && IsHeld(0x1D) && IsHeld(0x38))
                {
                    GoLocal();
                    return true;
                }
                if (!_routes.TryGetValue(id, out toPeer)) _routes[id] = toPeer = _remote;
            }
            else _routes.Remove(id, out toPeer);

            if (toPeer) Send(MessageType.Key, (int)k.vk, (int)k.scan, extended ? 1 : 0, down ? 1 : 0);
            return toPeer;
        }
    }

    private static int RouteId(uint vk, uint scan, bool extended) =>
        (int)(scan == 0 ? 0x200 + vk : scan + (extended ? 0x100u : 0));

    private bool IsHeld(int scan) => _routes.ContainsKey(scan) || _routes.ContainsKey(scan + 0x100);

    /// <summary>
    /// The lock screen, Ctrl+Alt+Del and UAC hide key releases from hooks. Start clean, or Ctrl stays stuck on the peer.
    /// </summary>
    private void OnDesktopSwitch()
    {
        lock (_gate)
        {
            GoLocal();
            _routes.Clear();
            _buttons = 0;
            Send(MessageType.ReleaseAll);
        }
    }

    private void Send(MessageType type, params ReadOnlySpan<int> args) => _send?.Invoke(Message.Create(type, args));

    // ---- Input from the peer ----

    public void Handle(byte[] message)
    {
        int Arg(int i) => Message.Arg(message, i);
        switch (Message.Type(message))
        {
            case MessageType.Enter:
                _entrySide = (Side)(Arg(0) & 3);
                _controlled = true;
                var entry = Geometry.EdgePoint(_entrySide, Math.Clamp(Arg(1), 0, 65535), Desktop);
                MoveTo(Geometry.Clamp(entry, NearestMonitor(entry)));
                break;

            case MessageType.Move:
                MovePeerCursor(Arg(0), Arg(1));
                break;

            case MessageType.Leave:
                lock (_gate)
                {
                    if (!_remote) break;
                    GoLocal();
                }
                var exit = Geometry.EdgePoint(Side, Math.Clamp(Arg(0), 0, 65535), Desktop);
                MoveTo(Geometry.Clamp(exit, NearestMonitor(exit)));
                break;

            case MessageType.Button:
                int button = Math.Clamp(Arg(0), 0, 4);
                bool pressed = Arg(1) != 0;
                if (pressed ? _controlled && _heldButtons.Add(button) : _heldButtons.Remove(button))
                    Button(button, pressed);
                break;

            case MessageType.Wheel:
                Wheel(Arg(0), Arg(1) != 0);
                break;

            case MessageType.Key:
                (int vk, int scan, bool extended, bool down) = (Arg(0) & 0xFF, Arg(1) & 0xFF, Arg(2) != 0, Arg(3) != 0);
                int id = RouteId((uint)vk, (uint)scan, extended);
                if (down) _heldKeys[id] = (vk, scan, extended);
                else if (!_heldKeys.Remove(id)) break;
                Key(vk, scan, extended, down);
                break;

            case MessageType.Carry:
                if (_controlled) CarryChanged?.Invoke(Message.Text(message));
                break;

            case MessageType.ReleaseAll:
                EndControl();
                ReleaseHeld();
                break;
        }
    }

    private void MovePeerCursor(int dx, int dy)
    {
        if (!_controlled || !TryGetCursor(out var cursor)) return;
        var target = new Point(cursor.X + dx, cursor.Y + dy);
        if (_heldButtons.Count == 0 && LeavesDesktop(_entrySide, cursor, target))
        {
            EndControl();
            lock (_gate) Send(MessageType.Leave, Geometry.Ratio(_entrySide, target, Desktop));
            return;
        }
        MoveTo(OnAnyMonitor(target) ? target : Geometry.Clamp(target, NearestMonitor(target)));
    }

    private void ReleaseHeld()
    {
        foreach (int button in _heldButtons) Button(button, false);
        foreach (var (vk, scan, extended) in _heldKeys.Values) Key(vk, scan, extended, false);
        _heldButtons.Clear();
        _heldKeys.Clear();
    }
}
