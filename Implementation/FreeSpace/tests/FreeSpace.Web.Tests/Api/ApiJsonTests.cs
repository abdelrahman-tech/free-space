using System.Reflection;
using System.Text.Json;
using FreeSpace.Domain.Users;
using FreeSpace.TestKit;
using FreeSpace.Web.Api;

namespace FreeSpace.Web.Tests.Api;

public sealed class MinutePrecisionTimeOnlyConverterTests
{
    private static readonly JsonSerializerOptions Options = ApiJson.CreateOptions();

    [Theory]
    [InlineData("\"08:30\"", 8, 30, 0)]
    [InlineData("\"08:30:00\"", 8, 30, 0)]
    [InlineData("\"00:00\"", 0, 0, 0)]
    [InlineData("\"23:59\"", 23, 59, 0)]
    [InlineData("\"23:59:59\"", 23, 59, 59)]
    public void Read_AcceptedForms(string json, int hour, int minute, int second)
        => Assert.Equal(new TimeOnly(hour, minute, second), JsonSerializer.Deserialize<TimeOnly>(json, Options));

    [Theory]
    [InlineData("\"8:30\"")]
    [InlineData("\"24:00\"")]
    [InlineData("\"08:60\"")]
    [InlineData("\"\"")]
    [InlineData("null")]
    [InlineData("830")]
    [InlineData("\"08:30:15.5\"")]
    [InlineData("\"08:30 PM\"")]
    [InlineData("\" 08:30\"")]
    public void Reject_MalformedTimes(string json) => Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TimeOnly>(json, Options));

    [Fact]
    public void Write_WholeMinute_UsesHoursAndMinutesOnly() => Assert.Equal("\"08:30\"", JsonSerializer.Serialize(new TimeOnly(8, 30), Options));

    [Fact]
    public void Write_Midnight_IsZeroPadded() => Assert.Equal("\"00:00\"", JsonSerializer.Serialize(TimeOnly.MinValue, Options));

    [Fact]
    public void Write_NonZeroSeconds_AreKept() => Assert.Equal("\"08:30:15\"", JsonSerializer.Serialize(new TimeOnly(8, 30, 15), Options));

    [Fact]
    public void Write_SubSecondPrecision_IsTruncatedToSecondsInsteadOfProducingAnUnreadableValue()
    {
        string json = JsonSerializer.Serialize(new TimeOnly(8, 30, 0, 500), Options);
        Assert.Equal("\"08:30:00\"", json);
        Assert.Equal(new TimeOnly(8, 30), JsonSerializer.Deserialize<TimeOnly>(json, Options));
    }

    [Fact]
    public void Write_EveryMinuteOfTheDay_RoundTripsExactly()
    {
        for (int minuteOfDay = 0; minuteOfDay < 1440; minuteOfDay++)
        {
            TimeOnly original = new(minuteOfDay / 60, minuteOfDay % 60);
            Assert.Equal(original, JsonSerializer.Deserialize<TimeOnly>(JsonSerializer.Serialize(original, Options), Options));
        }
    }
}

public sealed class ApiJsonDialectTests
{
    private static readonly JsonSerializerOptions Options = ApiJson.CreateOptions();

    private sealed record Sample(UserType Kind, int Count, DateOnly Day, Dictionary<string, int>? Totals = null);

    [Fact]
    public void Dialect_PropertyNamesAreCamelCase()
        => Assert.Equal("{\"kind\":\"instructor\",\"count\":3,\"day\":\"2026-11-06\",\"totals\":null}", JsonSerializer.Serialize(new Sample(UserType.Instructor, 3, new DateOnly(2026, 11, 6)), Options));

    [Fact]
    public void Dialect_EnumsAreReadCaseInsensitivelyButNeverFromIntegers()
    {
        Assert.Equal(UserType.Admin, JsonSerializer.Deserialize<UserType>("\"admin\"", Options));
        Assert.Equal(UserType.Admin, JsonSerializer.Deserialize<UserType>("\"ADMIN\"", Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UserType>("1", Options));
    }

    [Fact]
    public void Dialect_UnknownEnumName_IsRejected() => Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UserType>("\"janitor\"", Options));

    [Fact]
    public void Dialect_NumbersMustBeNumbers_NotStrings() => Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Sample>("{\"kind\":\"admin\",\"count\":\"5\",\"day\":\"2026-11-06\"}", Options));

    [Fact]
    public void Dialect_InvalidCalendarDate_IsRejected() => Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DateOnly>("\"2026-02-30\"", Options));

    [Fact]
    public void Dialect_DictionaryKeysAreCamelCased()
        => Assert.Equal("{\"mondayTotal\":2}", JsonSerializer.Serialize(new Dictionary<string, int> { ["MondayTotal"] = 2 }, Options));

    [Fact]
    public void Dialect_UnknownProperties_AreIgnoredRatherThanBindingToProtectedFields()
    {
        Sample sample = JsonSerializer.Deserialize<Sample>("{\"kind\":\"admin\",\"count\":1,\"day\":\"2026-11-06\",\"isActive\":false}", Options)!;
        Assert.Equal(1, sample.Count);
    }
}

public sealed class DtoExposureTests
{
    private static readonly Type[] ResponseTypes = typeof(UserDto).Assembly.GetTypes()
        .Where(type => type.Namespace == "FreeSpace.Web.Api" && type.Name.EndsWith("Dto", StringComparison.Ordinal))
        .ToArray();

    private static IEnumerable<string> MemberNames(Type type) => type.GetProperties().Select(property => property.Name);

    [Fact]
    public void Dto_ThereAreResponseTypesToInspect() => Assert.True(ResponseTypes.Length >= 10);

    [Fact]
    public void Dto_NoResponseTypeHasAPasswordHashSecretOrPrivateKeyMember()
    {
        string[] forbidden = ["assword", "Hash", "Secret", "PrivateKey", "Salt"];
        foreach (Type type in ResponseTypes)
            foreach (string name in MemberNames(type))
                Assert.False(forbidden.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)), $"{type.Name}.{name} looks like credential material.");
    }

    [Fact]
    public void Dto_UserDto_ExposesExactlyTheProfileFields()
        => Assert.Equal(
            new[] { "CreatedAt", "Department", "Email", "EmployeeId", "FullName", "Id", "IsActive", "Office", "Permissions", "Title", "UserType", "Username" },
            MemberNames(typeof(UserDto)).Order(StringComparer.Ordinal).ToArray());

    [Fact]
    public void Dto_DeviceDto_CarriesAFingerprintButNeverTheKeyMaterial()
    {
        string[] names = MemberNames(typeof(DeviceDto)).ToArray();
        Assert.Contains("KeyFingerprint", names);
        Assert.False(names.Any(name => name.Contains("PublicKey", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void Dto_RoomStatusDto_NamesTheOccupantButNeverIdentifiesTheirAccount()
    {
        string[] names = MemberNames(typeof(RoomStatusDto)).ToArray();
        foreach (string forbidden in new[] { "InstructorId", "UserId", "Email", "Username", "EmployeeId", "DeviceId" })
            Assert.DoesNotContain(forbidden, names);
        Assert.Contains("OccupiedByName", names);
    }

    [Fact]
    public void Dto_OccupancyDto_DoesNotRevealWhoOrWhichDevice()
    {
        string[] names = MemberNames(typeof(OccupancyDto)).ToArray();
        Assert.DoesNotContain("InstructorId", names);
        Assert.DoesNotContain("DeviceId", names);
    }

    [Fact]
    public void Dto_EveryResponseTypeIsImmutable()
    {
        foreach (Type type in ResponseTypes)
            foreach (PropertyInfo property in type.GetProperties())
            {
                MethodInfo? setter = property.SetMethod;
                bool initOnly = setter?.ReturnParameter.GetRequiredCustomModifiers().Any(modifier => modifier.FullName == "System.Runtime.CompilerServices.IsExternalInit") == true;
                Assert.True(setter is null || initOnly, $"{type.Name}.{property.Name} has a public setter.");
            }
    }
}
