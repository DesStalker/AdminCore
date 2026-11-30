using System.Text.Json;
using AdminCore.Desktop;
using AdminCore.Desktop.Contracts;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Notifications.Desktop;

// A component regression for the interval between clicking and the server's write acknowledgement.
internal static class UnreadWrite
{
    public static void Run()
    {
        Environment.SetEnvironmentVariable("ADMINCORE_DESKTOP_DATA", Path.Combine(Path.GetTempPath(), "ac-unread-test-" + Guid.NewGuid()));
        AppBuilder.Configure<DesktopApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).WithInterFont().SetupWithoutStarting();
        using var scope = new CancellationTokenSource();
        var client = new ControlledWrite(scope.Token);
        var trigger = new Button { Content = "Bell" };
        var window = new Window { Width = 510, Height = 400, Content = new StackPanel
            { Children = { trigger, new Button { Content = "Other workspace action" } } } };
        window.Show(); window.UpdateLayout(); trigger.Focus();
        var popover = new Flyout { Content = new TextBlock { Text = "Loading" } };
        popover.ShowAt(trigger);
        var view = new NotificationsView().CreateView(client);
        popover.Content = view;
        string single = "NotificationRead-" + client.Id;
        Button? ButtonById(string id) => view.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b => AutomationProperties.GetAutomationId(b) == id);
        void Click(string id) => (ButtonById(id) ?? throw new InvalidOperationException("Missing " + id))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Sync() { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); view.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        try
        {
            Sync();
            if (window.FocusManager?.GetFocusedElement() != ButtonById("NotificationsClose"))
                throw new InvalidOperationException("Asynchronously mounted popover did not receive focus.");
            foreach (string button in new[] { single, "NotificationsReadAll" })
            {
                client.Pending = new();
                Click(button); Sync();
                if (ButtonById(single) is null || !client.Submitted)
                    throw new InvalidOperationException("An unread row disappeared before acknowledgement.");
                client.Pending.SetException(new HttpRequestException("QA write refused")); Sync();
                if (ButtonById(single) is null || !view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "QA write refused" && t.IsEffectivelyVisible))
                    throw new InvalidOperationException("Failed write removed the row or concealed the error.");
            }
            client.Pending = new();
            for (int i = 0; i < 8 && window.FocusManager?.GetFocusedElement() != ButtonById(single); i++)
            {
                window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                Sync();
                if (window.FocusManager?.GetFocusedElement() is not Control focused || !view.IsVisualAncestorOf(focused))
                    throw new InvalidOperationException("Tab moved focus outside the unread popover.");
            }
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Sync();
            if (!client.Submitted) throw new InvalidOperationException("Space did not activate the focused check.");
            client.Pending.SetResult(true); Sync();
            if (ButtonById(single) != null || !view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Немає нових сповіщень"))
                throw new InvalidOperationException("Confirmed retry did not clear the unread popover.");
            Console.WriteLine("PASS Avalonia Headless: pending and failed individual/all writes retain the row, display the error, and allow a successful keyboard retry using Space.");
        }
        finally { scope.Cancel(); window.Close(); }
    }

    private sealed class ControlledWrite(CancellationToken lifetime) : IModuleClient
    {
        public string Id { get; } = Guid.NewGuid().ToString();
        public JsonElement? Context => JsonSerializer.SerializeToElement(new { extensionId = "notifications.bell", surface = "content" });
        public CancellationToken Lifetime => lifetime;
        public TaskCompletionSource<bool> Pending { get; set; } = new();
        public bool Submitted { get; private set; }
        private bool read;

        public async Task<T> InvokeAsync<T>(string operation, object? arguments = null, CancellationToken cancellationToken = default)
        {
            object result;
            if (operation == "list")
            {
                var items = new[] { new { id = Id, source = "example", kind = "assigned", title = "Тест",
                    objectId = "12", personal = true, importance = "normal", occurredAt = DateTimeOffset.UnixEpoch, read = false } };
                result = new { items = read ? [] : items, unread = read ? 0 : 1, total = read ? 0 : 1 };
            }
            else if (operation is "read" or "read-all")
            {
                Submitted = true;
                try { read = await Pending.Task.WaitAsync(cancellationToken); }
                finally { Submitted = false; }
                result = new { read };
            }
            else throw new InvalidOperationException(operation);
            return JsonSerializer.SerializeToElement(result).Deserialize<T>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        }
    }
}
