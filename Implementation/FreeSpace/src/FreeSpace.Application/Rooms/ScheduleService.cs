using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Users;

namespace FreeSpace.Application.Rooms;

public sealed record ScheduleSlotData(
    Guid RoomId,
    DayOfWeek DayOfWeek,
    TimeOnly StartTime,
    TimeOnly EndTime,
    string? CourseCode,
    DateOnly EffectiveFrom,
    DateOnly EffectiveTo);

/// <summary>Maintains the weekly timetable that usage reports compare against (closes the "who creates the timetable" gap).</summary>
public sealed class ScheduleService(IScheduleSlotRepository slots, IRoomRepository rooms)
{
    /// <summary>Adds a slot unless it overlaps another slot of the same room (touching end/start times are fine).</summary>
    public async Task<ScheduleSlot> AddSlotAsync(Actor actor, ScheduleSlotData data, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageRooms);
        Guard.NotNull(data, nameof(data));
        ScheduleSlot slot = new(Guid.CreateVersion7(), data.RoomId, data.DayOfWeek, data.StartTime, data.EndTime,
            data.CourseCode, data.EffectiveFrom, data.EffectiveTo);

        if (await rooms.FindByIdAsync(slot.RoomId, cancellationToken) is null)
            throw new NotFoundException("Room not found.");

        IReadOnlyList<ScheduleSlot> existing = await slots.ListAsync(slot.RoomId, cancellationToken);
        ScheduleSlot? clash = existing.FirstOrDefault(other => Overlaps(slot, other));
        if (clash is not null)
            throw new ConflictException($"Overlaps the slot {clash.StartTime:HH\\:mm}-{clash.EndTime:HH\\:mm} ({clash.CourseCode ?? "no course"}).");

        await slots.AddAsync(slot, cancellationToken);
        return slot;
    }

    public async Task DeleteSlotAsync(Actor actor, Guid slotId, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ManageRooms);
        if (!await slots.DeleteAsync(slotId, cancellationToken))
            throw new NotFoundException("Schedule slot not found.");
    }

    public async Task<IReadOnlyList<ScheduleSlot>> ListSlotsAsync(Actor actor, Guid? roomId, CancellationToken cancellationToken)
    {
        actor.Require(PermissionCodes.ViewRooms);
        IReadOnlyList<ScheduleSlot> all = await slots.ListAsync(roomId, cancellationToken);
        return all.OrderBy(slot => slot.IsoDayOfWeek).ThenBy(slot => slot.StartTime).ThenBy(slot => slot.EffectiveFrom).ToList();
    }

    private static bool Overlaps(ScheduleSlot first, ScheduleSlot second)
        => first.DayOfWeek == second.DayOfWeek
           && first.EffectiveFrom <= second.EffectiveTo && second.EffectiveFrom <= first.EffectiveTo
           && first.StartTime < second.EndTime && second.StartTime < first.EndTime;
}
