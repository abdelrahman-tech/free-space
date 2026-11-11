using System.Text.RegularExpressions;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Usage;

namespace FreeSpace.Domain.Rooms;

/// <summary>Abstract bookable space with a live status, a QR code on its door and a default occupancy duration.</summary>
public abstract partial class Room
{
    public const int MaximumCodeLength = 32;
    public const int MaximumBuildingLength = 64;
    public const int MinimumFloor = -5;
    public const int MaximumFloor = 100;
    public const int MaximumCapacity = 5000;

    protected Room(
        Guid id,
        string code,
        string building,
        int floor,
        int capacity,
        RoomStatus status,
        int defaultDurationMinutes,
        long version,
        OccupancySession? currentSession)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        (Code, Building, Floor, Capacity, DefaultDurationMinutes) = ValidateDetails(code, building, floor, capacity, defaultDurationMinutes);
        if (!Enum.IsDefined(status))
            throw new DomainValidationException(nameof(status), "status is not a known room status.");
        if (version < 0)
            throw new DomainValidationException(nameof(version), "version cannot be negative.");
        if (currentSession is not null)
        {
            if (status != RoomStatus.Occupied)
                throw new DomainValidationException(nameof(currentSession), "Only an occupied room can have a current session.");
            EnsureUsableSession(currentSession);
        }

        Status = status;
        Version = version;
        CurrentSession = currentSession;
    }

    public Guid Id { get; }

    public string Code { get; private set; }

    public string Building { get; private set; }

    public int Floor { get; private set; }

    public int Capacity { get; private set; }

    public RoomStatus Status { get; private set; }

    public int DefaultDurationMinutes { get; private set; }

    /// <summary>Optimistic-lock counter, incremented on every status change.</summary>
    public long Version { get; private set; }

    public QRCode? QrCode { get; private set; }

    protected OccupancySession? CurrentSession { get; private set; }

    /// <summary>Discriminator persisted in <c>rooms.room_type</c>.</summary>
    public abstract RoomType RoomType { get; }

    public bool IsAvailable() => Status == RoomStatus.Available;

    /// <summary>Claims the room for an active session of this room. Throws <see cref="RoomNotAvailableException"/> if occupied.</summary>
    public void Occupy(OccupancySession session)
    {
        Guard.NotNull(session, nameof(session));
        if (!IsAvailable()) throw new RoomNotAvailableException(Id);
        EnsureUsableSession(session);
        Status = RoomStatus.Occupied;
        CurrentSession = session;
        Version++;
    }

    /// <summary>Frees the room. Releasing an already available room is a no-op (idempotent, UC-5 alternative flow 1a).</summary>
    public void Release()
    {
        if (IsAvailable()) return;
        Status = RoomStatus.Available;
        CurrentSession = null;
        Version++;
    }

    /// <summary>The session that currently occupies the room, or null when it is available (or the session was not loaded).</summary>
    public OccupancySession? GetCurrentSession() => CurrentSession;

    /// <summary>Edits descriptive fields atomically: nothing changes if any value is invalid.</summary>
    public void UpdateDetails(string code, string building, int floor, int capacity, int defaultDurationMinutes)
        => (Code, Building, Floor, Capacity, DefaultDurationMinutes) = ValidateDetails(code, building, floor, capacity, defaultDurationMinutes);

    /// <summary>Attaches the door QR code (composition 1:1); it must belong to this room and cannot be replaced silently.</summary>
    public void AttachQrCode(QRCode qrCode)
    {
        Guard.NotNull(qrCode, nameof(qrCode));
        if (qrCode.RoomId != Id)
            throw new DomainValidationException(nameof(qrCode), "QR code belongs to a different room.");
        if (QrCode is not null && QrCode.Id != qrCode.Id)
            throw new InvalidStateException("The room already has a QR code; regenerate it instead.");
        QrCode = qrCode;
    }

    private void EnsureUsableSession(OccupancySession session)
    {
        if (session.RoomId != Id)
            throw new DomainValidationException("session", "Session belongs to a different room.");
        if (!session.IsActive())
            throw new DomainValidationException("session", "Session is already closed.");
    }

    private static (string Code, string Building, int Floor, int Capacity, int Duration) ValidateDetails(
        string code, string building, int floor, int capacity, int defaultDurationMinutes)
        => (
            Guard.Matches(Guard.RequiredText(code, nameof(code), MaximumCodeLength), CodePattern(), nameof(code),
                "must start with a letter or digit and contain only letters, digits, spaces, '.', '_' or '-'"),
            Guard.RequiredText(building, nameof(building), MaximumBuildingLength),
            Guard.InRange(floor, MinimumFloor, MaximumFloor, nameof(floor)),
            Guard.InRange(capacity, 1, MaximumCapacity, nameof(capacity)),
            Guard.InRange(defaultDurationMinutes, OccupancySession.MinimumDurationMinutes, OccupancySession.MaximumDurationMinutes, nameof(defaultDurationMinutes)));

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 ._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
