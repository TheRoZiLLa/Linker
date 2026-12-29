using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace MouseBridge;

internal sealed class MainForm : Form
{
    private readonly Config _config = Config.Load();
    private readonly InputEngine _engine;
    private readonly DragBadge _badge = new();
    private PeerLink? _link;
    private string? _lastClipboard;

    private readonly TextBox _code = new() { Dock = DockStyle.Fill, AccessibleName = "รหัสจับคู่" };
    private readonly TextBox _address = new() { Dock = DockStyle.Fill, AccessibleName = "IP ของอีกเครื่อง" };
    private readonly ComboBox _side = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "อีกเครื่องอยู่ด้าน" };
    private readonly CheckBox _autostart = new() { Text = "เริ่มพร้อม Windows และเชื่อมต่อเอง", AutoSize = true };
    private readonly Label _status = new() { AutoSize = true };
    private readonly NotifyIcon _tray = new() { Icon = SystemIcons.Application, Text = "MouseBridge", Visible = true };

    public MainForm()
    {
        _engine = new InputEngine(files => _link?.DropFiles(files)) { Side = _config.Side };
        _engine.CarryChanged += text => OnUi(() => _badge.Display(text));

        Text = "MouseBridge";
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        _side.Items.AddRange("ซ้าย", "ขวา", "บน", "ล่าง"); // Same order as Side.
        _side.SelectedIndex = (int)_config.Side;
        _address.Text = _config.PeerAddress;
        _address.TextChanged += (_, _) => UpdateSideEnabled();
        _code.Text = _config.GetCode();
        if (_code.Text == "") _code.Text = SecureChannel.NewCode();

        _autostart.Checked = Autostart.IsEnabled();

        var save = new Button { Text = "บันทึกและเริ่ม", AutoSize = true };
        save.Click += (_, _) => SaveAndRestart();
        AcceptButton = save;

        var table = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Padding = new Padding(12) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        AddRow(table, "IP เครื่องนี้", new Label { Text = LocalAddresses(), AutoSize = true });
        AddRow(table, "รหัสจับคู่ (ต้องเหมือนกัน)", _code);
        AddRow(table, "IP ของอีกเครื่อง", _address);
        AddRow(table, "", new Label { Text = "กรอก IP แค่เครื่องเดียว อีกเครื่องเว้นว่างไว้", AutoSize = true });
        AddRow(table, "อีกเครื่องอยู่ด้าน", _side);
        AddRow(table, "", _autostart);
        AddRow(table, "สถานะ", _status);
        AddRow(table, "", save);
        AddRow(table, "", new Label { Text = "ดึงกลับมาเครื่องนี้ทันที: Ctrl+Alt+F12", AutoSize = true });
        Controls.Add(table);
        UpdateSideEnabled();

        var menu = new ContextMenuStrip();
        menu.Items.Add("ตั้งค่า", null, (_, _) => ShowWindow());
        menu.Items.Add("ออก", null, (_, _) => Application.Exit());
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowWindow();

        _ = Handle; // Clipboard messages and BeginInvoke need a handle even while hidden.
        Native.AddClipboardFormatListener(Handle);
        _engine.InstallHooks();

        if (_config.GetCode() == "") ShowWindow();
        else StartLink();
    }

    private static void AddRow(TableLayoutPanel table, string label, Control control)
    {
        table.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 12, 3) });
        control.Margin = new Padding(3, control is Label ? 7 : 3, 3, 3);
        table.Controls.Add(control);
    }

    private static string LocalAddresses() => string.Join("\n",
        from adapter in NetworkInterface.GetAllNetworkInterfaces()
        where adapter.OperationalStatus == OperationalStatus.Up && adapter.GetIPProperties().GatewayAddresses.Count > 0
        from address in adapter.GetIPProperties().UnicastAddresses
        where address.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address.Address)
        select address.Address.ToString());

    // One machine decides the layout, so the two can never disagree.
    private void UpdateSideEnabled() => _side.Enabled = _address.Text.Trim() != "";

    private void ShowWindow()
    {
        Show();
        Activate();
    }

    private void SaveAndRestart()
    {
        if (!SecureChannel.IsValidCode(_code.Text))
        {
            MessageBox.Show(this, "รหัสจับคู่ไม่ถูกต้อง ให้คัดลอกรหัส 20 ตัวจากอีกเครื่อง", Text);
            return;
        }
        _config.PeerAddress = _address.Text.Trim();
        _config.Side = (Side)_side.SelectedIndex;
        _config.SetCode(_code.Text);
        _config.Save();
        StartLink();
        try
        {
            if (_autostart.Checked) Autostart.Enable();
            else Autostart.Disable();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            _autostart.Checked = Autostart.IsEnabled();
            MessageBox.Show(this, "ตั้งค่าเริ่มพร้อม Windows ไม่สำเร็จ: " + e.Message, Text);
        }
    }

    private void StartLink()
    {
        _link?.Dispose();
        _engine.Side = _config.Side;
        _link = new PeerLink(_config.PeerAddress, _config.GetCode(), _engine);
        _link.StatusChanged += status => OnUi(() => _status.Text = status);
        _link.Notified += text => OnUi(() => _tray.ShowBalloonTip(3000, "MouseBridge", text, ToolTipIcon.None));
        _link.ClipboardReceived += text => OnUi(() => SetClipboard(text));
        _link.SideReceived += side => OnUi(() =>
        {
            _side.SelectedIndex = (int)side;
            _config.Side = side;
            _config.Save();
        });
        try
        {
            _link.Start();
        }
        catch (SocketException e)
        {
            _status.Text = $"เปิดพอร์ต {PeerLink.Port} ไม่ได้: {e.Message}";
            ShowWindow();
        }
    }

    private void OnUi(Action action)
    {
        try { BeginInvoke(action); }
        catch (InvalidOperationException) { } // The window closed while the program was exiting.
    }

    private void SetClipboard(string text)
    {
        if (text == "") return;
        _lastClipboard = text; // Stops our own change from being sent back.
        try { Clipboard.SetText(text); }
        catch (ExternalException) { } // Another program holds the clipboard.
    }

    private void OnClipboardChanged()
    {
        try
        {
            // Password managers set this format to keep secrets out of clipboard tools.
            if (!Clipboard.ContainsText() || Clipboard.ContainsData("ExcludeClipboardContentFromMonitorProcessing")) return;
            string text = Clipboard.GetText();
            if (text == "" || text == _lastClipboard) return;
            _lastClipboard = text;
            _link?.SendClipboard(text);
        }
        catch (ExternalException) { } // Another program holds the clipboard.
    }

    protected override void WndProc(ref System.Windows.Forms.Message m)
    {
        if (m.Msg == Native.WM_CLIPBOARDUPDATE) OnClipboardChanged();
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _link?.Dispose();
            _engine.Dispose();
            _tray.Dispose();
            _badge.Dispose();
        }
        base.Dispose(disposing);
    }
}
