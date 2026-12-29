namespace MouseBridge;

/// <summary>Follows the cursor with the names of the files being dragged from the other machine.</summary>
internal sealed class DragBadge : Form
{
    private const int CursorGap = 18;
    private readonly Label _text = new() { AutoSize = true, UseMnemonic = false, MaximumSize = new Size(420, 0), Margin = new Padding(0, 5, 8, 5) };
    private readonly System.Windows.Forms.Timer _follow = new() { Interval = 15 };

    public DragBadge()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = new Font("Segoe UI", 10);
        BackColor = SystemColors.Highlight;
        ForeColor = SystemColors.HighlightText;
        Opacity = 0.92;
        var icon = new Label
        {
            Text = "\uE8A5", // Document
            Font = new Font("Segoe Fluent Icons", 11),
            AutoSize = true,
            Margin = new Padding(6, 6, 2, 5),
        };
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        row.Controls.AddRange([icon, _text]);
        Controls.Add(row);
        _follow.Tick += (_, _) => Follow();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int topMost = 0x8, transparent = 0x20, toolWindow = 0x80, layered = 0x80000, noActivate = 0x08000000;
            var p = base.CreateParams;
            // Clicks and the drop-target lookup must go to the window below.
            p.ExStyle |= topMost | transparent | toolWindow | layered | noActivate;
            return p;
        }
    }

    /// <param name="text">Empty hides the badge.</param>
    public void Display(string text)
    {
        _follow.Enabled = text != "";
        if (text == "")
        {
            Hide();
            return;
        }
        _text.Text = text;
        Follow();
        Show();
    }

    private void Follow()
    {
        if (!Native.TryGetCursor(out var cursor)) return;
        var screen = Native.NearestMonitor(cursor);
        // Flip to the other side of the cursor near the right and bottom edges.
        int x = cursor.X + CursorGap + Width <= screen.Right ? cursor.X + CursorGap : cursor.X - CursorGap - Width;
        int y = cursor.Y + CursorGap + Height <= screen.Bottom ? cursor.Y + CursorGap : cursor.Y - CursorGap - Height;
        Location = new Point(x, y);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _follow.Dispose();
        base.Dispose(disposing);
    }
}
