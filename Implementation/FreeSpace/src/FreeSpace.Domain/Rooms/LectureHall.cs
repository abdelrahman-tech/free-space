using FreeSpace.Domain.Usage;

namespace FreeSpace.Domain.Rooms;

/// <summary>A lecture hall or amphitheater.</summary>
public sealed class LectureHall : Room
{
    public LectureHall(
        Guid id, string code, string building, int floor, int capacity, RoomStatus status,
        int defaultDurationMinutes, long version, bool isAmphitheater, OccupancySession? currentSession = null)
        : base(id, code, building, floor, capacity, status, defaultDurationMinutes, version, currentSession)
    {
        IsAmphitheater = isAmphitheater;
    }

    public bool IsAmphitheater { get; private set; }

    public override RoomType RoomType => RoomType.LectureHall;

    public void SetAmphitheater(bool isAmphitheater) => IsAmphitheater = isAmphitheater;
}
