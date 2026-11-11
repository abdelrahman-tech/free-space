using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Users;

namespace FreeSpace.Application.Rooms;

/// <summary>Input for creating or updating a room. <see cref="RoomType"/> cannot change on update.</summary>
public sealed record RoomData(
    RoomType RoomType,
    string Code,
    string Building,
    int Floor,
    int Capacity,
    int DefaultDurationMinutes,
    bool IsAmphitheater = false,
    string? LabType = null);

/// <summary>Where the printed QR codes point: <c>{PublicBaseUrl}/scan.html?t=…</c>. A bad URL fails at start-up, not on the first new room.</summary>
public sealed record RoomOptions(string PublicBaseUrl)
{
    public string PublicBaseUrl { get; init; } = QRCode.NormalizeBaseUrl(PublicBaseUrl);
}

/// <summary>UC-2 (browse rooms) and UC-9 (manage rooms and QR codes).</summary>
public sealed class RoomService(
    IRoomRepository rooms,
    IRoomStatusQuery statusQuery,
    IRoomStatusPublisher publisher,
    TimeProvider clock,
    RoomOptions options)
{
    public async Task<IReadOnlyList<RoomStatusView>> ListRoomsAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ViewRooms);
        IReadOnlyList<RoomStatusView> all = await statusQuery.ListAsync(cancellationToken);
        return all.OrderBy(room => room.Building, StringComparer.OrdinalIgnoreCase)
                  .ThenBy(room => room.Floor)
                  .ThenBy(room => room.Code, StringComparer.OrdinalIgnoreCase)
                  .ToList();
    }

    public async Task<IReadOnlyList<RoomStatusView>> ListAvailableRoomsAsync(Actor actor, CancellationToken cancellationToken)
        => (await ListRoomsAsync(actor, cancellationToken)).Where(room => room.Status == RoomStatus.Available).ToList();

    /// <summary>Creates the room together with its QR code (composition 1:1) in one repository call.</summary>
    public async Task<Room> CreateRoomAsync(Actor actor, RoomData data, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageRooms);
        Guard.NotNull(data, nameof(data));
        if (await rooms.FindByCodeAsync(data.Code?.Trim() ?? string.Empty, cancellationToken) is not null)
            throw new ConflictException($"A room with code {data.Code!.Trim()} already exists.");

        DateTimeOffset now = clock.GetUtcNow();
        Guid roomId = Guid.CreateVersion7();
        Room room = data.RoomType switch
        {
            RoomType.LectureHall => new LectureHall(roomId, data.Code!, data.Building, data.Floor, data.Capacity, RoomStatus.Available,
                data.DefaultDurationMinutes, 0, data.IsAmphitheater),
            RoomType.Lab => new Lab(roomId, data.Code!, data.Building, data.Floor, data.Capacity, RoomStatus.Available,
                data.DefaultDurationMinutes, 0, data.LabType),
            _ => throw new DomainValidationException(nameof(data.RoomType), "RoomType is not a known room type."),
        };
        room.AttachQrCode(QRCode.Generate(room.Id, options.PublicBaseUrl, now));
        await rooms.AddAsync(room, cancellationToken);
        publisher.Broadcast(room, now);
        return room;
    }

    /// <summary>One room including its QR code, for the administrator's edit form.</summary>
    public async Task<Room> GetRoomAsync(Actor actor, Guid roomId, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageRooms);
        return await FindRoomAsync(roomId, cancellationToken);
    }

    public async Task<Room> UpdateRoomAsync(Actor actor, Guid roomId, RoomData data, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageRooms);
        Guard.NotNull(data, nameof(data));
        Room room = await FindRoomAsync(roomId, cancellationToken);
        if (data.RoomType != room.RoomType)
            throw new DomainValidationException(nameof(data.RoomType), "The room type cannot be changed.");

        Room? sameCode = await rooms.FindByCodeAsync(data.Code?.Trim() ?? string.Empty, cancellationToken);
        if (sameCode is not null && sameCode.Id != room.Id)
            throw new ConflictException($"A room with code {data.Code!.Trim()} already exists.");

        // Validate everything before mutating anything, so a bad lab type cannot leave a half-updated room behind.
        room.UpdateDetails(data.Code!, data.Building, data.Floor, data.Capacity, data.DefaultDurationMinutes);
        switch (room)
        {
            case LectureHall hall: hall.SetAmphitheater(data.IsAmphitheater); break;
            case Lab lab: lab.SetLabType(data.LabType); break;
        }
        await rooms.UpdateAsync(room, cancellationToken);
        publisher.Broadcast(room, clock.GetUtcNow());
        return room;
    }

    /// <summary>Deletes a room that is not occupied and has no usage history (history is never destroyed, FR-9).</summary>
    public async Task DeleteRoomAsync(Actor actor, Guid roomId, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageRooms);
        Room room = await FindRoomAsync(roomId, cancellationToken);
        if (!room.IsAvailable())
            throw new ConflictException("An occupied room cannot be deleted.");
        if (!await rooms.DeleteAsync(roomId, cancellationToken))
            throw new NotFoundException("Room not found.");
        publisher.Broadcast(room, clock.GetUtcNow());
    }

    /// <summary>Issues a fresh token; the previously printed code stops working immediately.</summary>
    public async Task<QRCode> RegenerateQrCodeAsync(Actor actor, Guid roomId, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageRooms);
        Room room = await FindRoomAsync(roomId, cancellationToken);
        DateTimeOffset now = clock.GetUtcNow();
        if (room.QrCode is { } existing) existing.Regenerate(options.PublicBaseUrl, now);
        else room.AttachQrCode(QRCode.Generate(room.Id, options.PublicBaseUrl, now));
        await rooms.UpdateAsync(room, cancellationToken);
        return room.QrCode!;
    }

    /// <summary>Disables the room's QR code (for example when a printed sheet is lost) without issuing a new one.</summary>
    public async Task DeactivateQrCodeAsync(Actor actor, Guid roomId, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageRooms);
        Room room = await FindRoomAsync(roomId, cancellationToken);
        if (room.QrCode is null) throw new NotFoundException("The room has no QR code.");
        room.QrCode.Deactivate();
        await rooms.UpdateAsync(room, cancellationToken);
    }

    /// <summary>The printable SVG of the room's active QR code.</summary>
    public async Task<string> GetQrImageAsync(Actor actor, Guid roomId, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageRooms);
        Room room = await FindRoomAsync(roomId, cancellationToken);
        if (room.QrCode is not { } qrCode) throw new NotFoundException("The room has no QR code.");
        if (!qrCode.IsActive) throw new ConflictException("The QR code is deactivated. Regenerate it to print a new one.");
        return qrCode.ToImage();
    }

    private async Task<Room> FindRoomAsync(Guid roomId, CancellationToken cancellationToken)
        => await rooms.FindByIdAsync(roomId, cancellationToken) ?? throw new NotFoundException("Room not found.");
}
