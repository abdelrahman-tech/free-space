using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Postgres;

public sealed class PgParameterEncoderScalarTests
{
    [Fact] public void Encode_Null_IsSqlNull() => Assert.Null(PgParameterEncoder.Encode(null));
    [Fact] public void Encode_DbNull_IsSqlNull() => Assert.Null(PgParameterEncoder.Encode(DBNull.Value));
    [Fact] public void Encode_String_IsPassedThroughUnchanged() => Assert.Equal("O'Brien; DROP TABLE x;--", PgParameterEncoder.Encode("O'Brien; DROP TABLE x;--"));
    [Fact] public void Encode_EmptyString_IsEmptyNotNull() => Assert.Equal(string.Empty, PgParameterEncoder.Encode(string.Empty));
    [Fact] public void Encode_StringWithNul_Throws() => Assert.Throws<ArgumentException>(() => PgParameterEncoder.Encode("a\0b"));
    [Fact] public void Encode_Guid_UsesTheHyphenatedLowerCaseForm() => Assert.Equal("00000000-0000-0000-0000-0000000000a1", PgParameterEncoder.Encode(Guid.Parse("00000000-0000-0000-0000-0000000000A1")));
    [Fact] public void Encode_Booleans_UseTAndF() { Assert.Equal("t", PgParameterEncoder.Encode(true)); Assert.Equal("f", PgParameterEncoder.Encode(false)); }
    [Fact] public void Encode_IntegerWidths_UseInvariantDigits() { Assert.Equal("-2147483648", PgParameterEncoder.Encode(int.MinValue)); Assert.Equal("9223372036854775807", PgParameterEncoder.Encode(long.MaxValue)); Assert.Equal("-32768", PgParameterEncoder.Encode(short.MinValue)); Assert.Equal("255", PgParameterEncoder.Encode(byte.MaxValue)); }
    [Fact] public void Encode_ByteArray_UsesTheHexFormat() => Assert.Equal("\\x00ff10", PgParameterEncoder.Encode(new byte[] { 0, 255, 16 }));
    [Fact] public void Encode_EmptyByteArray_IsAnEmptyHexLiteral() => Assert.Equal("\\x", PgParameterEncoder.Encode(Array.Empty<byte>()));
}

public sealed class PgParameterEncoderTemporalTests
{
    [Fact] public void Encode_DateTimeOffset_IsConvertedToUtc() => Assert.Equal("2026-10-05 07:05:00.000000+00", PgParameterEncoder.Encode(new DateTimeOffset(2026, 10, 5, 10, 5, 0, TimeSpan.FromHours(3))));
    [Fact] public void Encode_DateTimeOffset_KeepsMicroseconds() => Assert.Equal("2026-01-01 00:00:00.123456+00", PgParameterEncoder.Encode(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(1_234_560)));
    [Fact] public void Encode_DateTimeOffset_DropsTheSeventhTickDigitInsteadOfRounding() => Assert.Equal("2026-01-01 00:00:00.000000+00", PgParameterEncoder.Encode(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(9)));
    [Fact] public void Encode_DateTimeOffset_MinimumValue() => Assert.Equal("0001-01-01 00:00:00.000000+00", PgParameterEncoder.Encode(DateTimeOffset.MinValue));
    [Fact] public void Encode_DateTimeOffset_MaximumValueRoundsDownToMicroseconds() => Assert.Equal("9999-12-31 23:59:59.999999+00", PgParameterEncoder.Encode(DateTimeOffset.MaxValue));
    [Fact] public void Encode_DateOnly_IsIsoDate() => Assert.Equal("2026-02-28", PgParameterEncoder.Encode(new DateOnly(2026, 2, 28)));
    [Fact] public void Encode_TimeOnly_IsTruncatedToMicroseconds() => Assert.Equal("23:59:59.999999", PgParameterEncoder.Encode(TimeOnly.MaxValue));
    [Fact] public void Encode_TimeOnlyMidnight_IsAllZeros() => Assert.Equal("00:00:00.000000", PgParameterEncoder.Encode(TimeOnly.MinValue));
    [Fact] public void Encode_DateTime_IsRejectedBecauseItsInstantIsAmbiguous() => Assert.Throws<ArgumentException>(() => PgParameterEncoder.Encode(DateTime.UtcNow));
    [Fact] public void Encode_UnsupportedType_NamesTheTypeInTheError() => Assert.Contains("Double", Assert.Throws<ArgumentException>(() => PgParameterEncoder.Encode(1.5)).Message);
}

public sealed class PgParameterEncoderTruncationTests
{
    private static readonly DateTimeOffset Base = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact] public void TruncateToMicroseconds_WholeMicrosecond_IsUnchanged() => Assert.Equal(Base.AddTicks(10), PgParameterEncoder.TruncateToMicroseconds(Base.AddTicks(10)));
    [Fact] public void TruncateToMicroseconds_ExtraTick_IsDropped() => Assert.Equal(Base.AddTicks(10), PgParameterEncoder.TruncateToMicroseconds(Base.AddTicks(19)));
    [Fact] public void TruncateToMicroseconds_NonUtcOffset_ResultIsUtc() => Assert.Equal(TimeSpan.Zero, PgParameterEncoder.TruncateToMicroseconds(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(2))).Offset);
    [Fact] public void TruncateToMicroseconds_PreservesTheInstant() => Assert.Equal(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero), PgParameterEncoder.TruncateToMicroseconds(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(2))));
    [Fact] public void TruncateToMicroseconds_NineTicks_BecomeZero() => Assert.Equal(Base, PgParameterEncoder.TruncateToMicroseconds(Base.AddTicks(9)));
    [Fact] public void TruncateToMicroseconds_IsIdempotent() { DateTimeOffset once = PgParameterEncoder.TruncateToMicroseconds(Base.AddTicks(1234567)); Assert.Equal(once, PgParameterEncoder.TruncateToMicroseconds(once)); }
}

public sealed class PgValueParserUuidAndBoolTests
{
    [Fact] public void ParseUuid_HyphenatedForm_Parses() => Assert.Equal(Guid.Parse("00000000-0000-0000-0000-0000000000a1"), PgValueParser.ParseUuid("00000000-0000-0000-0000-0000000000a1"));
    [Fact] public void ParseUuid_UpperCase_Parses() => Assert.Equal(Guid.Parse("AAAAAAAA-0000-0000-0000-000000000001"), PgValueParser.ParseUuid("AAAAAAAA-0000-0000-0000-000000000001"));
    [Fact] public void ParseUuid_WithoutHyphens_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseUuid("000000000000000000000000000000a1"));
    [Fact] public void ParseUuid_WithBraces_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseUuid("{00000000-0000-0000-0000-0000000000a1}"));
    [Fact] public void ParseUuid_Empty_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseUuid(string.Empty));
    [Fact] public void ParseUuid_Garbage_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseUuid("not-a-uuid"));

    [Fact] public void ParseBool_T_IsTrue() => Assert.True(PgValueParser.ParseBool("t"));
    [Fact] public void ParseBool_F_IsFalse() => Assert.False(PgValueParser.ParseBool("f"));
    [Theory]
    [InlineData("true")]
    [InlineData("T")]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("tt")]
    public void ParseBool_AnythingElse_IsRejected(string text) => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseBool(text));
}

public sealed class PgValueParserNumberAndTimeTests
{
    [Theory]
    [InlineData("0", 0L)]
    [InlineData("-1", -1L)]
    [InlineData("9223372036854775807", long.MaxValue)]
    [InlineData("-9223372036854775808", long.MinValue)]
    [InlineData("+7", 7L)]
    public void ParseInteger_ValidText_Parses(string text, long expected) => Assert.Equal(expected, PgValueParser.ParseInteger(text));

    [Theory]
    [InlineData("")]
    [InlineData("1.5")]
    [InlineData("9223372036854775808")]
    [InlineData("1e3")]
    [InlineData(" 1")]
    public void ParseInteger_InvalidText_IsRejected(string text) => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseInteger(text));

    [Fact] public void ParseDate_IsoDate_Parses() => Assert.Equal(new DateOnly(2026, 2, 28), PgValueParser.ParseDate("2026-02-28"));
    [Fact] public void ParseDate_LeapDay_Parses() => Assert.Equal(new DateOnly(2028, 2, 29), PgValueParser.ParseDate("2028-02-29"));
    [Fact] public void ParseDate_NonLeapFeb29_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseDate("2026-02-29"));
    [Fact] public void ParseDate_Infinity_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseDate("infinity"));
    [Fact] public void ParseDate_WrongOrder_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseDate("28-02-2026"));
    [Fact] public void ParseDate_BcSuffix_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseDate("0100-01-01 BC"));

    [Fact] public void ParseTime_WithoutFraction_Parses() => Assert.Equal(new TimeOnly(10, 30), PgValueParser.ParseTime("10:30:00"));
    [Fact] public void ParseTime_WithMicroseconds_Parses() => Assert.Equal(new TimeOnly(23, 59, 59).Add(TimeSpan.FromTicks(9_999_990)), PgValueParser.ParseTime("23:59:59.999999"));
    [Fact] public void ParseTime_ShortFraction_Parses() => Assert.Equal(new TimeOnly(1, 2, 3).Add(TimeSpan.FromMilliseconds(500)), PgValueParser.ParseTime("01:02:03.5"));
    [Fact] public void ParseTime_TwentyFourHundred_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseTime("24:00:00"));
    [Fact] public void ParseTime_WithoutSeconds_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseTime("10:30"));
}

public sealed class PgValueParserInstantTests
{
    [Fact] public void ParseInstant_UtcOffsetZero_Parses() => Assert.Equal(new DateTimeOffset(2026, 10, 5, 7, 5, 0, TimeSpan.Zero), PgValueParser.ParseInstant("2026-10-05 07:05:00+00"));
    [Fact] public void ParseInstant_PositiveOffset_IsConvertedToUtc() => Assert.Equal(new DateTimeOffset(2026, 10, 5, 7, 5, 0, TimeSpan.Zero), PgValueParser.ParseInstant("2026-10-05 10:05:00+03"));
    [Fact] public void ParseInstant_NegativeOffset_IsConvertedToUtc() => Assert.Equal(new DateTimeOffset(2026, 10, 5, 15, 5, 0, TimeSpan.Zero), PgValueParser.ParseInstant("2026-10-05 10:05:00-05"));
    [Fact] public void ParseInstant_HalfHourOffset_IsConvertedToUtc() => Assert.Equal(new DateTimeOffset(2026, 10, 5, 4, 35, 0, TimeSpan.Zero), PgValueParser.ParseInstant("2026-10-05 10:05:00+05:30"));
    [Fact] public void ParseInstant_Microseconds_ArePreservedExactly() => Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(1_234_560), PgValueParser.ParseInstant("2026-01-01 00:00:00.123456+00"));
    [Fact] public void ParseInstant_ShortFraction_IsPaddedNotShifted() => Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(1_000_000), PgValueParser.ParseInstant("2026-01-01 00:00:00.1+00"));
    [Fact] public void ParseInstant_RoundTripsWhatTheEncoderWrites() { DateTimeOffset original = new DateTimeOffset(2026, 3, 29, 1, 30, 15, TimeSpan.FromHours(2)).AddTicks(1234560); Assert.Equal(original.ToUniversalTime(), PgValueParser.ParseInstant(PgParameterEncoder.Encode(original)!)); }
    [Fact] public void ParseInstant_Infinity_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseInstant("infinity"));
    [Fact] public void ParseInstant_FiveDigitYear_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseInstant("10000-01-01 00:00:00+00"));
    [Fact] public void ParseInstant_ImpossibleDate_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseInstant("2026-13-45 00:00:00+00"));
}

public sealed class PgValueParserByteaTests
{
    [Fact] public void ParseBytea_HexForm_Parses() => Assert.Equal(new byte[] { 0, 255, 16 }, PgValueParser.ParseBytea("\\x00ff10"));
    [Fact] public void ParseBytea_Empty_IsEmptyArray() => Assert.Empty(PgValueParser.ParseBytea("\\x"));
    [Fact] public void ParseBytea_UpperCaseHex_Parses() => Assert.Equal(new byte[] { 0xAB }, PgValueParser.ParseBytea("\\xAB"));
    [Fact] public void ParseBytea_EscapeFormat_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseBytea("abc\\000"));
    [Fact] public void ParseBytea_OddNumberOfDigits_IsRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseBytea("\\xabc"));
    [Fact] public void ParseBytea_NonHexDigits_AreRejected() => Assert.Throws<PgProtocolException>(() => PgValueParser.ParseBytea("\\xzz"));
    [Fact] public void ParseBytea_RoundTripsWhatTheEncoderWrites() { byte[] original = Enumerable.Range(0, 256).Select(value => (byte)value).ToArray(); Assert.Equal(original, PgValueParser.ParseBytea(PgParameterEncoder.Encode(original)!)); }
}

public sealed class PgExceptionFromFieldsTests
{
    private static Dictionary<char, string> Fields(params (char Code, string Text)[] entries) => entries.ToDictionary(entry => entry.Code, entry => entry.Text);

    [Fact]
    public void FromFields_AllFields_AreCopied()
    {
        PgException error = PgException.FromFields(Fields(('S', "ERROR"), ('C', "23505"), ('M', "duplicate key"), ('D', "Key exists."), ('n', "ux_users"), ('t', "users")));
        Assert.Equal("ERROR", error.Severity);
        Assert.Equal("23505", error.SqlState);
        Assert.Equal("duplicate key", error.Message);
        Assert.Equal("Key exists.", error.Detail);
        Assert.Equal("ux_users", error.ConstraintName);
        Assert.Equal("users", error.TableName);
    }

    [Fact] public void FromFields_MissingSqlState_DefaultsToInternalError() => Assert.Equal("XX000", PgException.FromFields(Fields(('M', "x"))).SqlState);
    [Fact] public void FromFields_MissingMessage_GetsAGenericText() => Assert.Equal("Unknown database error.", PgException.FromFields(Fields(('C', "42P01"))).Message);
    [Fact] public void FromFields_NoFieldsAtAll_StillProducesAnException() => Assert.Equal("XX000", PgException.FromFields(Fields()).SqlState);
    [Fact] public void FromFields_OptionalFieldsAbsent_AreNull() { PgException error = PgException.FromFields(Fields(('C', "23503"))); Assert.Null(error.Detail); Assert.Null(error.ConstraintName); Assert.Null(error.TableName); }
    [Fact] public void FromFields_UniqueViolationCode_SetsTheFlag() { PgException error = PgException.FromFields(Fields(('C', "23505"))); Assert.True(error.IsUniqueViolation); Assert.False(error.IsForeignKeyViolation); }
    [Fact] public void FromFields_ForeignKeyViolationCode_SetsTheFlag() { PgException error = PgException.FromFields(Fields(('C', "23503"))); Assert.True(error.IsForeignKeyViolation); Assert.False(error.IsUniqueViolation); }
    [Fact] public void FromFields_OtherCode_SetsNoFlag() { PgException error = PgException.FromFields(Fields(('C', "23514"))); Assert.False(error.IsUniqueViolation); Assert.False(error.IsForeignKeyViolation); }

    [Fact] public void FromFields_RestrictViolationCode_IsReferentialButNotAForeignKeyViolation() { PgException error = PgException.FromFields(Fields(('C', "23001"))); Assert.True(error.IsRestrictViolation); Assert.False(error.IsForeignKeyViolation); Assert.True(error.IsReferentialIntegrityViolation); }
    [Fact] public void FromFields_ForeignKeyCode_IsAlsoReferentialIntegrity() => Assert.True(PgException.FromFields(Fields(('C', "23503"))).IsReferentialIntegrityViolation);
}
