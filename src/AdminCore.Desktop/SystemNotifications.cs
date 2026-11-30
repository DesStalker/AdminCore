using System.Security.Cryptography;
using System.Text;
#if WINDOWS
using Microsoft.Toolkit.Uwp.Notifications;
using Windows.UI.Notifications;
#endif

namespace AdminCore.Desktop;

internal static class SystemNotifications
{
    private static bool published;
    public static void Clear()
    {
#if WINDOWS
        if (!published) return;
        try { ToastNotificationManagerCompat.History.Clear(); }
        catch (System.Runtime.InteropServices.COMException) { }
        published = false;
#endif
    }

    public static void Show(string moduleId, string id, string title, string message)
    {
#if WINDOWS
        // The compat notifier registers the current unpackaged executable with Windows.
        var content = new ToastContentBuilder().AddText(title).AddText(message).GetToastContent();
        var toast = new ToastNotification(content.GetXml())
        {
            Group = Key(moduleId),
            Tag = Key(id),
            ExpirationTime = DateTimeOffset.UtcNow.AddHours(12)
        };
        ToastNotificationManagerCompat.CreateToastNotifier().Show(toast);
        published = true;
#endif
    }

    // Windows notification tag/group lengths are limited on earlier supported builds.
    private static string Key(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];
}
