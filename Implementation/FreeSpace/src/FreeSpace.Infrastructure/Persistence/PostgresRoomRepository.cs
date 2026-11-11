using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Infrastructure.Postgres;

namespace FreeSpace.Infrastructure.Persistence;

public sealed class PostgresRoomRepository(PgDataSource dataSource) : IRoomRepository
{
    private const string SelectRooms = """
        SELECT r.room_id, r.room_type::text AS room_type, r.code, r.building, r.floor, r.capacity, r.status::text AS status,
               r.default_duration_minutes, r.version,
               lh.is_amphitheater, lab.lab_type,
               q.qr_id, q.token, q.payload, q.generated_at, q.is_active,
               s.session_id, s.instructor_id, s.device_id, s.check_in_time, s.expected_end_time, s.check_out_time, s.check_out_type::text AS check_out_type
          FROM rooms r
          LEFT JOIN lecture_halls lh ON lh.room_id = r.room_id
          LEFT JOIN labs lab ON lab.room_id = r.room_id
          LEFT JOIN qr_codes q ON q.room_id = r.room_id
          LEFT JOIN occupancy_sessions s ON s.room_id = r.room_id AND s.check_out_time IS NULL
        """;

    public async Task<Room?> FindByIdAsync(Guid id, CancellationToken cancellationToken)
        => await FindOneAsync(" WHERE r.room_id = $1", [id], cancellationToken).ConfigureAwait(false);

    public async Task<Room?> FindByCodeAsync(string code, CancellationToken cancellationToken)
        => await FindOneAsync(" WHERE lower(r.code) = lower($1)", [code?.Trim() ?? string.Empty], cancellationToken).ConfigureAwait(false);

    public async Task<Room?> FindByQrTokenAsync(string token, CancellationToken cancellationToken)
        => await FindOneAsync(" WHERE q.token = $1", [token ?? string.Empty], cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<Room>> ListAsync(CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(SelectRooms + " ORDER BY r.building, r.floor, lower(r.code)", null, cancellationToken).ConfigureAwait(false);
        return result.Rows.Select(Map).ToList();
    }

    public async Task AddAsync(Room room, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(room);
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await session.InTransactionAsync(async () =>
            {
                await session.ExecuteAsync(
                    """
                    INSERT INTO rooms (room_id, room_type, code, building, floor, capacity, status, default_duration_minutes, version)
                    VALUES ($1, $2::room_type, $3, $4, $5, $6, $7::room_status, $8, $9)
                    """,
                    [room.Id, EnumLabels.ToLabel(room.RoomType), room.Code, room.Building, room.Floor, room.Capacity, EnumLabels.ToLabel(room.Status),
                     room.DefaultDurationMinutes, room.Version], cancellationToken).ConfigureAwait(false);
                await WriteSubtypeAsync(session, room, insert: true, cancellationToken).ConfigureAwait(false);
                if (room.QrCode is { } qr) await UpsertQrCodeAsync(session, qr, cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (PgException error) when (IsDuplicateCode(error))
        {
            throw new ConflictException($"A room with code {room.Code} already exists.");
        }
        catch (PgException error) when (error.IsUniqueViolation && error.ConstraintName?.StartsWith("qr_codes", StringComparison.Ordinal) == true)
        {
            throw new ConflictException("The QR code token is already in use.");
        }
    }

    public async Task UpdateAsync(Room room, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(room);
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await session.InTransactionAsync(async () =>
            {
                // status and version are deliberately absent: the occupancy trigger owns them.
                int updated = await session.ExecuteAsync(
                    "UPDATE rooms SET code = $2, building = $3, floor = $4, capacity = $5, default_duration_minutes = $6 WHERE room_id = $1",
                    [room.Id, room.Code, room.Building, room.Floor, room.Capacity, room.DefaultDurationMinutes], cancellationToken).ConfigureAwait(false);
                if (updated == 0) throw new NotFoundException("The room does not exist.");
                await WriteSubtypeAsync(session, room, insert: false, cancellationToken).ConfigureAwait(false);
                if (room.QrCode is { } qr) await UpsertQrCodeAsync(session, qr, cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (PgException error) when (IsDuplicateCode(error))
        {
            throw new ConflictException($"A room with code {room.Code} already exists.");
        }
        catch (PgException error) when (error.IsUniqueViolation && error.ConstraintName?.StartsWith("qr_codes", StringComparison.Ordinal) == true)
        {
            throw new ConflictException("The QR code token is already in use.");
        }
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await session.InTransactionAsync(async () =>
            {
                await session.ExecuteAsync("DELETE FROM schedule_slots WHERE room_id = $1", [id], cancellationToken).ConfigureAwait(false);
                return await session.ExecuteAsync("DELETE FROM rooms WHERE room_id = $1", [id], cancellationToken).ConfigureAwait(false) > 0;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (PgException error) when (error.IsReferentialIntegrityViolation)
        {
            throw new ConflictException("The room has usage history and cannot be deleted.");
        }
    }

    private async Task<Room?> FindOneAsync(string where, IReadOnlyList<object?> parameters, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(SelectRooms + where, parameters, cancellationToken).ConfigureAwait(false);
        return result.Rows.Count == 0 ? null : Map(result.Rows[0]);
    }

    private static bool IsDuplicateCode(PgException error) => error.IsUniqueViolation && error.ConstraintName == "ux_rooms_code_ci";

    private static async Task WriteSubtypeAsync(PgSession session, Room room, bool insert, CancellationToken cancellationToken)
    {
        switch (room)
        {
            case LectureHall hall:
                await session.ExecuteAsync(insert ? "INSERT INTO lecture_halls (room_id, is_amphitheater) VALUES ($1, $2)" : "UPDATE lecture_halls SET is_amphitheater = $2 WHERE room_id = $1",
                    [hall.Id, hall.IsAmphitheater], cancellationToken).ConfigureAwait(false);
                break;
            case Lab lab:
                await session.ExecuteAsync(insert ? "INSERT INTO labs (room_id, lab_type) VALUES ($1, $2)" : "UPDATE labs SET lab_type = $2 WHERE room_id = $1",
                    [lab.Id, lab.LabType], cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new NotSupportedException($"Unknown room type {room.GetType().Name}.");
        }
    }

    private static Task UpsertQrCodeAsync(PgSession session, QRCode qr, CancellationToken cancellationToken)
        => session.ExecuteAsync(
            """
            INSERT INTO qr_codes (qr_id, room_id, token, payload, generated_at, is_active) VALUES ($1, $2, $3, $4, $5, $6)
            ON CONFLICT (room_id) DO UPDATE SET token = EXCLUDED.token, payload = EXCLUDED.payload, generated_at = EXCLUDED.generated_at, is_active = EXCLUDED.is_active
            """,
            [qr.Id, qr.RoomId, qr.Token, qr.Payload, qr.GeneratedAt, qr.IsActive], cancellationToken);

    private static Room Map(PgRow row)
    {
        Guid id = row.GetGuid("room_id");
        OccupancySession? session = row.IsNull("session_id") ? null : new OccupancySession(row.GetGuid("session_id"), id, row.GetGuid("instructor_id"), row.GetGuid("device_id"),
            row.GetDateTimeOffset("check_in_time"), row.GetDateTimeOffset("expected_end_time"), row.GetDateTimeOffsetOrNull("check_out_time"),
            row.GetStringOrNull("check_out_type") is { } type ? EnumLabels.Parse<CheckOutType>(type) : null);
        RoomStatus status = EnumLabels.Parse<RoomStatus>(row.GetString("status"));
        // A room flagged OCCUPIED always has exactly one active session (the trigger and the partial unique index guarantee it).
        Room room = EnumLabels.Parse<RoomType>(row.GetString("room_type")) switch
        {
            RoomType.LectureHall => new LectureHall(id, row.GetString("code"), row.GetString("building"), row.GetInt32("floor"), row.GetInt32("capacity"), status,
                row.GetInt32("default_duration_minutes"), row.GetInt64("version"), row.GetBoolean("is_amphitheater"), session),
            RoomType.Lab => new Lab(id, row.GetString("code"), row.GetString("building"), row.GetInt32("floor"), row.GetInt32("capacity"), status,
                row.GetInt32("default_duration_minutes"), row.GetInt64("version"), row.GetStringOrNull("lab_type"), session),
            var other => throw new InvalidDataException($"Unsupported room type {other}."),
        };
        if (!row.IsNull("qr_id"))
            room.AttachQrCode(new QRCode(row.GetGuid("qr_id"), id, row.GetString("token"), row.GetString("payload"), row.GetDateTimeOffset("generated_at"), row.GetBoolean("is_active")));
        return room;
    }
}
