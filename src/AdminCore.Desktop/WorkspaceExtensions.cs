using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using static AdminCore.Desktop.Atelier;

namespace AdminCore.Desktop;

internal sealed partial class WorkspaceView
{
    private sealed class Mount(ModuleInfo module, ShellExtension extension) : IDisposable
    {
        public ModuleInfo Module { get; } = module;
        public ShellExtension Definition { get; } = extension;
        public CancellationTokenSource Lifetime { get; } = new();
        public Button? Trigger { get; set; }
        public void Dispose() { Lifetime.Cancel(); Lifetime.Dispose(); }
    }

    private readonly Dictionary<string, Mount> mounts = new();
    private readonly StackPanel toolbarExtensions = Row(4);
    private Flyout? currentPopover;
    private Mount? popoverMount;

    private bool ReconcileExtensions()
    {
        bool Granted(string permission) => profile.IsAdmin || profile.Grants.Contains(permission);
        var next = entries.Where(m => m.Enabled && m.Available && Granted(m.Permission))
            .SelectMany(m => (m.ShellExtensions ?? []).Where(e => Granted(e.Permission))
                .Select(e => (Module: m, Extension: e))).ToDictionary(x => x.Extension.Id);
        bool changed = false, closePage = false;
        foreach (var (id, mount) in mounts.ToArray())
        {
            if (next.TryGetValue(id, out var found) && found.Module.Id == mount.Module.Id &&
                found.Module.Version == mount.Module.Version && found.Module.DesktopSha256 == mount.Module.DesktopSha256 &&
                found.Extension == mount.Definition) continue;
            if (popoverMount == mount) ClosePopover();
            if (selected == "@extension/" + id) closePage = true;
            if (mount.Trigger is not null) toolbarExtensions.Children.Remove(mount.Trigger);
            mount.Dispose();
            mounts.Remove(id);
            changed = true;
        }
        foreach (var (id, item) in next)
        {
            if (mounts.ContainsKey(id)) continue;
            var mount = new Mount(item.Module, item.Extension);
            mounts.Add(id, mount);
            changed = true;
            if (mount.Definition.Slot == "toolbar") MountTrigger(mount);
        }
        if (closePage) ShowHome();
        return changed;
    }

    private async void MountTrigger(Mount mount)
    {
        var definition = mount.Definition;
        var trigger = Button(definition.Title, "Extension-" + definition.Id, definition.Icon, "flat", true);
        mount.Trigger = trigger;
        toolbarExtensions.Children.Add(trigger);
        trigger.Click += async (_, _) => await OpenFromButton(mount);
        var token = mount.Lifetime.Token;
        try
        {
            var badge = await DesktopComponent.OpenAsync(session, mount.Module, Context(definition, "trigger"), token, globalTrigger: true);
            if (token.IsCancellationRequested) return;
            trigger.Content = Row(3, new Glyph(definition.Icon, 18), badge);
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) ToolTip.SetTip(trigger, ShellWindow.Friendly(error));
        }
    }

    private void AddExtensionLinks(StackPanel panel, string slot)
    {
        var list = Stack(5);
        foreach (var mount in mounts.Values.Where(m => m.Definition.Slot == slot))
        {
            var e = mount.Definition;
            var button = Button(e.Title, "Extension-" + e.Id, e.Icon, "directory");
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Click += async (_, _) => await OpenFromButton(mount);
            list.Children.Add(button);
        }
        if (list.Children.Count > 0) panel.Children.Add(Card(list, 10));
    }

    private static JsonElement Context(ShellExtension extension, string surface) =>
        JsonSerializer.SerializeToElement(new { extensionId = extension.Id, surface });

    private async Task OpenFromButton(Mount mount)
    {
        try { await OpenExtension(mount.Module.Id, mount.Definition.Id); }
        catch (Exception error) { if (!disposed) Report(feedback, ShellWindow.Friendly(error), true); }
    }

    private void ClosePopover()
    {
        currentPopover?.Hide();
        currentPopover = null;
        popoverMount = null;
    }

    private async Task OpenExtension(string moduleId, string id)
    {
        if (disposed || !mounts.TryGetValue(id, out var mount) || mount.Module.Id != moduleId)
            throw new InvalidOperationException("Розширення більше недоступне.");
        var definition = mount.Definition;
        if (definition.Presentation == "popover" && mount.Trigger is { } trigger)
        {
            if (popoverMount == mount && currentPopover?.IsOpen == true) { ClosePopover(); return; }
            ClosePopover();
            var lifetime = CancellationTokenSource.CreateLinkedTokenSource(mount.Lifetime.Token);
            var token = lifetime.Token;
            var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight, Content = Text("Завантаження…") };
            flyout.FlyoutPresenterClasses.Add("module-popover");
            flyout.Closed += (_, _) =>
            {
                lifetime.Cancel();
                lifetime.Dispose();
                if (currentPopover == flyout) { currentPopover = null; popoverMount = null; }
            };
            currentPopover = flyout;
            popoverMount = mount;
            flyout.ShowAt(trigger);
            try
            {
                var content = await DesktopComponent.OpenAsync(session, mount.Module, Context(definition, "content"), token);
                if (!token.IsCancellationRequested) flyout.Content = content;
            }
            catch (Exception error) { if (!token.IsCancellationRequested) flyout.Content = Text(ShellWindow.Friendly(error)); }
            return;
        }
        var before = revision;
        if (!await ConfirmNavigationAsync() || disposed || before != revision || !mounts.TryGetValue(id, out var current) || current != mount)
            return;
        var version = Page("@extension/" + id, $"{mount.Module.Name} / {definition.Title}", definition.Title);
        body.Content = null;
        Report(feedback, "Завантаження…");
        var scope = pageScope.Token;
        try
        {
            var content = await DesktopComponent.OpenAsync(session, mount.Module, Context(definition, "content"), scope);
            if (scope.IsCancellationRequested || revision != version) return;
            body.Content = content;
            Report(feedback, "");
        }
        catch (Exception error) { if (!scope.IsCancellationRequested) Report(feedback, ShellWindow.Friendly(error), true); }
    }
}
