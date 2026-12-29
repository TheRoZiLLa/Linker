using System.Runtime.InteropServices;

namespace MouseBridge;

/// <summary>
/// Asks File Explorer about its windows. Windows blocks real drag and drop into an elevated program,
/// so we read the selection and the target folder instead. Call on an STA thread.
/// </summary>
internal static class Explorer
{
    private static readonly Guid ShellBrowserId = new("000214E2-0000-0000-C000-000000000046");

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(in Guid service, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IOleWindow? window);
    }

    // IShellBrowser starts with the methods of IOleWindow; the window handle is all we need.
    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleWindow
    {
        [PreserveSig]
        int GetWindow(out nint hwnd);
    }

    private static bool IsDesktop(nint window) => Native.ClassName(window) is "Progman" or "WorkerW";

    /// <summary>
    /// Only the foreground window: the Esc that cancels the drag goes there.
    /// </summary>
    public static bool CanDragFrom(nint window)
    {
        nint foreground = Native.GetForegroundWindow();
        return IsDesktop(window) ? IsDesktop(foreground)
            : window == foreground && Native.ClassName(window) == "CabinetWClass";
    }

    public static string[] SelectedPaths(nint window)
    {
        dynamic? view = FindView(window);
        if (view == null) return [];
        var paths = new List<string>();
        foreach (dynamic item in view.SelectedItems())
        {
            string path = item.Path;
            if (Path.Exists(path)) paths.Add(path); // Skips "This PC" and other virtual items.
        }
        return [.. paths];
    }

    /// <summary>The folder open under the cursor, or the desktop folder.</summary>
    public static string FolderUnderCursor()
    {
        if (Native.TryGetCursor(out var cursor))
        {
            nint window = Native.RootWindowAt(cursor);
            if (Native.ClassName(window) == "CabinetWClass" && FindView(window) is { } view)
            {
                string path = view.Folder.Self.Path;
                if (Directory.Exists(path)) return path;
            }
        }
        return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    }

    private static dynamic? FindView(nint window)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        dynamic windows = shell.Windows()!;
        if (IsDesktop(window))
        {
            object location = 0, root = Type.Missing;
            int hwnd = 0;
            const int desktop = 8, needDispatch = 1;
            return windows.FindWindowSW(ref location, ref root, desktop, ref hwnd, needDispatch)?.Document;
        }

        // Every tab is listed under the same window. The active tab is the first child.
        nint activeTab = Native.FindWindowExW(window, 0, "ShellTabWindowClass", null);
        foreach (dynamic? candidate in (System.Collections.IEnumerable)windows)
        {
            if (candidate is null || (nint)(long)candidate.HWND != window) continue;
            if (((IServiceProvider)candidate).QueryService(ShellBrowserId, ShellBrowserId, out var tab) == 0
                && tab!.GetWindow(out nint hwnd) == 0 && hwnd == activeTab)
                return candidate.Document;
        }
        return null;
    }
}

internal static class Sta
{
    /// <summary>Runs on a new STA thread, which the shell's COM objects need.</summary>
    public static Task<T> Run<T>(Func<T> work)
    {
        var result = new TaskCompletionSource<T>();
        var thread = new Thread(() =>
        {
            try { result.SetResult(work()); }
            catch (Exception e) { result.SetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }
}
