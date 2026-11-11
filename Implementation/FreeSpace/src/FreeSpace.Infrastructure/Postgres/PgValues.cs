using System.Globalization;
using System.Text.RegularExpressions;

namespace FreeSpace.Infrastructure.Postgres;

/// <summary>Type OIDs from <c>pg_type</c> that the client understands. Enum and domain types have OIDs above <see cref="FirstUserDefined"/>.</summary>
internal static class PgOid
{
    public const uint Bool = 16;
    public const uint Bytea = 17;
    public const uint Name = 19;
    public const uint Int8 = 20;
    public const uint Int2 = 21;
    public const uint Int4 = 23;
    public const uint Text = 25;
    public const uint Bpchar = 1042;
    public const uint Varchar = 1043;
    public const uint Date = 1082;
    public const uint Time = 1083;
    public const uint TimestampTz = 1184;
    public const uint Uuid = 2950;
    public const uint FirstUserDefined = 16_384;
}

/// <summary>Converts .NET values to the PostgreSQL text format used for every bind parameter.</summary>
internal static class PgParameterEncoder
{
    private const long TicksPerMicrosecond = 10;

    /// <summary>Returns the text form, or null for SQL NULL. Unsupported types throw instead of guessing a format.</summary>
    public static string? Encode(object? value) => value switch
    {
        null or DBNull => null,
        string text => text.Contains('\0') ? throw new ArgumentException("A string parameter cannot contain NUL characters.") : text,
        Guid guid => guid.ToString("D"),
        bool flag => flag ? "t" : "f",
        int number => number.ToString(CultureInfo.InvariantCulture),
        long number => number.ToString(CultureInfo.InvariantCulture),
        short number => number.ToString(CultureInfo.InvariantCulture),
        byte number => number.ToString(CultureInfo.InvariantCulture),
        DateTimeOffset instant => FormatInstant(instant),
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly time => TruncateToMicroseconds(time).ToString("HH:mm:ss.ffffff", CultureInfo.InvariantCulture),
        byte[] bytes => "\\x" + Convert.ToHexStringLower(bytes),
        DateTime => throw new ArgumentException("Use DateTimeOffset: a DateTime has no unambiguous instant."),
        _ => throw new ArgumentException($"Parameters of type {value.GetType().Name} are not supported."),
    };

    /// <summary>PostgreSQL keeps microseconds; the extra tick digit is dropped here so what is stored equals what was sent.</summary>
    public static DateTimeOffset TruncateToMicroseconds(DateTimeOffset instant)
        => new(instant.UtcTicks - instant.UtcTicks % TicksPerMicrosecond, TimeSpan.Zero);

    private static TimeOnly TruncateToMicroseconds(TimeOnly time) => new(time.Ticks - time.Ticks % TicksPerMicrosecond);

    private static string FormatInstant(DateTimeOffset instant)
        => TruncateToMicroseconds(instant).ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture) + "+00";
}

/// <summary>Parses PostgreSQL text-format values (the session runs with <c>TimeZone=UTC</c> and <c>DateStyle=ISO</c>).</summary>
internal static partial class PgValueParser
{
    public static Guid ParseUuid(string text) => Guid.TryParseExact(text, "D", out Guid guid) ? guid : throw Malformed("uuid", text);

    public static bool ParseBool(string text) => text switch { "t" => true, "f" => false, _ => throw Malformed("boolean", text) };

    public static long ParseInteger(string text)
        => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number) ? number : throw Malformed("integer", text);

    public static DateOnly ParseDate(string text)
        => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date) ? date : throw Malformed("date", text);

    public static TimeOnly ParseTime(string text)
        => TimeOnly.TryParseExact(text, ["HH:mm:ss", "HH:mm:ss.FFFFFF"], CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly time) ? time : throw Malformed("time", text);

    public static DateTimeOffset ParseInstant(string text)
    {
        Match match = InstantPattern().Match(text);
        if (!match.Success) throw Malformed("timestamptz", text);
        int Group(int index) => int.Parse(match.Groups[index].Value, CultureInfo.InvariantCulture);

        string fraction = match.Groups[7].Success ? match.Groups[7].Value.PadRight(7, '0') : "0000000";
        long fractionTicks = long.Parse(fraction, CultureInfo.InvariantCulture);
        int offsetHours = int.Parse(match.Groups[8].Value, CultureInfo.InvariantCulture);
        int offsetMinutes = match.Groups[9].Success ? Group(9) : 0;
        int offsetSeconds = match.Groups[10].Success ? Group(10) : 0;
        TimeSpan offset = new(Math.Abs(offsetHours), offsetMinutes, offsetSeconds);
        if (match.Groups[8].Value[0] == '-') offset = offset.Negate();

        try
        {
            DateTime local = new(Group(1), Group(2), Group(3), Group(4), Group(5), Group(6), DateTimeKind.Unspecified);
            return new DateTimeOffset(local.AddTicks(fractionTicks), offset).ToUniversalTime();
        }
        catch (ArgumentOutOfRangeException error) { throw new PgProtocolException($"The timestamp '{text}' is outside the supported range.", error); }
    }

    public static byte[] ParseBytea(string text)
    {
        if (!text.StartsWith("\\x", StringComparison.Ordinal)) throw Malformed("bytea (hex format expected)", text);
        try { return Convert.FromHexString(text.AsSpan(2)); }
        catch (FormatException error) { throw new PgProtocolException("The server sent a malformed bytea value.", error); }
    }

    private static PgProtocolException Malformed(string type, string text) => new($"The server sent a malformed {type} value: '{(text.Length > 40 ? text[..40] + "…" : text)}'.");

    [GeneratedRegex(@"^(\d{4})-(\d{2})-(\d{2}) (\d{2}):(\d{2}):(\d{2})(?:\.(\d{1,6}))?([+-]\d{2})(?::(\d{2}))?(?::(\d{2}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex InstantPattern();
}

public readonly record struct PgColumn(string Name, uint TypeOid);

/// <summary>One buffered row. Getters check the column's type OID, so a wrong accessor fails loudly instead of misparsing.</summary>
public sealed class PgRow
{
    private readonly PgResultSet _owner;
    private readonly string?[] _values;

    internal PgRow(PgResultSet owner, string?[] values)
    {
        _owner = owner;
        _values = values;
    }

    public int FieldCount => _values.Length;

    public bool IsNull(int ordinal) => Raw(ordinal) is null;

    public bool IsNull(string name) => IsNull(_owner.Ordinal(name));

    public Guid GetGuid(string name) => GetGuid(_owner.Ordinal(name));
    public string GetString(string name) => GetString(_owner.Ordinal(name));
    public string? GetStringOrNull(string name) => IsNull(name) ? null : GetString(name);
    public int GetInt32(string name) => GetInt32(_owner.Ordinal(name));
    public long GetInt64(string name) => GetInt64(_owner.Ordinal(name));
    public bool GetBoolean(string name) => GetBoolean(_owner.Ordinal(name));
    public DateTimeOffset GetDateTimeOffset(string name) => GetDateTimeOffset(_owner.Ordinal(name));
    public DateTimeOffset? GetDateTimeOffsetOrNull(string name) => IsNull(name) ? null : GetDateTimeOffset(name);
    public DateOnly GetDateOnly(string name) => GetDateOnly(_owner.Ordinal(name));
    public TimeOnly GetTimeOnly(string name) => GetTimeOnly(_owner.Ordinal(name));
    public byte[] GetBytes(string name) => GetBytes(_owner.Ordinal(name));

    public Guid GetGuid(int ordinal) => PgValueParser.ParseUuid(NonNull(ordinal, PgOid.Uuid));
    public bool GetBoolean(int ordinal) => PgValueParser.ParseBool(NonNull(ordinal, PgOid.Bool));
    public DateTimeOffset GetDateTimeOffset(int ordinal) => PgValueParser.ParseInstant(NonNull(ordinal, PgOid.TimestampTz));
    public DateOnly GetDateOnly(int ordinal) => PgValueParser.ParseDate(NonNull(ordinal, PgOid.Date));
    public TimeOnly GetTimeOnly(int ordinal) => PgValueParser.ParseTime(NonNull(ordinal, PgOid.Time));
    public byte[] GetBytes(int ordinal) => PgValueParser.ParseBytea(NonNull(ordinal, PgOid.Bytea));

    public int GetInt32(int ordinal)
    {
        long number = PgValueParser.ParseInteger(NonNull(ordinal, PgOid.Int2, PgOid.Int4));
        return checked((int)number);
    }

    public long GetInt64(int ordinal) => PgValueParser.ParseInteger(NonNull(ordinal, PgOid.Int2, PgOid.Int4, PgOid.Int8));

    /// <summary>Text, varchar, char(n), name, and user-defined types such as enums (returned as their label).</summary>
    public string GetString(int ordinal)
    {
        uint oid = _owner.Columns[ordinal].TypeOid;
        bool isTextual = oid is PgOid.Text or PgOid.Varchar or PgOid.Bpchar or PgOid.Name || oid >= PgOid.FirstUserDefined;
        if (!isTextual) throw TypeMismatch(ordinal, "text");
        return Raw(ordinal) ?? throw NullValue(ordinal);
    }

    private string NonNull(int ordinal, params uint[] acceptedOids)
    {
        if (!acceptedOids.Contains(_owner.Columns[ordinal].TypeOid)) throw TypeMismatch(ordinal, string.Join("/", acceptedOids));
        return Raw(ordinal) ?? throw NullValue(ordinal);
    }

    private string? Raw(int ordinal)
    {
        if ((uint)ordinal >= (uint)_values.Length) throw new IndexOutOfRangeException($"Column {ordinal} does not exist (the row has {_values.Length}).");
        return _values[ordinal];
    }

    private InvalidCastException TypeMismatch(int ordinal, string expected)
        => new($"Column '{_owner.Columns[ordinal].Name}' has type OID {_owner.Columns[ordinal].TypeOid}, which cannot be read as {expected}.");

    private InvalidOperationException NullValue(int ordinal) => new($"Column '{_owner.Columns[ordinal].Name}' is NULL; check IsNull first.");
}

/// <summary>The fully buffered outcome of one statement.</summary>
public sealed class PgResultSet
{
    private readonly Dictionary<string, int> _ordinals;

    internal PgResultSet(IReadOnlyList<PgColumn> columns, List<string?[]> rows, int rowsAffected)
    {
        Columns = columns;
        RowsAffected = rowsAffected;
        _ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 0; index < columns.Count; index++) _ordinals.TryAdd(columns[index].Name, index);
        Rows = rows.Select(values => new PgRow(this, values)).ToList();
    }

    public IReadOnlyList<PgColumn> Columns { get; }

    public IReadOnlyList<PgRow> Rows { get; }

    /// <summary>Row count reported by the command tag (INSERT/UPDATE/DELETE/SELECT); 0 when the tag has none.</summary>
    public int RowsAffected { get; }

    internal int Ordinal(string name)
        => _ordinals.TryGetValue(name, out int ordinal) ? ordinal : throw new KeyNotFoundException($"The result has no column named '{name}'.");
}
