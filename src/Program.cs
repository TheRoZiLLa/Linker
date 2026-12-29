namespace MouseBridge;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var single = new Mutex(true, "MouseBridge.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("MouseBridge เปิดอยู่แล้ว ดูไอคอนที่ system tray", "MouseBridge");
            return;
        }
        ApplicationConfiguration.Initialize();
        using var form = new MainForm();
        Application.Run();
    }
}
