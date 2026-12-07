namespace FreeSpace.Domain.Users;

/// <summary>Well-known permission codes seeded in the database (permissions.code).</summary>
public static class PermissionCodes
{
    public const string ViewRooms = "VIEW_ROOMS";
    public const string CheckIn = "CHECK_IN";
    public const string ManageUsers = "MANAGE_USERS";
    public const string ManageDevices = "MANAGE_DEVICES";
    public const string ManageRooms = "MANAGE_ROOMS";
    public const string ViewReports = "VIEW_REPORTS";

    /// <summary>Permissions granted to every new instructor by default.</summary>
    public static readonly IReadOnlyList<string> InstructorDefaults = [ViewRooms, CheckIn];

    /// <summary>Every permission; granted to administrators by default.</summary>
    public static readonly IReadOnlyList<string> All = [ViewRooms, CheckIn, ManageUsers, ManageDevices, ManageRooms, ViewReports];
}
