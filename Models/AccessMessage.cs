namespace YFRemote.Server.Models;

// Kommt bei jedem Verbinden zuerst, damit der Client gesperrte Tabs ausblendet und ein Geraet ganz ohne
// Rechte einen Hinweis zeigt. MediaOnly lesen nur aeltere Clients, die einzelne Rechte nicht kennen.
public sealed record AccessMessage(bool MediaOnly, IReadOnlyList<string> Permissions)
{
    public AccessMessage(DevicePermissions permissions)
        : this(
            permissions != DevicePermissions.All,
            [.. Enum.GetValues<DevicePermissions>()
                .Where(permission => permission is not (DevicePermissions.None or DevicePermissions.All)
                    && permissions.HasFlag(permission))
                .Select(permission => permission.ToString().ToLowerInvariant())])
    {
    }

    public string Type => "access";
}
