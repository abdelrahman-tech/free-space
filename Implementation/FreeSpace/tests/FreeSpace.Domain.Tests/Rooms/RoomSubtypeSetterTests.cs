using FreeSpace.Domain.Common;
using FreeSpace.Domain.Rooms;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

public sealed class LectureHallSetterTests
{
    [Fact] public void SetAmphitheater_True_SetsTheFlag() { LectureHall hall = TestData.NewLectureHall(isAmphitheater: false); hall.SetAmphitheater(true); Assert.True(hall.IsAmphitheater); }
    [Fact] public void SetAmphitheater_False_ClearsTheFlag() { LectureHall hall = TestData.NewLectureHall(isAmphitheater: true); hall.SetAmphitheater(false); Assert.False(hall.IsAmphitheater); }
    [Fact] public void SetAmphitheater_SameValueTwice_IsIdempotent() { LectureHall hall = TestData.NewLectureHall(); hall.SetAmphitheater(true); hall.SetAmphitheater(true); Assert.True(hall.IsAmphitheater); }
    [Fact] public void SetAmphitheater_Toggling_EndsWithTheLastValue() { LectureHall hall = TestData.NewLectureHall(); hall.SetAmphitheater(true); hall.SetAmphitheater(false); hall.SetAmphitheater(true); Assert.True(hall.IsAmphitheater); }
    [Fact] public void SetAmphitheater_DoesNotTouchOtherState() { LectureHall hall = TestData.NewLectureHall(code: "A-7", capacity: 55, version: 4); hall.SetAmphitheater(true); Assert.Equal(("A-7", 55, 4L), (hall.Code, hall.Capacity, hall.Version)); }
    [Fact] public void SetAmphitheater_KeepsTheRoomAvailable() { LectureHall hall = TestData.NewLectureHall(); hall.SetAmphitheater(true); Assert.True(hall.IsAvailable()); }
    [Fact] public void SetAmphitheater_ReportsTheLectureHallType() { LectureHall hall = TestData.NewLectureHall(); hall.SetAmphitheater(true); Assert.Equal(RoomType.LectureHall, hall.RoomType); }
}

public sealed class LabSetterTests
{
    [Fact] public void SetLabType_Text_ReplacesTheType() { Lab lab = TestData.NewLab(labType: "Computer"); lab.SetLabType("Robotics"); Assert.Equal("Robotics", lab.LabType); }
    [Fact] public void SetLabType_Null_ClearsTheType() { Lab lab = TestData.NewLab(labType: "Computer"); lab.SetLabType(null); Assert.Null(lab.LabType); }
    [Fact] public void SetLabType_BlankText_ClearsTheType() { Lab lab = TestData.NewLab(labType: "Computer"); lab.SetLabType("   "); Assert.Null(lab.LabType); }
    [Fact] public void SetLabType_TextWithPadding_IsTrimmed() { Lab lab = TestData.NewLab(); lab.SetLabType("  Networks  "); Assert.Equal("Networks", lab.LabType); }
    [Fact] public void SetLabType_ExactlySixtyFourCharacters_IsAccepted() { Lab lab = TestData.NewLab(); lab.SetLabType(TestData.Repeat('L', Lab.MaximumLabTypeLength)); Assert.Equal(64, lab.LabType!.Length); }
    [Fact] public void SetLabType_SixtyFiveCharacters_IsRejected() => Assert.Equal("labType", TestData.ValidationParameter(() => TestData.NewLab().SetLabType(TestData.Repeat('L', Lab.MaximumLabTypeLength + 1))));
    [Fact] public void SetLabType_Rejected_LeavesThePreviousTypeUntouched() { Lab lab = TestData.NewLab(labType: "Computer"); Assert.Throws<DomainValidationException>(() => lab.SetLabType(TestData.Repeat('L', 65))); Assert.Equal("Computer", lab.LabType); }
    [Fact] public void SetLabType_ReportsTheLabType() { Lab lab = TestData.NewLab(); lab.SetLabType("Chemistry"); Assert.Equal(RoomType.Lab, lab.RoomType); }
}

public sealed class QrBaseUrlNormalizationTests
{
    [Theory]
    [InlineData("https://freespace.example.edu", "https://freespace.example.edu")]
    [InlineData("https://freespace.example.edu/", "https://freespace.example.edu")]
    [InlineData("  https://freespace.example.edu//  ", "https://freespace.example.edu")]
    [InlineData("https://example.edu/apps/free-space/", "https://example.edu/apps/free-space")]
    [InlineData("http://localhost:5000/", "http://localhost:5000")]
    [InlineData("HTTPS://Example.EDU", "https://example.edu")]
    public void NormalizeBaseUrl_ValidUrl_IsTrimmedAndLosesTrailingSlashes(string input, string expected) => Assert.Equal(expected, QRCode.NormalizeBaseUrl(input));

    [Fact] public void NormalizeBaseUrl_Result_CanBeUsedToBuildTheScanPayload() => Assert.Equal("https://example.edu/scan.html?t=abc", QRCode.NormalizeBaseUrl("https://example.edu/") + QRCode.ScanPagePath + "?t=abc");
}

public sealed class QrBaseUrlRejectionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("example.edu")]
    [InlineData("ftp://example.edu")]
    [InlineData("https://user@example.edu")]
    [InlineData("https://example.edu?x=1")]
    [InlineData("https://example.edu#top")]
    public void NormalizeBaseUrl_UnusableUrl_IsRejected(string? input) => Assert.Equal("baseUrl", TestData.ValidationParameter(() => QRCode.NormalizeBaseUrl(input)));
}
