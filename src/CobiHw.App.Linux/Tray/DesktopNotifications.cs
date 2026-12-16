using CobiHw.Presentation;
using Tmds.DBus.Protocol;

namespace CobiHw.App.Linux.Tray;

/// <summary>
/// The desktop's notifications (<c>org.freedesktop.Notifications</c> on the session bus), the counterpart of the tray
/// balloon on Windows. Xfce, GNOME, KDE, Cinnamon and MATE all run a service for it.
/// </summary>
/// <remarks>
/// Best effort, like the balloon: without a session bus or a notification service nothing shows, and nothing fails.
/// </remarks>
internal static class DesktopNotifications
{
    private const string Service = "org.freedesktop.Notifications";
    private const string ObjectPath = "/org/freedesktop/Notifications";
    // Notify(app name, replaces id, icon, summary, body, actions, hints, timeout).
    private const string NotifySignature = "susssasa{sv}i";
    // Icons from the freedesktop icon naming spec, which every icon theme has; the same two Windows uses.
    private const string InformationIcon = "dialog-information";
    private const string WarningIcon = "dialog-warning";
    // The desktop decides how long it stays.
    private const int DesktopTimeout = -1;

    /// <summary>Shows a notification.</summary>
    /// <param name="title">Title.</param>
    /// <param name="text">Message.</param>
    /// <param name="isError">Uses the warning icon.</param>
    public static async Task ShowAsync(string title, string text, bool isError)
    {
        try
        {
            DBusConnection connection = DBusConnection.Session;
            MessageBuffer message;

            using (MessageWriter writer = connection.GetMessageWriter())
            {
                writer.WriteMethodCallHeader(Service, ObjectPath, Service, "Notify", NotifySignature);
                writer.WriteString(AppInfo.Name);
                writer.WriteUInt32(0);
                writer.WriteString(isError ? WarningIcon : InformationIcon);
                writer.WriteString(title);
                writer.WriteString(text);
                writer.WriteArray(Array.Empty<string>());
                writer.WriteDictionaryEnd(writer.WriteDictionaryStart());
                writer.WriteInt32(DesktopTimeout);
                message = writer.CreateMessage();
            }

            await connection.CallMethodAsync(message);
        }
        catch (DBusExceptionBase)
        {
            // No session bus, or nothing answers for notifications.
        }
    }
}
