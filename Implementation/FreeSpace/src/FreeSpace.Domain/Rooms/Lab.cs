using FreeSpace.Domain.Common;
using FreeSpace.Domain.Usage;

namespace FreeSpace.Domain.Rooms;

/// <summary>A laboratory (computer lab, physics lab, ...).</summary>
public sealed class Lab : Room
{
    public const int MaximumLabTypeLength = 64;

    public Lab(
        Guid id, string code, string building, int floor, int capacity, RoomStatus status,
        int defaultDurationMinutes, long version, string? labType, OccupancySession? currentSession = null)
        : base(id, code, building, floor, capacity, status, defaultDurationMinutes, version, currentSession)
    {
        LabType = Guard.OptionalText(labType, nameof(labType), MaximumLabTypeLength);
    }

    public string? LabType { get; private set; }

    public override RoomType RoomType => RoomType.Lab;

    /// <summary>Changes the lab kind; blank clears it, over-long text is rejected without changing anything.</summary>
    public void SetLabType(string? labType) => LabType = Guard.OptionalText(labType, nameof(labType), MaximumLabTypeLength);
}
