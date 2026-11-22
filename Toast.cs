using System.Security;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace ColorProfileKeeper;

/// <summary>
/// Windows toast notifications, which stay in Notification Center (tray balloon tips only pop up and are gone).
/// An unpackaged app needs an AppUserModelID registered under HKCU for Windows to name it, show its icon,
/// and keep its toasts. Kept in its own class so the WinRT projection only loads when a toast is shown.
/// </summary>
internal static class Toast
{
    private const string AppId = "ColorProfileKeeper";
    private static bool _registered;

    /// <summary>
    /// Shows a toast unless notifications are turned off for it in Windows (by the user, for this app or all apps,
    /// or by policy). Show itself doesn't throw when Windows drops a toast, so the notifier's setting is checked
    /// first. Throws if the toast machinery itself fails, so the caller can fall back to a balloon tip.
    /// </summary>
    /// <returns>Null if shown, otherwise the Windows setting that turned it off.</returns>
    public static string? Show(string title, string text)
    {
        EnsureRegistered();
        var notifier = ToastNotificationManager.CreateToastNotifier(AppId);
        // Any "disabled" setting is a choice made in Windows; a balloon tip would get round it.
        if (notifier.Setting != NotificationSetting.Enabled) return notifier.Setting.ToString();

        var xml = new XmlDocument();
        xml.LoadXml($"""
            <toast>
              <visual>
                <binding template="ToastGeneric">
                  <text>{SecurityElement.Escape(title)}</text>
                  <text>{SecurityElement.Escape(text)}</text>
                </binding>
              </visual>
            </toast>
            """);
        notifier.Show(new ToastNotification(xml));
        return null;
    }

    private static void EnsureRegistered()
    {
        if (_registered) return;

        // The icon has to be a file on disk; write the app icon out as a PNG next to the settings.
        string iconPath = Path.Combine(AppSettings.Folder, "toast-icon.png");
        if (!File.Exists(iconPath))
        {
            Directory.CreateDirectory(AppSettings.Folder);
            using var stream = typeof(Toast).Assembly.GetManifestResourceStream("app.ico")!;
            using var icon = new Icon(stream, 64, 64);
            using var bitmap = icon.ToBitmap();
            bitmap.Save(iconPath, System.Drawing.Imaging.ImageFormat.Png);
        }

        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppId}");
        key.SetValue("DisplayName", "Color Profile Keeper");
        key.SetValue("IconUri", iconPath);
        _registered = true;
    }
}
