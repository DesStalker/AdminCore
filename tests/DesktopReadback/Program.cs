using System.Diagnostics;
using AdminCore.Desktop;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

// Older AdminCore servers acknowledge creation with an empty 201. Exercise the actual editor
// with delayed readback, keeping both the fixture HTTP endpoint and the headless surface local.
internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["unread-write"])
        {
            UnreadWrite.Run();
            return;
        }
        int writes = 0, failedReads = 0, allowRead = 0;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var api = builder.Build();
        api.MapGet("/api/admin/groups", () => Array.Empty<object>());
        api.MapGet("/api/admin/modules", () => Array.Empty<object>());
        api.MapGet("/api/settings", () => new { platformName = "QA" });
        api.MapGet("/api/admin/access", () => new { restricted = false });
        api.MapPost("/api/admin/users", () =>
        {
            Interlocked.Increment(ref writes);
            return Results.StatusCode(201);
        });
        api.MapGet("/api/admin/users", () =>
        {
            if (Volatile.Read(ref writes) == 0) return Results.Json(Array.Empty<object>());
            if (Volatile.Read(ref allowRead) == 0)
            {
                Interlocked.Increment(ref failedReads);
                return Results.StatusCode(503);
            }
            return Results.Json(new[] { new { username = "saved-qa", displayName = "Тест",
                isAdmin = false, active = true, revision = 1, permissions = Array.Empty<string>(),
                groupIds = Array.Empty<string>(), workplace = "", contact = "", notes = "" } });
        });
        api.StartAsync().GetAwaiter().GetResult();
        try
        {
            Environment.SetEnvironmentVariable("ADMINCORE_DESKTOP_DATA", Path.Combine(Path.GetTempPath(), "AdminCoreReadback-" + Guid.NewGuid()));
            AppBuilder.Configure<DesktopApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).WithInterFont().SetupWithoutStarting();
            var owner = new Window { Width = 700, Height = 560 };
            owner.Show();
            // Use the normal admin-panel entry point without changing production type visibility.
            var assembly = typeof(DesktopApp).Assembly;
            using var session = (IDisposable)Activator.CreateInstance(assembly.GetType("AdminCore.Desktop.ServerSession", true)!, api.Urls.Single())!;
            var panel = assembly.GetType("AdminCore.Desktop.AdminPanel", true)!;
            var open = (Task<Control>)panel.GetMethod("OpenAsync")!.Invoke(null, [session, owner])!;
            Wait(() => open.IsCompleted, "opening admin editor");
            owner.Content = open.GetAwaiter().GetResult();
            owner.UpdateLayout();

            // No users were returned, so the catalog opens the account creation form.
            Find<TextBox>("AdminUserLogin").Text = "saved-qa";
            Find<TextBox>("AdminUserDisplayName").Text = "Тест";
            Find<TextBox>("AdminUserPassword").Text = Guid.NewGuid().ToString();
            Wait(() => Find<TextBlock>("AdminUserPending").Text?.EndsWith("3") == true, "three unsaved fields");
            Click("AdminUserSave");
            Wait(() => Volatile.Read(ref failedReads) == 1 && Find<TextBlock>("AdminUserError").IsEffectivelyVisible, "failed read after create");
            if (!Find<TextBlock>("AdminUserPending").Text!.Contains("Запис збережено") ||
                Find<Button>("AdminUserDiscard").IsEnabled || Find<Button>("AdminUserSave").IsEnabled == false ||
                owner.GetVisualDescendants().OfType<TextBox>().Any(t => t.PasswordChar != '\0' && t.IsEffectivelyVisible))
                throw new InvalidOperationException("A committed create still appears editable or unsaved.");

            void AttemptNavigation() => Find<TabControl>("AdminTabs").SelectedIndex = 1;
            AttemptNavigation();
            Wait(() => Volatile.Read(ref failedReads) == 2 && Find<TextBlock>("AdminUserError").IsEffectivelyVisible, "failed navigation read");
            if (Find<TabControl>("AdminTabs").SelectedIndex != 0 || writes != 1)
                throw new InvalidOperationException("The editor left the account or repeated its write after a failed read.");
            Volatile.Write(ref allowRead, 1);
            AttemptNavigation();
            Wait(() => Find<TabControl>("AdminTabs").SelectedIndex == 1, "navigation after successful read");
            Find<TabControl>("AdminTabs").SelectedIndex = 0;
            Wait(() => Find<TextBox>("AdminUserLogin").Text == "saved-qa", "reloaded account");
            if (!Find<TextBox>("AdminUserLogin").IsReadOnly || Find<Button>("AdminUserSave").IsEnabled || writes != 1)
                throw new InvalidOperationException("Expected one committed POST and a clean saved account.");
            owner.Close();
            Console.WriteLine("PASS Avalonia Headless: empty 201, failed read, failed navigation read, successful read-only retry, one POST.");

            T Find<T>(string id) where T : Control => owner.GetVisualDescendants().OfType<T>()
                .Single(c => AutomationProperties.GetAutomationId(c) == id);
            void Click(string id) => Find<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        finally { api.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private static void Wait(Func<bool> predicate, string step)
    {
        var watch = Stopwatch.StartNew();
        do
        {
            Dispatcher.UIThread.RunJobs();
            if (predicate()) return;
            Thread.Sleep(10);
        } while (watch.Elapsed < TimeSpan.FromSeconds(15));
        throw new TimeoutException(step);
    }
}
