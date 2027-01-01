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
        NotificationSetting setting;
        try { setting = notifier.Setting; }
        // "Element not found": Windows can't report the setting for an app without a Start menu shortcut (a build run
        // straight from bin\, before the installer adds one). The toast itself still shows, so go ahead.
        catch (System.Runtime.InteropServices.COMException ex) when (ex.HResult == unchecked((int)0x80070490))
        {
            setting = NotificationSetting.Enabled;
        }
        if (setting != NotificationSetting.Enabled) return setting.ToString();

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

        // The icon has to be a file on disk; write the app icon out as a PNG next to the settings. Written once per run,
        // so it follows the icon when the app is updated.
        string iconPath = Path.Combine(AppSettings.Folder, "toast-icon.png");
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            using var stream = typeof(Toast).Assembly.GetManifestResourceStream("app.ico")!;
            using var icon = new Icon(stream, 64, 64);
            using var bitmap = icon.ToBitmap();
            bitmap.Save(iconPath, System.Drawing.Imaging.ImageFormat.Png);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            Log.Write($"Could not write the notification icon ({ex.Message}); keeping the old one.");
        }

        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppId}");
        key.SetValue("DisplayName", "Color Profile Keeper");
        key.SetValue("IconUri", iconPath);
        _registered = true;
    }
}
