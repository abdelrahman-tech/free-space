using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

public sealed class ScheduleSlotTests
{
    private static readonly Guid RoomId = Guid.CreateVersion7();
    private static readonly DateOnly TermStart = new(2026, 9, 20);
    private static readonly DateOnly TermEnd = new(2027, 1, 15);

    private static ScheduleSlot Slot(
        DayOfWeek day = DayOfWeek.Monday, string start = "09:00", string end = "10:30", string? course = "CS301",
        DateOnly? from = null, DateOnly? to = null, Guid? id = null, Guid? roomId = null)
        => new(id ?? Guid.CreateVersion7(), roomId ?? RoomId, day, TimeOnly.Parse(start), TimeOnly.Parse(end), course, from ?? TermStart, to ?? TermEnd);

    // ---- Constructor -----------------------------------------------------------------------------------------------
    [Fact] public void Constructor_StoresAllValues() { ScheduleSlot slot = Slot(); Assert.Equal((RoomId, DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(10, 30), "CS301"), (slot.RoomId, slot.DayOfWeek, slot.StartTime, slot.EndTime, slot.CourseCode)); }
    [Fact] public void Constructor_RejectsAnEmptyId() => Assert.Equal("id", TestData.ValidationParameter(() => Slot(id: Guid.Empty)));
    [Fact] public void Constructor_RejectsAnEmptyRoomId() => Assert.Equal("roomId", TestData.ValidationParameter(() => Slot(roomId: Guid.Empty)));
    [Fact] public void Constructor_RejectsAnEndEqualToTheStart() => Assert.Equal("endTime", TestData.ValidationParameter(() => Slot(start: "09:00", end: "09:00")));
    [Fact] public void Constructor_RejectsAnEndBeforeTheStart() => Assert.Equal("endTime", TestData.ValidationParameter(() => Slot(start: "10:00", end: "09:00")));
    [Fact] public void Constructor_RejectsEffectiveToBeforeEffectiveFrom() => Assert.Equal("effectiveTo", TestData.ValidationParameter(() => Slot(from: TermEnd, to: TermStart)));
    [Fact] public void Constructor_AcceptsASingleDayEffectiveRange() => Assert.Equal(TermStart, Slot(from: TermStart, to: TermStart).EffectiveTo);
    [Fact] public void Constructor_RejectsAnUndefinedDay() => Assert.Equal("dayOfWeek", TestData.ValidationParameter(() => Slot(day: (DayOfWeek)9)));
    [Fact] public void Constructor_RejectsACourseCodeOver32Characters() => Assert.Equal("courseCode", TestData.ValidationParameter(() => Slot(course: TestData.Repeat('c', 33))));
    [Fact] public void Constructor_RejectsAStartTimeThatIsNotAWholeMinute() => Assert.Equal("startTime", TestData.ValidationParameter(() => new ScheduleSlot(Guid.NewGuid(), RoomId, DayOfWeek.Monday, new TimeOnly(9, 0, 30), new TimeOnly(10, 0), null, TermStart, TermEnd)));

    // ---- IsoDayOfWeek ----------------------------------------------------------------------------------------------
    [Theory]
    [InlineData(DayOfWeek.Monday, 1)]
    [InlineData(DayOfWeek.Tuesday, 2)]
    [InlineData(DayOfWeek.Wednesday, 3)]
    [InlineData(DayOfWeek.Thursday, 4)]
    [InlineData(DayOfWeek.Friday, 5)]
    [InlineData(DayOfWeek.Saturday, 6)]
    [InlineData(DayOfWeek.Sunday, 7)]
    public void IsoDayOfWeek_MapsToTheIso8601Number(DayOfWeek day, int expected) => Assert.Equal(expected, Slot(day: day).IsoDayOfWeek);

    // ---- DurationMinutes -------------------------------------------------------------------------------------------
    [Fact] public void DurationMinutes_IsNinetyForANinetyMinuteLecture() => Assert.Equal(90, Slot(start: "09:00", end: "10:30").DurationMinutes());
    [Fact] public void DurationMinutes_IsOneForTheShortestSlot() => Assert.Equal(1, Slot(start: "09:00", end: "09:01").DurationMinutes());
    [Fact] public void DurationMinutes_IsOneMinuteShortOfADayForTheLongestSlot() => Assert.Equal(1439, Slot(start: "00:00", end: "23:59").DurationMinutes());
    [Fact] public void DurationMinutes_IsSixtyForAnHourAcrossNoon() => Assert.Equal(60, Slot(start: "11:30", end: "12:30").DurationMinutes());
    [Fact] public void DurationMinutes_HandlesNonRoundStartTimes() => Assert.Equal(75, Slot(start: "13:17", end: "14:32").DurationMinutes());
    [Fact] public void DurationMinutes_IsIndependentOfTheDay() => Assert.Equal(Slot(day: DayOfWeek.Sunday).DurationMinutes(), Slot(day: DayOfWeek.Friday).DurationMinutes());

    // ---- OccursOn --------------------------------------------------------------------------------------------------
    // 2026-11-02 is a Monday.
    [Fact] public void OccursOn_IsTrueOnTheRightWeekdayInsideTheRange() => Assert.True(Slot().OccursOn(new DateOnly(2026, 11, 2)));
    [Fact] public void OccursOn_IsFalseOnAnotherWeekday() => Assert.False(Slot().OccursOn(new DateOnly(2026, 11, 3)));
    [Fact] public void OccursOn_IsFalseBeforeTheRange() => Assert.False(Slot().OccursOn(new DateOnly(2026, 9, 14)));
    [Fact] public void OccursOn_IsFalseAfterTheRange() => Assert.False(Slot().OccursOn(new DateOnly(2027, 1, 18)));
    [Fact] public void OccursOn_IncludesTheFirstEffectiveDay() => Assert.True(Slot(day: DayOfWeek.Sunday, from: new DateOnly(2026, 9, 20)).OccursOn(new DateOnly(2026, 9, 20)));
    [Fact] public void OccursOn_IncludesTheLastEffectiveDay() => Assert.True(Slot(day: DayOfWeek.Friday).OccursOn(new DateOnly(2027, 1, 15)));
    [Fact] public void OccursOn_HandlesALeapDay() => Assert.True(Slot(day: DayOfWeek.Tuesday, from: new DateOnly(2028, 2, 1), to: new DateOnly(2028, 3, 1)).OccursOn(new DateOnly(2028, 2, 29)));
    [Fact] public void OccursOn_WorksForASingleDayRange() => Assert.True(Slot(day: DayOfWeek.Monday, from: new DateOnly(2026, 11, 2), to: new DateOnly(2026, 11, 2)).OccursOn(new DateOnly(2026, 11, 2)));
    [Fact] public void OccursOn_HandlesTheExtremeDates() => Assert.False(Slot().OccursOn(DateOnly.MaxValue));
}
