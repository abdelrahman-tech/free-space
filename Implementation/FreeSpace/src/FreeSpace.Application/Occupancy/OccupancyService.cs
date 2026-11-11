using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Application.Devices;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;

namespace FreeSpace.Application.Occupancy;

/// <summary>UC-3, UC-4, UC-5: claim and free rooms.</summary>
public sealed class OccupancyService(
    DeviceService deviceService,
    IRoomRepository rooms,
    IOccupancyRepository occupancy,
    IRoomStatusPublisher publisher,
    TimeProvider clock)
{
    /// <summary>Verifies the signed scan, then occupies the room behind <paramref name="qrToken"/> for its default duration.</summary>
    public async Task<OccupancySession> CheckInAsync(
        Actor actor, string? qrToken, Guid deviceId, Guid challengeId, byte[]? signature, CancellationToken cancellationToken)
    {
        actor.RequireUserType(UserType.Instructor);
        actor.Require(PermissionCodes.CheckIn);
        if (string.IsNullOrWhiteSpace(qrToken))
            throw new DomainValidationException(nameof(qrToken), "qrToken is required.");
        if (signature is not { Length: > 0 })
            throw new DomainValidationException(nameof(signature), "signature is required.");
        string token = qrToken.Trim();

        if (!await deviceService.VerifyScanAsync(actor, deviceId, challengeId, token, signature, cancellationToken))
            throw new ForbiddenException("Device verification failed.");

        Room room = await rooms.FindByQrTokenAsync(token, cancellationToken) ?? throw new NotFoundException("This QR code is not recognised.");
        if (room.QrCode is not { } qrCode || !qrCode.Matches(token))
            throw new NotFoundException("This QR code is not recognised.");

        if (await occupancy.FindActiveByInstructorAsync(actor.UserId, cancellationToken) is not null)
            throw new ConflictException("You are already checked in to a room. Check out first.");
        if (!room.IsAvailable())
            throw new RoomNotAvailableException(room.Id);

        DateTimeOffset now = clock.GetUtcNow();
        OccupancySession session = OccupancySession.Start(room.Id, actor.UserId, deviceId, now, room.DefaultDurationMinutes);
        await occupancy.OpenAsync(session, cancellationToken); // atomic: the database arbitrates a simultaneous claim
        room.Occupy(session);
        publisher.Broadcast(room, now);
        return session;
    }

    /// <summary>Ends the caller's active session now and frees the room.</summary>
    public async Task<OccupancySession> CheckOutAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireUserType(UserType.Instructor); // no CHECK_IN needed: a revoked permission must never trap someone in a room
        OccupancySession session = await occupancy.FindActiveByInstructorAsync(actor.UserId, cancellationToken)
            ?? throw new NotFoundException("You are not checked in to any room.");
        await CloseAndReleaseAsync(session, CheckOutType.Manual, clock.GetUtcNow(), cancellationToken);
        return session;
    }

    /// <summary>Administrative check-out used when an account is removed. Returns false when the instructor was not checked in.</summary>
    public async Task<bool> ForceCheckOutAsync(Guid instructorId, CancellationToken cancellationToken)
    {
        OccupancySession? session = await occupancy.FindActiveByInstructorAsync(instructorId, cancellationToken);
        return session is not null
               && await CloseAndReleaseAsync(session, CheckOutType.Manual, clock.GetUtcNow(), cancellationToken);
    }

    /// <summary>
    /// UC-5: closes an expired session at its expected end time. Idempotent: returns false (and changes nothing) when the
    /// session is not expired yet or was already closed by someone else.
    /// </summary>
    public async Task<bool> AutoCheckoutAsync(OccupancySession session, CancellationToken cancellationToken)
    {
        Guard.NotNull(session, nameof(session));
        if (!session.IsExpired(clock.GetUtcNow())) return false;
        return await CloseAndReleaseAsync(session, CheckOutType.Auto, session.ExpectedEndTime, cancellationToken);
    }

    /// <summary>The caller's active session together with its room, or null.</summary>
    public async Task<(OccupancySession Session, Room Room)?> GetActiveSessionAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireUserType(UserType.Instructor);
        OccupancySession? session = await occupancy.FindActiveByInstructorAsync(actor.UserId, cancellationToken);
        if (session is null) return null;
        Room? room = await rooms.FindByIdAsync(session.RoomId, cancellationToken);
        return room is null ? null : (session, room);
    }

    private async Task<bool> CloseAndReleaseAsync(OccupancySession session, CheckOutType type, DateTimeOffset closedAt, CancellationToken cancellationToken)
    {
        session.Close(type, closedAt);
        if (!await occupancy.CloseAsync(session, cancellationToken))
        {
            if (type == CheckOutType.Manual)
                throw new NotFoundException("You are not checked in to any room."); // the timer won the race
            return false;
        }

        if (await rooms.FindByIdAsync(session.RoomId, cancellationToken) is { } room)
        {
            room.Release();
            publisher.Broadcast(room, clock.GetUtcNow());
        }
        return true;
    }
}
