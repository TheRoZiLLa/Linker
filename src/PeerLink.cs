using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MouseBridge;

/// <summary>
/// Keeps one control connection to the peer. Files use separate connections so they never delay the mouse.
/// The machine that has the peer's address opens every connection, so only the other one needs a firewall rule.
/// </summary>
internal sealed class PeerLink : IDisposable
{
    public const int Port = 47800;
    private const int HandshakeTimeout = 5000, ControlTimeout = 4000, FileTimeout = 30000;

    private enum Purpose : byte { Control, Push, Pull }

    private readonly string _peerAddress, _code;
    private readonly int _port;
    private readonly InputEngine _engine;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _sessionGate = new();
    private readonly ConcurrentQueue<string[]> _waitingForPull = new();
    private volatile BlockingCollection<byte[]>? _queue;
    private volatile SecureChannel? _control;
    private TcpListener? _listener;

    public event Action<string>? StatusChanged;
    public event Action<string>? Notified;
    public event Action<string>? ClipboardReceived;
    public event Action<Side>? SideReceived;

    private bool Connects => _peerAddress != "";

    public PeerLink(string peerAddress, string code, InputEngine engine, int port = Port)
    {
        (_peerAddress, _code, _engine, _port) = (peerAddress, code, engine, port);
    }

    public void Start()
    {
        if (!Connects)
        {
            _listener = TcpListener.Create(_port);
            _listener.Start(); // Fails here, on the caller's thread, when the port is taken.
        }
        StartThread(Connects ? ConnectLoop : AcceptLoop);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener?.Stop();
        _control?.Dispose();
        lock (_sessionGate) { } // Wait until held keys are released.
    }

    public void SendClipboard(string text)
    {
        byte[] message = Message.Create(MessageType.Clipboard, text);
        if (message.Length <= SecureChannel.MaxFrame) Enqueue(message);
        else Notified?.Invoke("ข้อความใน clipboard ใหญ่เกินไป จึงไม่ได้ส่ง");
    }

    /// <summary>Returns at once: the caller is the mouse hook, and all input waits for it.</summary>
    public void DropFiles(Task<string[]> selection) => StartThread(() =>
    {
        try
        {
            string[] paths = selection.GetAwaiter().GetResult();
            if (paths.Length == 0)
            {
                Notified?.Invoke("ไม่พบไฟล์ที่ลากมา");
                return;
            }
            if (Connects)
            {
                using var channel = Open(Purpose.Push);
                SendFiles(channel, paths);
            }
            else
            {
                _waitingForPull.Enqueue(paths);
                Enqueue(Message.Create(MessageType.FilesReady));
            }
        }
        catch (Exception e)
        {
            Notified?.Invoke("ส่งไฟล์ไม่สำเร็จ: " + e.Message);
        }
    });

    private void Enqueue(byte[] message)
    {
        try { _queue?.Add(message); }
        catch (InvalidOperationException) { } // The session just ended.
    }

    private void StartThread(Action work) => new Thread(() => work()) { IsBackground = true }.Start();

    private SecureChannel Open(Purpose purpose)
    {
        var client = new TcpClient();
        try
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
            {
                timeout.CancelAfter(HandshakeTimeout);
                client.ConnectAsync(_peerAddress, _port, timeout.Token).AsTask().GetAwaiter().GetResult();
            }
            SetTimeout(client, HandshakeTimeout);
            var channel = new SecureChannel(client.GetStream(), _code, initiator: true);
            channel.Write([(byte)purpose]);
            channel.Flush();
            SetTimeout(client, purpose == Purpose.Control ? ControlTimeout : FileTimeout);
            return channel;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static void SetTimeout(TcpClient client, int milliseconds)
    {
        client.NoDelay = true;
        client.ReceiveTimeout = client.SendTimeout = milliseconds;
    }

    private void ConnectLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            StatusChanged?.Invoke($"กำลังเชื่อมต่อ {_peerAddress} …");
            try
            {
                using var channel = Open(Purpose.Control);
                RunSession(channel);
            }
            catch (Exception e) when (!_stop.IsCancellationRequested)
            {
                StatusChanged?.Invoke(Explain(e));
            }
            catch (Exception) { return; }
            _stop.Token.WaitHandle.WaitOne(2000);
        }
    }

    private void AcceptLoop()
    {
        StatusChanged?.Invoke("รอเครื่องอื่นเชื่อมต่อ");
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = _listener!.AcceptTcpClient(); }
            catch (Exception) when (_stop.IsCancellationRequested) { return; }
            catch (SocketException) { continue; }
            StartThread(() => Serve(client));
        }
    }

    private void Serve(TcpClient client)
    {
        using var _ = client;
        var purpose = Purpose.Control;
        try
        {
            SetTimeout(client, HandshakeTimeout);
            using var channel = new SecureChannel(client.GetStream(), _code, initiator: false);
            purpose = (Purpose)channel.Read(maxLength: 1)[0];
            SetTimeout(client, purpose == Purpose.Control ? ControlTimeout : FileTimeout);
            switch (purpose)
            {
                case Purpose.Control:
                    _control?.Dispose(); // The peer reconnected, so the old session is dead.
                    RunSession(channel);
                    break;
                case Purpose.Push:
                    ReceiveFiles(channel);
                    break;
                case Purpose.Pull:
                    if (_waitingForPull.TryDequeue(out var paths)) SendFiles(channel, paths);
                    break;
            }
        }
        catch (Exception e)
        {
            if (_stop.IsCancellationRequested) return;
            if (purpose == Purpose.Control)
            {
                if (_control == null) StatusChanged?.Invoke(Explain(e));
            }
            else Notified?.Invoke("โอนไฟล์ไม่สำเร็จ: " + e.Message);
        }
    }

    private static string Explain(Exception e) => e switch
    {
        CryptographicException => "รหัสจับคู่ไม่ตรงกัน",
        OperationCanceledException => "อีกเครื่องไม่ตอบ ตรวจ IP และ Windows Firewall ของเครื่องนั้น",
        _ => "ยังไม่ได้เชื่อมต่อ: " + e.Message,
    };

    private void RunSession(SecureChannel channel)
    {
        lock (_sessionGate)
        {
            if (_stop.IsCancellationRequested) return;
            using var queue = new BlockingCollection<byte[]>();
            var writer = new Thread(() => WriteLoop(channel, queue)) { IsBackground = true, Priority = ThreadPriority.Highest };
            _control = channel;
            _queue = queue;
            try
            {
                writer.Start();
                if (Connects)
                {
                    queue.Add(Message.Create(MessageType.Layout, (int)_engine.Side));
                    _engine.Attach(Enqueue);
                }
                StatusChanged?.Invoke("เชื่อมต่อแล้ว");
                while (true) Dispatch(channel.Read());
            }
            finally
            {
                _control = null;
                _queue = null;
                _engine.Detach();
                queue.CompleteAdding();
                channel.Dispose();
                writer.Join();
                _waitingForPull.Clear();
            }
        }
    }

    private static void WriteLoop(SecureChannel channel, BlockingCollection<byte[]> queue)
    {
        try
        {
            while (!queue.IsCompleted)
            {
                // The ping also keeps the peer's read timeout from firing.
                channel.Write(queue.TryTake(out var message, 1000) ? message : Message.Create(MessageType.Ping));
                while (queue.TryTake(out message)) channel.Write(message); // Batch what is ready into one packet.
                channel.Flush();
            }
        }
        catch (Exception)
        {
            channel.Dispose(); // Ends the read loop, which reports the problem.
        }
    }

    private void Dispatch(byte[] message)
    {
        switch (Message.Type(message))
        {
            case MessageType.Ping:
                break;
            case MessageType.Layout when !Connects:
                _engine.Side = ((Side)(Message.Arg(message, 0) & 3)).Opposite();
                _engine.Attach(Enqueue);
                SideReceived?.Invoke(_engine.Side);
                break;
            case MessageType.Clipboard:
                ClipboardReceived?.Invoke(Message.Text(message));
                break;
            case MessageType.FilesReady when Connects:
                StartThread(PullFiles);
                break;
            default:
                _engine.Handle(message);
                break;
        }
    }

    private void PullFiles()
    {
        try
        {
            using var channel = Open(Purpose.Pull);
            ReceiveFiles(channel);
        }
        catch (Exception e)
        {
            Notified?.Invoke("รับไฟล์ไม่สำเร็จ: " + e.Message);
        }
    }

    private void SendFiles(SecureChannel channel, string[] paths)
    {
        FileTransfer.Send(channel, paths);
        Notified?.Invoke($"ส่งแล้ว {paths.Length} รายการ");
    }

    private void ReceiveFiles(SecureChannel channel)
    {
        string target = Sta.Run(Explorer.FolderUnderCursor).GetAwaiter().GetResult();
        int count = FileTransfer.Receive(channel, target).Count;
        Notified?.Invoke($"รับแล้ว {count} รายการ ไว้ที่ {target}");
    }
}
