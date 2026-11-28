using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace AdminCore.Desktop;

internal sealed record LoginIdentity(string Server, string Username);
internal sealed record WindowLayout(int X, int Y, double Width, double Height, bool Maximized);
internal static class ClientPreferences
{
    internal static readonly string DirectoryName = Environment.GetEnvironmentVariable("ADMINCORE_DESKTOP_DATA") is { Length: > 0 } directory && Path.IsPathFullyQualified(directory)
        ? directory : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdminCore", "Desktop");
    public static T? Read<T>(string key) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(DirectoryName, key + ".json"))); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
    public static void Write<T>(string key, T value)
    {
        var destination = Path.Combine(DirectoryName, key + ".json");
        var pending = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(DirectoryName);
            File.WriteAllText(pending, JsonSerializer.Serialize(value));
            File.Move(pending, destination, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        finally { try { File.Delete(pending); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }
}

internal sealed class WorkWindow : Window
{
    private WindowLayout normal;
    private bool lastMaximized, ready, queued;

    public WorkWindow(DesktopApp app, ServerSession session, Heartbeat beat)
    {
        Title = "AdminCore";
        using var icon = AssetLoader.Open(new Uri("avares://AdminCore.Desktop/Assets/AdminCore.ico"));
        Icon = new WindowIcon(icon);
        MinWidth = 540;
        MinHeight = 440;
        var layout = ClientPreferences.Read<WindowLayout>("workspace");
        var position = new PixelPoint(layout?.X ?? 0, layout?.Y ?? 0);
        var display = (layout is null ? null : Screens.ScreenFromPoint(position)) ?? Screens.Primary;
        var bounds = display?.WorkingArea ?? new PixelRect(0, 0, 1366, 768);
        var scale = display?.Scaling ?? 1;
        double maxWidth = Math.Max(1, bounds.Width / scale - 16);
        double maxHeight = Math.Max(1, bounds.Height / scale - 42);
        MinWidth = Math.Min(MinWidth, maxWidth);
        MinHeight = Math.Min(MinHeight, maxHeight);
        Width = Math.Clamp(layout?.Width ?? 1220, MinWidth, maxWidth);
        Height = Math.Clamp(layout?.Height ?? 800, MinHeight, maxHeight);
        var frameW = Math.Min(bounds.Width, (int)Math.Ceiling((Width + 16) * scale));
        var frameH = Math.Min(bounds.Height, (int)Math.Ceiling((Height + 40) * scale));
        Position = layout is null ? new PixelPoint(bounds.X + (bounds.Width - frameW) / 2, bounds.Y + (bounds.Height - frameH) / 2)
            : new PixelPoint(Math.Clamp(position.X, bounds.X, bounds.Right - frameW), Math.Clamp(position.Y, bounds.Y, bounds.Bottom - frameH));
        WindowStartupLocation = WindowStartupLocation.Manual;
        normal = new WindowLayout(Position.X, Position.Y, Width, Height, false);
        if (OperatingSystem.IsWindows()) Win32Properties.AddWndProcHookCallback(this, ResizeHook);
        bool allowClose = false, closePending = false;
        var workspace = new WorkspaceView(this, session, beat, message => { allowClose = true; app.OpenLogin(null, message); });
        Content = workspace;
        Opened += (_, _) =>
        {
            ready = true;
            if (layout?.Maximized == true) WindowState = WindowState.Maximized;
            Remember();
        };
        SizeChanged += (_, _) => Remember();
        PositionChanged += (_, _) => Remember();
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) Remember(); };
        Closing += (_, e) =>
        {
            if (!allowClose && workspace.HasUnsavedChanges)
            {
                e.Cancel = true;
                if (closePending) return;
                closePending = true;
                Dispatcher.UIThread.Post(async () =>
                {
                    try
                    {
                        if (await workspace.ConfirmNavigationAsync()) { allowClose = true; Close(); }
                    }
                    finally { closePending = false; }
                });
                return;
            }
            Snapshot();
            ClientPreferences.Write("workspace", normal with { Maximized = lastMaximized });
        };
        Closed += (_, _) => { ready = false; workspace.Dispose(); session.Dispose(); };
    }

    private void Remember()
    {
        if (!ready || queued) return;
        queued = true;
        Dispatcher.UIThread.Post(() => { queued = false; Snapshot(); }, DispatcherPriority.Background);
    }
    private void Snapshot()
    {
        if (!ready || WindowState == WindowState.Minimized) return;
        lastMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal && ClientSize.Width >= MinWidth - 1 && ClientSize.Height >= MinHeight - 1)
            normal = new WindowLayout(Position.X, Position.Y, ClientSize.Width, ClientSize.Height, false);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out NativeRect rect);
    private NativeRect? startDrag;
    private nint ResizeHook(nint hwnd, uint message, nint direction, nint data, ref bool handled)
    {
        const uint enterMoveSize = 0x0231, exitMoveSize = 0x0232, sizing = 0x0214;
        if (message == enterMoveSize && GetWindowRect(hwnd, out var original)) startDrag = original;
        if (message == exitMoveSize) startDrag = null;
        if (message != sizing || startDrag is not { } anchor || data == 0 ||
            !GetWindowRect(hwnd, out var frame) || !GetClientRect(hwnd, out var client)) return 0;
        var proposed = Marshal.PtrToStructure<NativeRect>(data);
        var minWidth = (int)Math.Ceiling(MinWidth * RenderScaling) + frame.Right - frame.Left - client.Right;
        var minHeight = (int)Math.Ceiling(MinHeight * RenderScaling) + frame.Bottom - frame.Top - client.Bottom;
        var edge = (int)direction;
        if (edge is 1 or 4 or 7) { proposed.Right = anchor.Right; proposed.Left = Math.Min(proposed.Left, anchor.Right - minWidth); }
        if (edge is 2 or 5 or 8) { proposed.Left = anchor.Left; proposed.Right = Math.Max(proposed.Right, anchor.Left + minWidth); }
        if (edge is 3 or 4 or 5) { proposed.Bottom = anchor.Bottom; proposed.Top = Math.Min(proposed.Top, anchor.Bottom - minHeight); }
        if (edge is 6 or 7 or 8) { proposed.Top = anchor.Top; proposed.Bottom = Math.Max(proposed.Bottom, anchor.Top + minHeight); }
        Marshal.StructureToPtr(proposed, data, false);
        handled = true;
        return 1;
    }
}
