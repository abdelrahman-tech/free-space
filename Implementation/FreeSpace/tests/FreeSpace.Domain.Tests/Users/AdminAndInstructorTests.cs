using FreeSpace.Domain.Common;
using FreeSpace.Domain.Devices;
using FreeSpace.Domain.Usage;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

public sealed class AdminTests
{
    [Fact] public void Office_NullIsAllowed() => Assert.Null(TestData.NewAdmin(office: null).Office);
    [Fact] public void Office_BlankBecomesNull() => Assert.Null(TestData.NewAdmin(office: "  ").Office);
    [Fact] public void Office_IsTrimmed() => Assert.Equal("Student Affairs", TestData.NewAdmin(office: "  Student Affairs ").Office);
    [Fact] public void Office_AcceptsExactly100Characters() => Assert.Equal(100, TestData.NewAdmin(office: TestData.Repeat('o', 100)).Office!.Length);
    [Fact] public void Office_Rejects101Characters() => Assert.Equal("office", TestData.ValidationParameter(() => TestData.NewAdmin(office: TestData.Repeat('o', 101))));
    [Fact] public void Office_RejectsControlCharacters() => Assert.Equal("office", TestData.ValidationParameter(() => TestData.NewAdmin(office: "Student\tAffairs")));

    [Fact] public void UserType_IsAdmin() => Assert.Equal(UserType.Admin, TestData.NewAdmin().UserType);
    [Fact] public void UserType_IsNotInstructor() => Assert.NotEqual(UserType.Instructor, TestData.NewAdmin().UserType);
    [Fact] public void UserType_IsReadableThroughTheBaseClass() { User user = TestData.NewAdmin(); Assert.Equal(UserType.Admin, user.UserType); }
    [Fact] public void UserType_IsStoredAsTwo() => Assert.Equal(2, (int)TestData.NewAdmin().UserType);
    [Fact] public void UserType_SurvivesDeactivation() { Admin admin = TestData.NewAdmin(); admin.Deactivate(); Assert.Equal(UserType.Admin, admin.UserType); }
}

public sealed class InstructorTests
{
    // ---- EmployeeId ------------------------------------------------------------------------------------------------
    [Fact] public void EmployeeId_IsRequired() => Assert.Equal("employeeId", TestData.ValidationParameter(() => TestData.NewInstructor(employeeId: "")));
    [Fact] public void EmployeeId_IsTrimmed() => Assert.Equal("E1", TestData.NewInstructor(employeeId: "  E1 ").EmployeeId);
    [Fact] public void EmployeeId_AcceptsExactly32Characters() => Assert.Equal(32, TestData.NewInstructor(employeeId: TestData.Repeat('e', 32)).EmployeeId.Length);
    [Fact] public void EmployeeId_Rejects33Characters() => Assert.Equal("employeeId", TestData.ValidationParameter(() => TestData.NewInstructor(employeeId: TestData.Repeat('e', 33))));
    [Fact] public void EmployeeId_RejectsNull() => Assert.Equal("employeeId", TestData.ValidationParameter(() => TestData.NewInstructor(employeeId: null!)));
    [Fact] public void EmployeeId_IsPreserved() => Assert.Equal("EMP-001", TestData.NewInstructor().EmployeeId);

    // ---- Title / Department / UserType ----------------------------------------------------------------------------
    [Fact] public void Title_AcceptsDoctor() => Assert.Equal(InstructorTitle.Doctor, TestData.NewInstructor(title: InstructorTitle.Doctor).Title);
    [Fact] public void Title_AcceptsTeachingAssistant() => Assert.Equal(InstructorTitle.TeachingAssistant, TestData.NewInstructor(title: InstructorTitle.TeachingAssistant).Title);
    [Fact] public void Title_RejectsZero() => Assert.Equal("title", TestData.ValidationParameter(() => TestData.NewInstructor(title: (InstructorTitle)0)));
    [Fact] public void Title_RejectsOutOfRangeValues() => Assert.Equal("title", TestData.ValidationParameter(() => TestData.NewInstructor(title: (InstructorTitle)99)));
    [Fact] public void Title_RejectsNegativeValues() => Assert.Equal("title", TestData.ValidationParameter(() => TestData.NewInstructor(title: (InstructorTitle)(-1))));

    [Fact] public void Department_NullIsAllowed() => Assert.Null(TestData.NewInstructor(department: null).Department);
    [Fact] public void Department_BlankBecomesNull() => Assert.Null(TestData.NewInstructor(department: " ").Department);
    [Fact] public void Department_IsTrimmed() => Assert.Equal("Physics", TestData.NewInstructor(department: " Physics ").Department);
    [Fact] public void Department_AcceptsExactly100Characters() => Assert.Equal(100, TestData.NewInstructor(department: TestData.Repeat('d', 100)).Department!.Length);
    [Fact] public void Department_Rejects101Characters() => Assert.Equal("department", TestData.ValidationParameter(() => TestData.NewInstructor(department: TestData.Repeat('d', 101))));

    [Fact] public void UserType_IsInstructor() => Assert.Equal(UserType.Instructor, TestData.NewInstructor().UserType);
    [Fact] public void UserType_IsNotAdmin() => Assert.NotEqual(UserType.Admin, TestData.NewInstructor().UserType);
    [Fact] public void UserType_IsStoredAsOne() => Assert.Equal(1, (int)TestData.NewInstructor().UserType);
    [Fact] public void UserType_IsReadableThroughTheBaseClass() { User user = TestData.NewInstructor(); Assert.Equal(UserType.Instructor, user.UserType); }
    [Fact] public void UserType_SurvivesDeactivation() { Instructor instructor = TestData.NewInstructor(); instructor.Deactivate(); Assert.Equal(UserType.Instructor, instructor.UserType); }

    // ---- AddDevice -------------------------------------------------------------------------------------------------
    [Fact] public void AddDevice_AttachesTheDevice() { Instructor instructor = TestData.NewInstructor(); Device device = TestData.NewPendingDevice(instructor.Id); instructor.AddDevice(device); Assert.Same(device, Assert.Single(instructor.Devices)); }
    [Fact] public void AddDevice_RejectsNull() => Assert.Equal("device", TestData.ValidationParameter(() => TestData.NewInstructor().AddDevice(null!)));
    [Fact] public void AddDevice_RejectsADeviceOwnedBySomeoneElse() => Assert.Equal("device", TestData.ValidationParameter(() => TestData.NewInstructor().AddDevice(TestData.NewPendingDevice(Guid.CreateVersion7()))));
    [Fact] public void AddDevice_RejectsTheSameDeviceTwice() { Instructor instructor = TestData.NewInstructor(); Device device = TestData.NewPendingDevice(instructor.Id); instructor.AddDevice(device); Assert.Throws<InvalidStateException>(() => instructor.AddDevice(device)); }
    [Fact]
    public void AddDevice_RejectsTheSamePublicKeyUnderANewDeviceId()
    {
        Instructor instructor = TestData.NewInstructor();
        string key = TestData.NewPublicKeyBase64();
        instructor.AddDevice(TestData.NewPendingDevice(instructor.Id, key));
        Assert.Throws<InvalidStateException>(() => instructor.AddDevice(TestData.NewPendingDevice(instructor.Id, key)));
    }
    [Fact] public void AddDevice_AcceptsSeveralDistinctDevices() { Instructor instructor = TestData.NewInstructor(); instructor.AddDevice(TestData.NewPendingDevice(instructor.Id)); instructor.AddDevice(TestData.NewPendingDevice(instructor.Id)); Assert.Equal(2, instructor.Devices.Count); }
    [Fact] public void AddDevice_KeepsInsertionOrder() { Instructor instructor = TestData.NewInstructor(); Device first = TestData.NewPendingDevice(instructor.Id); Device second = TestData.NewPendingDevice(instructor.Id); instructor.AddDevice(first); instructor.AddDevice(second); Assert.Same(second, instructor.Devices[1]); }
    [Fact] public void AddDevice_FailureLeavesTheListUnchanged() { Instructor instructor = TestData.NewInstructor(); try { instructor.AddDevice(TestData.NewPendingDevice(Guid.CreateVersion7())); } catch (DomainValidationException) { } Assert.Empty(instructor.Devices); }

    // ---- HasUsableDevice -------------------------------------------------------------------------------------------
    [Fact] public void HasUsableDevice_IsFalseWithoutDevices() => Assert.False(TestData.NewInstructor().HasUsableDevice());
    [Fact] public void HasUsableDevice_IsFalseForOnlyPendingDevices() { Instructor instructor = TestData.NewInstructor(); instructor.AddDevice(TestData.NewPendingDevice(instructor.Id)); Assert.False(instructor.HasUsableDevice()); }
    [Fact] public void HasUsableDevice_IsTrueForAnApprovedDevice() { Instructor instructor = TestData.NewInstructor(); instructor.AddDevice(TestData.NewApprovedDevice(instructor.Id)); Assert.True(instructor.HasUsableDevice()); }
    [Fact] public void HasUsableDevice_IsFalseForOnlyRevokedDevices() { Instructor instructor = TestData.NewInstructor(); Device device = TestData.NewApprovedDevice(instructor.Id); device.Revoke(); instructor.AddDevice(device); Assert.False(instructor.HasUsableDevice()); }
    [Fact] public void HasUsableDevice_IsTrueWhenOneOfManyIsApproved() { Instructor instructor = TestData.NewInstructor(); instructor.AddDevice(TestData.NewPendingDevice(instructor.Id)); instructor.AddDevice(TestData.NewApprovedDevice(instructor.Id)); Assert.True(instructor.HasUsableDevice()); }
    [Fact] public void HasUsableDevice_BecomesFalseWhenTheDeviceIsRevokedLater() { Instructor instructor = TestData.NewInstructor(); Device device = TestData.NewApprovedDevice(instructor.Id); instructor.AddDevice(device); device.Revoke(); Assert.False(instructor.HasUsableDevice()); }

    // ---- Devices (exposed view) -----------------------------------------------------------------------------------
    [Fact] public void Devices_IsEmptyInitially() => Assert.Empty(TestData.NewInstructor().Devices);
    [Fact] public void Devices_CannotBeCastBackToAMutableList() => Assert.False(TestData.NewInstructor().Devices is List<Device>);
    [Fact] public void Devices_RejectsMutationThroughTheListInterface() { Instructor instructor = TestData.NewInstructor(); Assert.Throws<NotSupportedException>(() => ((IList<Device>)instructor.Devices).Add(TestData.NewPendingDevice(instructor.Id))); }
    [Fact] public void Devices_ReflectsDevicesAddedAfterwards() { Instructor instructor = TestData.NewInstructor(); IReadOnlyList<Device> view = instructor.Devices; instructor.AddDevice(TestData.NewPendingDevice(instructor.Id)); Assert.Equal(1, view.Count); }
    [Fact] public void Devices_ExposesTheOwner() { Instructor instructor = TestData.NewInstructor(); instructor.AddDevice(TestData.NewPendingDevice(instructor.Id)); Assert.Equal(instructor.Id, instructor.Devices[0].InstructorId); }

    // ---- AttachSession / GetActiveSession --------------------------------------------------------------------------
    private static OccupancySession SessionFor(Instructor instructor, DateTimeOffset? checkIn = null) => OccupancySession.Start(Guid.CreateVersion7(), instructor.Id, Guid.CreateVersion7(), checkIn ?? TestData.Now, 60);

    [Fact] public void AttachSession_MakesTheSessionVisibleAsActive() { Instructor instructor = TestData.NewInstructor(); OccupancySession session = SessionFor(instructor); instructor.AttachSession(session); Assert.Same(session, instructor.GetActiveSession()); }
    [Fact] public void AttachSession_RejectsNull() => Assert.Equal("session", TestData.ValidationParameter(() => TestData.NewInstructor().AttachSession(null!)));
    [Fact] public void AttachSession_RejectsASessionOfAnotherInstructor() => Assert.Equal("session", TestData.ValidationParameter(() => TestData.NewInstructor().AttachSession(SessionFor(TestData.NewInstructor()))));
    [Fact] public void AttachSession_RejectsTheSameSessionTwice() { Instructor instructor = TestData.NewInstructor(); OccupancySession session = SessionFor(instructor); instructor.AttachSession(session); Assert.Throws<InvalidStateException>(() => instructor.AttachSession(session)); }
    [Fact] public void AttachSession_AcceptsManyClosedSessions() { Instructor instructor = TestData.NewInstructor(); for (int index = 0; index < 5; index++) { OccupancySession session = SessionFor(instructor); session.Close(CheckOutType.Manual, TestData.Now.AddMinutes(10)); instructor.AttachSession(session); } Assert.Null(instructor.GetActiveSession()); }
    [Fact] public void AttachSession_FailureLeavesNoActiveSession() { Instructor instructor = TestData.NewInstructor(); try { instructor.AttachSession(SessionFor(TestData.NewInstructor())); } catch (DomainValidationException) { } Assert.Null(instructor.GetActiveSession()); }
    [Fact] public void AttachSession_AcceptsASessionAlreadyClosedBeforeAttaching() { Instructor instructor = TestData.NewInstructor(); OccupancySession session = SessionFor(instructor); session.Close(CheckOutType.Auto, TestData.Now.AddMinutes(60)); instructor.AttachSession(session); Assert.Null(instructor.GetActiveSession()); }

    [Fact] public void GetActiveSession_IsNullWithoutSessions() => Assert.Null(TestData.NewInstructor().GetActiveSession());
    [Fact] public void GetActiveSession_IsNullWhenAllSessionsAreClosed() { Instructor instructor = TestData.NewInstructor(); OccupancySession session = SessionFor(instructor); instructor.AttachSession(session); session.Close(CheckOutType.Manual, TestData.Now.AddMinutes(5)); Assert.Null(instructor.GetActiveSession()); }
    [Fact] public void GetActiveSession_FindsTheOneActiveAmongClosedOnes() { Instructor instructor = TestData.NewInstructor(); OccupancySession closed = SessionFor(instructor); closed.Close(CheckOutType.Manual, TestData.Now.AddMinutes(5)); OccupancySession active = SessionFor(instructor, TestData.Now.AddHours(1)); instructor.AttachSession(closed); instructor.AttachSession(active); Assert.Same(active, instructor.GetActiveSession()); }
    [Fact] public void GetActiveSession_ThrowsWhenTwoSessionsAreActive() { Instructor instructor = TestData.NewInstructor(); instructor.AttachSession(SessionFor(instructor)); instructor.AttachSession(SessionFor(instructor)); Assert.Throws<InvalidStateException>(() => instructor.GetActiveSession()); }
    [Fact] public void GetActiveSession_RecoversOnceTheExtraSessionIsClosed() { Instructor instructor = TestData.NewInstructor(); OccupancySession first = SessionFor(instructor); OccupancySession second = SessionFor(instructor); instructor.AttachSession(first); instructor.AttachSession(second); first.Close(CheckOutType.Manual, TestData.Now.AddMinutes(1)); Assert.Same(second, instructor.GetActiveSession()); }
    [Fact] public void GetActiveSession_ReflectsAutoCheckout() { Instructor instructor = TestData.NewInstructor(); OccupancySession session = SessionFor(instructor); instructor.AttachSession(session); session.Close(CheckOutType.Auto, session.ExpectedEndTime); Assert.Null(instructor.GetActiveSession()); }
}
