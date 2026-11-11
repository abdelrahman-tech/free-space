using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.Domain.Usage;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

/// <summary>Tests the abstract <see cref="Room"/> through <see cref="LectureHall"/> and <see cref="Lab"/>.</summary>
public sealed class RoomTests
{
    // ---- Code ------------------------------------------------------------------------------------------------------
    [Fact] public void Code_AcceptsLettersDigitsAndHyphen() => Assert.Equal("A-101", TestData.NewLectureHall(code: "A-101").Code);
    [Fact] public void Code_AcceptsInnerSpaces() => Assert.Equal("Lab 3", TestData.NewLectureHall(code: "Lab 3").Code);
    [Fact] public void Code_MayStartWithADigit() => Assert.Equal("101A", TestData.NewLectureHall(code: "101A").Code);
    [Fact] public void Code_CannotStartWithAHyphen() => Assert.Equal("code", TestData.ValidationParameter(() => TestData.NewLectureHall(code: "-A1")));
    [Fact] public void Code_IsRequired() => Assert.Equal("code", TestData.ValidationParameter(() => TestData.NewLectureHall(code: "  ")));
    [Fact] public void Code_AcceptsExactly32Characters() => Assert.Equal(32, TestData.NewLectureHall(code: TestData.Repeat('R', 32)).Code.Length);
    [Fact] public void Code_Rejects33Characters() => Assert.Equal("code", TestData.ValidationParameter(() => TestData.NewLectureHall(code: TestData.Repeat('R', 33))));
    [Fact] public void Code_IsTrimmed() => Assert.Equal("B-2", TestData.NewLectureHall(code: "  B-2 ").Code);
    [Fact] public void Code_RejectsSlashesBecauseTheyBreakUrlsAndFilenames() => Assert.Equal("code", TestData.ValidationParameter(() => TestData.NewLectureHall(code: "A/101")));
    [Fact] public void Code_RejectsMarkupCharacters() => Assert.Equal("code", TestData.ValidationParameter(() => TestData.NewLectureHall(code: "<b>1</b>")));

    // ---- Building / Floor / Capacity / DefaultDuration -------------------------------------------------------------
    [Fact] public void Building_IsRequired() => Assert.Equal("building", TestData.ValidationParameter(() => TestData.NewLectureHall(building: "")));
    [Fact] public void Building_AcceptsExactly64Characters() => Assert.Equal(64, TestData.NewLectureHall(building: TestData.Repeat('b', 64)).Building.Length);
    [Fact] public void Building_Rejects65Characters() => Assert.Equal("building", TestData.ValidationParameter(() => TestData.NewLectureHall(building: TestData.Repeat('b', 65))));
    [Fact] public void Building_IsTrimmed() => Assert.Equal("Main", TestData.NewLectureHall(building: " Main ").Building);
    [Fact] public void Building_AcceptsArabicNames() => Assert.Equal("المبنى الرئيسي", TestData.NewLectureHall(building: "المبنى الرئيسي").Building);

    [Fact] public void Floor_AcceptsTheLowestBasement() => Assert.Equal(-5, TestData.NewLectureHall(floor: -5).Floor);
    [Fact] public void Floor_AcceptsTheHighestFloor() => Assert.Equal(100, TestData.NewLectureHall(floor: 100).Floor);
    [Fact] public void Floor_RejectsOneBelowTheLowestBasement() => Assert.Equal("floor", TestData.ValidationParameter(() => TestData.NewLectureHall(floor: -6)));
    [Fact] public void Floor_RejectsOneAboveTheHighestFloor() => Assert.Equal("floor", TestData.ValidationParameter(() => TestData.NewLectureHall(floor: 101)));
    [Fact] public void Floor_AcceptsTheGroundFloor() => Assert.Equal(0, TestData.NewLectureHall(floor: 0).Floor);
    [Fact] public void Floor_RejectsIntMinValue() => Assert.Equal("floor", TestData.ValidationParameter(() => TestData.NewLectureHall(floor: int.MinValue)));

    [Fact] public void Capacity_AcceptsOneSeat() => Assert.Equal(1, TestData.NewLectureHall(capacity: 1).Capacity);
    [Fact] public void Capacity_RejectsZero() => Assert.Equal("capacity", TestData.ValidationParameter(() => TestData.NewLectureHall(capacity: 0)));
    [Fact] public void Capacity_RejectsNegativeValues() => Assert.Equal("capacity", TestData.ValidationParameter(() => TestData.NewLectureHall(capacity: -10)));
    [Fact] public void Capacity_AcceptsFiveThousand() => Assert.Equal(5000, TestData.NewLectureHall(capacity: 5000).Capacity);
    [Fact] public void Capacity_RejectsFiveThousandAndOne() => Assert.Equal("capacity", TestData.ValidationParameter(() => TestData.NewLectureHall(capacity: 5001)));
    [Fact] public void Capacity_RejectsIntMaxValue() => Assert.Equal("capacity", TestData.ValidationParameter(() => TestData.NewLectureHall(capacity: int.MaxValue)));

    [Fact] public void DefaultDuration_AcceptsOneMinute() => Assert.Equal(1, TestData.NewLectureHall(defaultDurationMinutes: 1).DefaultDurationMinutes);
    [Fact] public void DefaultDuration_AcceptsEightHours() => Assert.Equal(480, TestData.NewLectureHall(defaultDurationMinutes: 480).DefaultDurationMinutes);
    [Fact] public void DefaultDuration_RejectsZero() => Assert.Equal("defaultDurationMinutes", TestData.ValidationParameter(() => TestData.NewLectureHall(defaultDurationMinutes: 0)));
    [Fact] public void DefaultDuration_RejectsMoreThanEightHours() => Assert.Equal("defaultDurationMinutes", TestData.ValidationParameter(() => TestData.NewLectureHall(defaultDurationMinutes: 481)));
    [Fact] public void DefaultDuration_RejectsNegativeValues() => Assert.Equal("defaultDurationMinutes", TestData.ValidationParameter(() => TestData.NewLectureHall(defaultDurationMinutes: -90)));
    [Fact] public void DefaultDuration_SupportsTheNinetyMinuteLectureSlot() => Assert.Equal(90, TestData.NewLectureHall(defaultDurationMinutes: 90).DefaultDurationMinutes);

    // ---- Constructor state rules -----------------------------------------------------------------------------------
    [Fact] public void Constructor_RejectsAnUndefinedStatus() => Assert.Equal("status", TestData.ValidationParameter(() => TestData.NewLectureHall(status: (RoomStatus)7)));
    [Fact] public void Constructor_RejectsASessionOnAnAvailableRoom()
    {
        Guid roomId = Guid.CreateVersion7();
        Assert.Equal("currentSession", TestData.ValidationParameter(() => TestData.NewLectureHall(id: roomId, status: RoomStatus.Available, currentSession: TestData.NewActiveSession(roomId))));
    }
    [Fact] public void Constructor_AcceptsAnOccupiedRoomWithoutALoadedSession() => Assert.Equal(RoomStatus.Occupied, TestData.NewLectureHall(status: RoomStatus.Occupied).Status);
    [Fact]
    public void Constructor_AcceptsAnOccupiedRoomWithItsActiveSession()
    {
        Guid roomId = Guid.CreateVersion7();
        OccupancySession session = TestData.NewActiveSession(roomId);
        Assert.Same(session, TestData.NewLectureHall(id: roomId, status: RoomStatus.Occupied, currentSession: session).GetCurrentSession());
    }
    [Fact] public void Constructor_RejectsASessionBelongingToAnotherRoom() => Assert.Equal("session", TestData.ValidationParameter(() => TestData.NewLectureHall(status: RoomStatus.Occupied, currentSession: TestData.NewActiveSession(Guid.CreateVersion7()))));
    [Fact]
    public void Constructor_RejectsAClosedSession()
    {
        Guid roomId = Guid.CreateVersion7();
        OccupancySession session = TestData.NewActiveSession(roomId);
        session.Close(CheckOutType.Manual, TestData.Now.AddMinutes(1));
        Assert.Equal("session", TestData.ValidationParameter(() => TestData.NewLectureHall(id: roomId, status: RoomStatus.Occupied, currentSession: session)));
    }
    [Fact] public void Constructor_RejectsAnEmptyId() => Assert.Equal("id", TestData.ValidationParameter(() => new LectureHall(Guid.Empty, "A", "B", 1, 10, RoomStatus.Available, 60, 0, false)));

    // ---- Version ---------------------------------------------------------------------------------------------------
    [Fact] public void Version_RejectsNegativeValues() => Assert.Equal("version", TestData.ValidationParameter(() => TestData.NewLectureHall(version: -1)));
    [Fact] public void Version_AcceptsZero() => Assert.Equal(0, TestData.NewLectureHall(version: 0).Version);
    [Fact] public void Version_IncreasesOnOccupy() { LectureHall room = TestData.NewLectureHall(version: 4); room.Occupy(TestData.NewActiveSession(room.Id)); Assert.Equal(5, room.Version); }
    [Fact] public void Version_IncreasesOnRelease() { LectureHall room = TestData.NewLectureHall(); room.Occupy(TestData.NewActiveSession(room.Id)); room.Release(); Assert.Equal(2, room.Version); }
    [Fact] public void Version_DoesNotChangeWhenReleasingAnAvailableRoom() { LectureHall room = TestData.NewLectureHall(version: 7); room.Release(); Assert.Equal(7, room.Version); }
    [Fact] public void Version_DoesNotChangeWhenOccupyFails() { LectureHall room = TestData.NewLectureHall(status: RoomStatus.Occupied, version: 3); try { room.Occupy(TestData.NewActiveSession(room.Id)); } catch (RoomNotAvailableException) { } Assert.Equal(3, room.Version); }

    // ---- IsAvailable -----------------------------------------------------------------------------------------------
    [Fact] public void IsAvailable_IsTrueForAnAvailableRoom() => Assert.True(TestData.NewLectureHall().IsAvailable());
    [Fact] public void IsAvailable_IsFalseForAnOccupiedRoom() => Assert.False(TestData.NewLectureHall(status: RoomStatus.Occupied).IsAvailable());
    [Fact] public void IsAvailable_IsFalseAfterOccupy() { LectureHall room = TestData.NewLectureHall(); room.Occupy(TestData.NewActiveSession(room.Id)); Assert.False(room.IsAvailable()); }
    [Fact] public void IsAvailable_IsTrueAfterRelease() { LectureHall room = TestData.NewLectureHall(); room.Occupy(TestData.NewActiveSession(room.Id)); room.Release(); Assert.True(room.IsAvailable()); }
    [Fact] public void IsAvailable_WorksTheSameForLabs() { Lab lab = TestData.NewLab(); lab.Occupy(TestData.NewActiveSession(lab.Id)); Assert.False(lab.IsAvailable()); }

    // ---- Occupy ----------------------------------------------------------------------------------------------------
    [Fact] public void Occupy_MovesAnAvailableRoomToOccupied() { LectureHall room = TestData.NewLectureHall(); room.Occupy(TestData.NewActiveSession(room.Id)); Assert.Equal(RoomStatus.Occupied, room.Status); }
    [Fact] public void Occupy_RemembersTheSession() { LectureHall room = TestData.NewLectureHall(); OccupancySession session = TestData.NewActiveSession(room.Id); room.Occupy(session); Assert.Same(session, room.GetCurrentSession()); }
    [Fact] public void Occupy_ThrowsRoomNotAvailableWhenAlreadyOccupied() { LectureHall room = TestData.NewLectureHall(); room.Occupy(TestData.NewActiveSession(room.Id)); Assert.Equal(room.Id, Assert.Throws<RoomNotAvailableException>(() => room.Occupy(TestData.NewActiveSession(room.Id))).RoomId); }
    [Fact] public void Occupy_RejectsANullSession() => Assert.Equal("session", TestData.ValidationParameter(() => TestData.NewLectureHall().Occupy(null!)));
    [Fact] public void Occupy_RejectsASessionOfAnotherRoom() => Assert.Equal("session", TestData.ValidationParameter(() => TestData.NewLectureHall().Occupy(TestData.NewActiveSession(Guid.CreateVersion7()))));
    [Fact]
    public void Occupy_RejectsAnAlreadyClosedSession()
    {
        LectureHall room = TestData.NewLectureHall();
        OccupancySession session = TestData.NewActiveSession(room.Id);
        session.Close(CheckOutType.Manual, TestData.Now.AddMinutes(1));
        Assert.Equal("session", TestData.ValidationParameter(() => room.Occupy(session)));
    }
    [Fact] public void Occupy_FailureLeavesTheRoomAvailable() { LectureHall room = TestData.NewLectureHall(); try { room.Occupy(TestData.NewActiveSession(Guid.CreateVersion7())); } catch (DomainValidationException) { } Assert.True(room.IsAvailable()); Assert.Null(room.GetCurrentSession()); }
    [Fact] public void Occupy_TheSecondClaimantCannotStealTheRoom() { LectureHall room = TestData.NewLectureHall(); OccupancySession first = TestData.NewActiveSession(room.Id); room.Occupy(first); try { room.Occupy(TestData.NewActiveSession(room.Id)); } catch (RoomNotAvailableException) { } Assert.Same(first, room.GetCurrentSession()); }
    [Fact] public void Occupy_WorksForLabsToo() { Lab lab = TestData.NewLab(); lab.Occupy(TestData.NewActiveSession(lab.Id)); Assert.Equal(RoomStatus.Occupied, lab.Status); }

    // ---- Release ---------------------------------------------------------------------------------------------------
    [Fact] public void Release_MovesAnOccupiedRoomToAvailable() { LectureHall room = TestData.NewLectureHall(); room.Occupy(TestData.NewActiveSession(room.Id)); room.Release(); Assert.Equal(RoomStatus.Available, room.Status); }
    [Fact] public void Release_ForgetsTheSession() { LectureHall room = TestData.NewLectureHall(); room.Occupy(TestData.NewActiveSession(room.Id)); room.Release(); Assert.Null(room.GetCurrentSession()); }
    [Fact] public void Release_IsIdempotentOnAnAvailableRoom() { LectureHall room = TestData.NewLectureHall(); room.Release(); room.Release(); Assert.Equal(RoomStatus.Available, room.Status); }
    [Fact] public void Release_WorksOnAnOccupiedRoomWhoseSessionWasNotLoaded() { LectureHall room = TestData.NewLectureHall(status: RoomStatus.Occupied); room.Release(); Assert.True(room.IsAvailable()); }
    [Fact] public void Release_AllowsTheRoomToBeOccupiedAgain() { LectureHall room = TestData.NewLectureHall(); room.Occupy(TestData.NewActiveSession(room.Id)); room.Release(); room.Occupy(TestData.NewActiveSession(room.Id)); Assert.Equal(RoomStatus.Occupied, room.Status); }
    [Fact] public void Release_DoesNotTouchTheRoomDetails() { LectureHall room = TestData.NewLectureHall(code: "Z-9"); room.Occupy(TestData.NewActiveSession(room.Id)); room.Release(); Assert.Equal("Z-9", room.Code); }

    // ---- GetCurrentSession -----------------------------------------------------------------------------------------
    [Fact] public void GetCurrentSession_IsNullForAnAvailableRoom() => Assert.Null(TestData.NewLectureHall().GetCurrentSession());
    [Fact] public void GetCurrentSession_ReturnsTheOccupyingSession() { Lab lab = TestData.NewLab(); OccupancySession session = TestData.NewActiveSession(lab.Id); lab.Occupy(session); Assert.Equal(session.Id, lab.GetCurrentSession()!.Id); }
    [Fact] public void GetCurrentSession_IsNullAfterRelease() { LectureHall room = TestData.NewLectureHall(); room.Occupy(TestData.NewActiveSession(room.Id)); room.Release(); Assert.Null(room.GetCurrentSession()); }
    [Fact] public void GetCurrentSession_IsNullForAnOccupiedRoomLoadedWithoutItsSession() => Assert.Null(TestData.NewLectureHall(status: RoomStatus.Occupied).GetCurrentSession());
    [Fact] public void GetCurrentSession_ReturnsTheSameInstanceOnEveryCall() { LectureHall room = TestData.NewLectureHall(); room.Occupy(TestData.NewActiveSession(room.Id)); Assert.Same(room.GetCurrentSession(), room.GetCurrentSession()); }

    // ---- UpdateDetails ---------------------------------------------------------------------------------------------
    [Fact]
    public void UpdateDetails_ChangesEveryField()
    {
        LectureHall room = TestData.NewLectureHall();
        room.UpdateDetails("B-7", "Annex", 3, 200, 120);
        Assert.Equal(("B-7", "Annex", 3, 200, 120), (room.Code, room.Building, room.Floor, room.Capacity, room.DefaultDurationMinutes));
    }
    [Fact]
    public void UpdateDetails_InvalidCodeChangesNothing()
    {
        LectureHall room = TestData.NewLectureHall(code: "A-101", capacity: 120);
        Assert.Equal("code", TestData.ValidationParameter(() => room.UpdateDetails("!!", "Annex", 3, 200, 120)));
        Assert.Equal(("A-101", "Main Building", 1, 120, 90), (room.Code, room.Building, room.Floor, room.Capacity, room.DefaultDurationMinutes));
    }
    [Fact]
    public void UpdateDetails_InvalidLastArgumentStillChangesNothing()
    {
        LectureHall room = TestData.NewLectureHall();
        Assert.Equal("defaultDurationMinutes", TestData.ValidationParameter(() => room.UpdateDetails("B-7", "Annex", 3, 200, 0)));
        Assert.Equal("A-101", room.Code);
        Assert.Equal(120, room.Capacity);
    }
    [Fact] public void UpdateDetails_InvalidFloorChangesNothing() { LectureHall room = TestData.NewLectureHall(); try { room.UpdateDetails("B-7", "Annex", 500, 200, 60); } catch (DomainValidationException) { } Assert.Equal("Main Building", room.Building); }
    [Fact] public void UpdateDetails_TrimsTextFields() { LectureHall room = TestData.NewLectureHall(); room.UpdateDetails(" B-7 ", " Annex ", 3, 200, 60); Assert.Equal(("B-7", "Annex"), (room.Code, room.Building)); }
    [Fact] public void UpdateDetails_DoesNotChangeStatusOrVersion() { LectureHall room = TestData.NewLectureHall(status: RoomStatus.Occupied, version: 9); room.UpdateDetails("B-7", "Annex", 3, 200, 60); Assert.Equal((RoomStatus.Occupied, 9L), (room.Status, room.Version)); }
    [Fact] public void UpdateDetails_AcceptsTheBoundaryValues() { LectureHall room = TestData.NewLectureHall(); room.UpdateDetails("X", "Y", -5, 5000, 480); Assert.Equal((-5, 5000, 480), (room.Floor, room.Capacity, room.DefaultDurationMinutes)); }
    [Fact] public void UpdateDetails_AcceptsTheCurrentValuesUnchanged() { LectureHall room = TestData.NewLectureHall(); room.UpdateDetails(room.Code, room.Building, room.Floor, room.Capacity, room.DefaultDurationMinutes); Assert.Equal("A-101", room.Code); }

    // ---- AttachQrCode ----------------------------------------------------------------------------------------------
    private static QRCode QrFor(Guid roomId) => QRCode.Generate(roomId, "https://freespace.example.edu", TestData.Now);
    [Fact] public void AttachQrCode_StartsWithoutACode() => Assert.Null(TestData.NewLectureHall().QrCode);
    [Fact] public void AttachQrCode_AttachesTheCode() { LectureHall room = TestData.NewLectureHall(); QRCode code = QrFor(room.Id); room.AttachQrCode(code); Assert.Same(code, room.QrCode); }
    [Fact] public void AttachQrCode_RejectsNull() => Assert.Equal("qrCode", TestData.ValidationParameter(() => TestData.NewLectureHall().AttachQrCode(null!)));
    [Fact] public void AttachQrCode_RejectsACodeOfAnotherRoom() => Assert.Equal("qrCode", TestData.ValidationParameter(() => TestData.NewLectureHall().AttachQrCode(QrFor(Guid.CreateVersion7()))));
    [Fact] public void AttachQrCode_AcceptsTheSameCodeAgain() { LectureHall room = TestData.NewLectureHall(); QRCode code = QrFor(room.Id); room.AttachQrCode(code); room.AttachQrCode(code); Assert.Same(code, room.QrCode); }
    [Fact] public void AttachQrCode_RejectsADifferentCodeForTheSameRoom() { LectureHall room = TestData.NewLectureHall(); room.AttachQrCode(QrFor(room.Id)); Assert.Throws<InvalidStateException>(() => room.AttachQrCode(QrFor(room.Id))); }
    [Fact] public void AttachQrCode_FailureKeepsTheOriginalCode() { LectureHall room = TestData.NewLectureHall(); QRCode original = QrFor(room.Id); room.AttachQrCode(original); try { room.AttachQrCode(QrFor(room.Id)); } catch (InvalidStateException) { } Assert.Same(original, room.QrCode); }
}

public sealed class LectureHallTests
{
    [Fact] public void RoomType_IsLectureHall() => Assert.Equal(RoomType.LectureHall, TestData.NewLectureHall().RoomType);
    [Fact] public void RoomType_IsStoredAsOne() => Assert.Equal(1, (int)TestData.NewLectureHall().RoomType);
    [Fact] public void RoomType_IsNotLab() => Assert.NotEqual(RoomType.Lab, TestData.NewLectureHall().RoomType);
    [Fact] public void RoomType_IsReadableThroughTheBaseClass() { Room room = TestData.NewLectureHall(); Assert.Equal(RoomType.LectureHall, room.RoomType); }
    [Fact] public void RoomType_DoesNotChangeWhenTheRoomIsOccupied() { LectureHall room = TestData.NewLectureHall(); room.Occupy(TestData.NewActiveSession(room.Id)); Assert.Equal(RoomType.LectureHall, room.RoomType); }

    [Fact] public void IsAmphitheater_IsPreservedWhenTrue() => Assert.True(TestData.NewLectureHall(isAmphitheater: true).IsAmphitheater);
    [Fact] public void IsAmphitheater_IsPreservedWhenFalse() => Assert.False(TestData.NewLectureHall(isAmphitheater: false).IsAmphitheater);
    [Fact] public void IsAmphitheater_IsIndependentOfCapacity() => Assert.False(TestData.NewLectureHall(capacity: 5000, isAmphitheater: false).IsAmphitheater);
    [Fact] public void IsAmphitheater_SurvivesOccupyAndRelease() { LectureHall room = TestData.NewLectureHall(isAmphitheater: true); room.Occupy(TestData.NewActiveSession(room.Id)); room.Release(); Assert.True(room.IsAmphitheater); }
    [Fact] public void IsAmphitheater_SurvivesUpdateDetails() { LectureHall room = TestData.NewLectureHall(isAmphitheater: true); room.UpdateDetails("B-1", "Annex", 1, 50, 60); Assert.True(room.IsAmphitheater); }

    [Fact] public void Inheritance_AppliesTheBaseCapacityRule() => Assert.Equal("capacity", TestData.ValidationParameter(() => TestData.NewLectureHall(capacity: 0)));
    [Fact] public void Inheritance_AppliesTheBaseCodeRule() => Assert.Equal("code", TestData.ValidationParameter(() => TestData.NewLectureHall(code: "")));
    [Fact] public void Inheritance_IsUsableThroughTheRoomBaseType() { Room room = TestData.NewLectureHall(code: "H-1"); Assert.Equal("H-1", room.Code); }
    [Fact] public void Inheritance_AllowsMixedCollectionsOfRooms() { List<Room> rooms = [TestData.NewLectureHall(), TestData.NewLab()]; Assert.Equal(new[] { RoomType.LectureHall, RoomType.Lab }, rooms.Select(room => room.RoomType).ToArray()); }
    [Fact] public void Inheritance_IsAType_OfRoom() => Assert.True(typeof(Room).IsAssignableFrom(typeof(LectureHall)));
}

public sealed class LabTests
{
    [Fact] public void RoomType_IsLab() => Assert.Equal(RoomType.Lab, TestData.NewLab().RoomType);
    [Fact] public void RoomType_IsStoredAsTwo() => Assert.Equal(2, (int)TestData.NewLab().RoomType);
    [Fact] public void RoomType_IsNotLectureHall() => Assert.NotEqual(RoomType.LectureHall, TestData.NewLab().RoomType);
    [Fact] public void RoomType_IsReadableThroughTheBaseClass() { Room room = TestData.NewLab(); Assert.Equal(RoomType.Lab, room.RoomType); }
    [Fact] public void RoomType_DiffersFromALectureHallWithTheSameDetails() => Assert.NotEqual(TestData.NewLectureHall(code: "X-1").RoomType, TestData.NewLab(code: "X-1").RoomType);

    [Fact] public void LabType_NullIsAllowed() => Assert.Null(TestData.NewLab(labType: null).LabType);
    [Fact] public void LabType_BlankBecomesNull() => Assert.Null(TestData.NewLab(labType: "   ").LabType);
    [Fact] public void LabType_IsTrimmed() => Assert.Equal("Physics", TestData.NewLab(labType: " Physics ").LabType);
    [Fact] public void LabType_AcceptsExactly64Characters() => Assert.Equal(64, TestData.NewLab(labType: TestData.Repeat('t', 64)).LabType!.Length);
    [Fact] public void LabType_Rejects65Characters() => Assert.Equal("labType", TestData.ValidationParameter(() => TestData.NewLab(labType: TestData.Repeat('t', 65))));
    [Fact] public void LabType_RejectsControlCharacters() => Assert.Equal("labType", TestData.ValidationParameter(() => TestData.NewLab(labType: "Comp\nuter")));
}

public sealed class RoomEnumTests
{
    [Theory]
    [InlineData(RoomStatus.Available, 1)]
    [InlineData(RoomStatus.Occupied, 2)]
    public void RoomEnum_StatusValuesMatchTheDatabaseMapping(RoomStatus status, int expected) => Assert.Equal(expected, (int)status);
    [Theory]
    [InlineData(RoomType.LectureHall, 1)]
    [InlineData(RoomType.Lab, 2)]
    public void RoomEnum_TypeValuesMatchTheDatabaseMapping(RoomType type, int expected) => Assert.Equal(expected, (int)type);
    [Fact] public void RoomEnum_ZeroIsNotAStatus() => Assert.False(Enum.IsDefined((RoomStatus)0));
    [Fact] public void RoomEnum_ZeroIsNotAType() => Assert.False(Enum.IsDefined((RoomType)0));
}
