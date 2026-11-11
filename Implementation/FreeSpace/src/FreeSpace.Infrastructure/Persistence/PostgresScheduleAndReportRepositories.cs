using System.Text.Json;
using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.Infrastructure.Postgres;

namespace FreeSpace.Infrastructure.Persistence;

public sealed class PostgresScheduleSlotRepository(PgDataSource dataSource) : IScheduleSlotRepository
{
    private const string SelectSlots = "SELECT slot_id, room_id, day_of_week, start_time, end_time, course_code, effective_from, effective_to FROM schedule_slots";

    public async Task<ScheduleSlot?> FindByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(SelectSlots + " WHERE slot_id = $1", [id], cancellationToken).ConfigureAwait(false);
        return result.Rows.Count == 0 ? null : Map(result.Rows[0]);
    }

    public async Task<IReadOnlyList<ScheduleSlot>> ListAsync(Guid? roomId, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(
            SelectSlots + " WHERE ($1::uuid IS NULL OR room_id = $1::uuid) ORDER BY room_id, day_of_week, start_time, effective_from, slot_id",
            [roomId], cancellationToken).ConfigureAwait(false);
        return result.Rows.Select(Map).ToList();
    }

    public async Task AddAsync(ScheduleSlot slot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(slot);
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await session.ExecuteAsync(
                "INSERT INTO schedule_slots (slot_id, room_id, day_of_week, start_time, end_time, course_code, effective_from, effective_to) VALUES ($1, $2, $3, $4, $5, $6, $7, $8)",
                [slot.Id, slot.RoomId, slot.IsoDayOfWeek, slot.StartTime, slot.EndTime, slot.CourseCode, slot.EffectiveFrom, slot.EffectiveTo], cancellationToken).ConfigureAwait(false);
        }
        catch (PgException error) when (error.IsUniqueViolation)
        {
            throw new ConflictException("A schedule slot with this identifier already exists.");
        }
        catch (PgException error) when (error.IsForeignKeyViolation)
        {
            throw new NotFoundException("The room does not exist.");
        }
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        return await session.ExecuteAsync("DELETE FROM schedule_slots WHERE slot_id = $1", [id], cancellationToken).ConfigureAwait(false) > 0;
    }

    private static ScheduleSlot Map(PgRow row)
    {
        int isoDay = row.GetInt32("day_of_week");
        return new ScheduleSlot(row.GetGuid("slot_id"), row.GetGuid("room_id"), isoDay == 7 ? DayOfWeek.Sunday : (DayOfWeek)isoDay,
            row.GetTimeOnly("start_time"), row.GetTimeOnly("end_time"), row.GetStringOrNull("course_code"), row.GetDateOnly("effective_from"), row.GetDateOnly("effective_to"));
    }
}

public sealed class PostgresUsageReportRepository(PgDataSource dataSource) : IUsageReportRepository
{
    private const int EntriesPerInsert = 1000;   // 5 parameters per row stays far below the protocol's 65 535-parameter limit

    private const string SelectReports = """
        SELECT r.report_id, r.period_start, r.period_end, r.generated_at,
               COALESCE((SELECT json_agg(json_build_object('roomId', e.room_id, 'date', e.entry_date, 'scheduled', e.scheduled_minutes, 'actual', e.actual_minutes)
                                         ORDER BY e.entry_date, e.room_id)
                           FROM usage_report_entries e WHERE e.report_id = r.report_id), '[]'::json)::text AS entries
          FROM usage_reports r
        """;

    public async Task AddAsync(UsageReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await session.InTransactionAsync(async () =>
            {
                await session.ExecuteAsync("INSERT INTO usage_reports (report_id, period_start, period_end, generated_at) VALUES ($1, $2, $3, $4)",
                    [report.Id, report.PeriodStart, report.PeriodEnd, report.GeneratedAt], cancellationToken).ConfigureAwait(false);
                foreach (UsageReportEntry[] batch in report.Entries.Chunk(EntriesPerInsert))
                {
                    List<object?> parameters = [];
                    List<string> rows = [];
                    foreach (UsageReportEntry entry in batch)
                    {
                        int first = parameters.Count + 1;
                        rows.Add($"(${first}, ${first + 1}, ${first + 2}, ${first + 3}, ${first + 4})");
                        parameters.AddRange([report.Id, entry.RoomId, entry.Date, entry.ScheduledMinutes, entry.ActualMinutes]);
                    }
                    await session.ExecuteAsync(
                        "INSERT INTO usage_report_entries (report_id, room_id, entry_date, scheduled_minutes, actual_minutes) VALUES " + string.Join(", ", rows),
                        parameters, cancellationToken).ConfigureAwait(false);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (PgException error) when (error.IsForeignKeyViolation)
        {
            throw new NotFoundException("A room in the report no longer exists.");
        }
        catch (PgException error) when (error.IsUniqueViolation)
        {
            throw new ConflictException("The report already exists.");
        }
    }

    public async Task<UsageReport?> FindByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(SelectReports + " WHERE r.report_id = $1", [id], cancellationToken).ConfigureAwait(false);
        return result.Rows.Count == 0 ? null : Map(result.Rows[0]);
    }

    public async Task<IReadOnlyList<UsageReport>> ListRecentAsync(int limit, CancellationToken cancellationToken)
    {
        if (limit < 1) return [];
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(SelectReports + " ORDER BY r.generated_at DESC, r.report_id DESC LIMIT $1", [limit], cancellationToken).ConfigureAwait(false);
        return result.Rows.Select(Map).ToList();
    }

    private static UsageReport Map(PgRow row)
    {
        List<UsageReportEntry> entries = [];
        using (JsonDocument document = JsonDocument.Parse(row.GetString("entries")))
        {
            foreach (JsonElement element in document.RootElement.EnumerateArray())
                entries.Add(new UsageReportEntry(element.GetProperty("roomId").GetGuid(), DateOnly.ParseExact(element.GetProperty("date").GetString()!, "yyyy-MM-dd"),
                    element.GetProperty("scheduled").GetInt32(), element.GetProperty("actual").GetInt32()));
        }
        return new UsageReport(row.GetGuid("report_id"), row.GetDateOnly("period_start"), row.GetDateOnly("period_end"), row.GetDateTimeOffset("generated_at"), entries);
    }
}

public sealed class PostgresRoomStatusQuery(PgDataSource dataSource) : IRoomStatusQuery
{
    public async Task<IReadOnlyList<RoomStatusView>> ListAsync(CancellationToken cancellationToken)
    {
        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        PgResultSet result = await session.QueryAsync(
            """
            SELECT room_id, code, building, floor, capacity, room_type::text AS room_type, status::text AS status,
                   occupied_by_name, occupied_by_title::text AS occupied_by_title, occupied_since, occupied_until
              FROM v_room_status
             ORDER BY building, floor, lower(code)
            """, null, cancellationToken).ConfigureAwait(false);
        return result.Rows.Select(row => new RoomStatusView(
            row.GetGuid("room_id"), row.GetString("code"), row.GetString("building"), row.GetInt32("floor"), row.GetInt32("capacity"),
            EnumLabels.Parse<RoomType>(row.GetString("room_type")), EnumLabels.Parse<RoomStatus>(row.GetString("status")),
            row.GetStringOrNull("occupied_by_name"),
            row.GetStringOrNull("occupied_by_title") is { } title ? EnumLabels.Parse<InstructorTitle>(title) : null,
            row.GetDateTimeOffsetOrNull("occupied_since"), row.GetDateTimeOffsetOrNull("occupied_until"))).ToList();
    }
}
