namespace FreeSpace.Domain.Rooms;

/// <summary>Real-time state of a room (FR-2).</summary>
public enum RoomStatus
{
    Available = 1,
    Occupied = 2,
}

/// <summary>Discriminator for the Room inheritance hierarchy (stored in rooms.room_type).</summary>
public enum RoomType
{
    LectureHall = 1,
    Lab = 2,
}
