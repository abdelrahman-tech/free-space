using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Usage;
using FreeSpace.Infrastructure.Postgres;

namespace FreeSpace.Infrastructure.Persistence;

/// <summary>
/// The database arbitrates check-in races: two partial unique indexes allow one active session per room and per instructor,
/// and a trigger mirrors the session into <c>rooms.status</c> inside the same transaction.
/// </summary>
public sealed class PostgresOccupancyRepository(PgDataSource dataSource) : IOccupancyRepository
{
    private const string SelectSessions = """
        SELECT session_id, room_id, instructor_id, device_id, check_in_time, expected_end_time, check_out_time, check_out_type::text AS check_out_type
          FROM occupancy_sessions
        """;

    public async Task OpenAsync(OccupancySession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!session.IsActive()) throw new ArgumentException("OpenAsync needs an active session.", nameof(session));
        await using PgSession connection = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await connection.ExecuteAsync(
                "INSERT INTO occupancy_sessions (session_id, room_id, instructor_id, device_id, check_in_time, expected_end_time) VALUES ($1, $2, $3, $4, $5, $6)",
                [session.Id, session.RoomId, session.InstructorId, session.DeviceId, session.CheckInTime, session.ExpectedEndTime], cancellationToken).ConfigureAwait(false);
        }
        catch (PgException error) when (error.IsUniqueViolation && error.ConstraintName == "ux_session_active_room")
        {
            throw new RoomNotAvailableException(session.RoomId);
        }
        catch (PgException error) when (error.IsUniqueViolation && error.ConstraintName == "ux_session_active_instructor")
        {
            throw new ConflictException("The instructor is already checked in to another room.");
        }
        catch (PgException error) when (error.IsUniqueViolation)
        {
            throw new ConflictException("A session with this identifier already exists.");
        }
        catch (PgException error) when (error.IsForeignKeyViolation && error.ConstraintName == "fk_session_device_owner")
        {
            throw new InvalidStateException("The device does not belong to the instructor who is checking in.");
        }
        catch (PgException error) when (error.IsForeignKeyViolation)
        {
            throw new NotFoundException("The room or the instructor does not exist.");
        }
        catch (PgException error) when (error.SqlState == PgSqlStates.CheckViolation)
        {
            throw new DomainValidationException("session", "The session times are inconsistent.");
        }
    }

    public async Task<bool> CloseAsync(OccupancySession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.IsActive()) throw new ArgumentException("CloseAsync needs a closed session.", nameof(session));
        await using PgSession connection = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The WHERE clause makes closing idempotent and race-free: only the first of any concurrent closers updates a row.
            int updated = await connection.ExecuteAsync(
                "UPDATE occupancy_sessions SET check_out_time = $2, check_out_type = $3::check_out_type WHERE session_id = $1 AND check_out_time IS NULL",
                [session.Id, session.CheckOutTime, EnumLabels.ToLabel(session.CheckOutType!.Value)], cancellationToken).ConfigureAwait(false);
            return updated == 1;
        }
        catch (PgException error) when (error.SqlState == PgSqlStates.CheckViolation)
        {
            throw new DomainValidationException("checkOutTime", "The check-out cannot be before the check-in.");
        }
    }

    public async Task<OccupancySession?> FindActiveByInstructorAsync(Guid instructorId, CancellationToken cancellationToken)
        => await FindOneAsync(" WHERE instructor_id = $1 AND check_out_time IS NULL", [instructorId], cancellationToken).ConfigureAwait(false);

    public async Task<OccupancySession?> FindActiveByRoomAsync(Guid roomId, CancellationToken cancellationToken)
        => await FindOneAsync(" WHERE room_id = $1 AND check_out_time IS NULL", [roomId], cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<OccupancySession>> FindExpiredActiveAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        if (limit < 1) return [];
        await using PgSession connection = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await connection.QueryAsync(
            SelectSessions + " WHERE check_out_time IS NULL AND expected_end_time <= $1 ORDER BY expected_end_time, session_id LIMIT $2",
            [now, limit], cancellationToken).ConfigureAwait(false);
        return result.Rows.Select(Map).ToList();
    }

    public async Task<IReadOnlyList<OccupancySession>> ListClosedOverlappingAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        await using PgSession connection = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await connection.QueryAsync(
            SelectSessions + " WHERE check_out_time IS NOT NULL AND check_in_time < $2 AND check_out_time > $1 ORDER BY check_in_time, session_id",
            [from, to], cancellationToken).ConfigureAwait(false);
        return result.Rows.Select(Map).ToList();
    }

    private async Task<OccupancySession?> FindOneAsync(string where, IReadOnlyList<object?> parameters, CancellationToken cancellationToken)
    {
        await using PgSession connection = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await connection.QueryAsync(SelectSessions + where, parameters, cancellationToken).ConfigureAwait(false);
        return result.Rows.Count == 0 ? null : Map(result.Rows[0]);
    }

    private static OccupancySession Map(PgRow row) => new(row.GetGuid("session_id"), row.GetGuid("room_id"), row.GetGuid("instructor_id"), row.GetGuid("device_id"),
        row.GetDateTimeOffset("check_in_time"), row.GetDateTimeOffset("expected_end_time"), row.GetDateTimeOffsetOrNull("check_out_time"),
        row.GetStringOrNull("check_out_type") is { } type ? EnumLabels.Parse<CheckOutType>(type) : null);
}
