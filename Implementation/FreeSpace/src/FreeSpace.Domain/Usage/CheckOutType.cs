namespace FreeSpace.Domain.Usage;

/// <summary>How an occupancy session ended.</summary>
public enum CheckOutType
{
    /// <summary>The instructor checked out (UC-4).</summary>
    Manual = 1,

    /// <summary>The system timer ended the session at its expected end (UC-5).</summary>
    Auto = 2,
}
