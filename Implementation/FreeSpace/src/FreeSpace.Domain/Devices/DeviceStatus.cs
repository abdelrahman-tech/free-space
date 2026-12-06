namespace FreeSpace.Domain.Devices;

/// <summary>Approval lifecycle of an enrolled device (devices.status).</summary>
public enum DeviceStatus
{
    /// <summary>Enrolled by the instructor, awaiting administrator review.</summary>
    Pending = 1,

    /// <summary>Approved by an administrator; may sign scans.</summary>
    Approved = 2,

    /// <summary>Permanently disabled.</summary>
    Revoked = 3,
}
