using System.Text;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.Infrastructure.Tests.Support;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Postgres;

public sealed class PgConnectionQueryTypeTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private Task<PgConnection> OpenAsync() => PgConnection.OpenAsync(database.Settings);

    [Fact]
    public async Task Query_SelectLiteral_ReturnsOneRowWithNamedColumn()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT 42 AS answer");
        Assert.Equal("answer", Assert.Single(result.Columns).Name);
        Assert.Equal(42, Assert.Single(result.Rows).GetInt32("answer"));
    }

    [Fact]
    public async Task Query_UuidParameter_RoundTrips()
    {
        await using PgConnection connection = await OpenAsync();
        Guid id = Guid.CreateVersion7();
        PgResultSet result = await connection.QueryAsync("SELECT $1::uuid AS value", [id]);
        Assert.Equal(id, result.Rows[0].GetGuid("value"));
    }

    [Fact]
    public async Task Query_TimestampParameter_RoundTripsWithMicrosecondsAndOffsetNormalisation()
    {
        await using PgConnection connection = await OpenAsync();
        DateTimeOffset sent = new DateTimeOffset(2026, 3, 29, 1, 30, 15, TimeSpan.FromHours(2)).AddTicks(1_234_560);
        PgResultSet result = await connection.QueryAsync("SELECT $1::timestamptz AS value", [sent]);
        Assert.Equal(sent.ToUniversalTime(), result.Rows[0].GetDateTimeOffset("value"));
    }

    [Fact]
    public async Task Query_NullParameter_ComesBackAsNull()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT $1::text AS value, $2::uuid AS other", [null, DBNull.Value]);
        Assert.True(result.Rows[0].IsNull("value"));
        Assert.True(result.Rows[0].IsNull("other"));
    }

    [Fact]
    public async Task Query_UnicodeText_RoundTripsIncludingSurrogatePairs()
    {
        await using PgConnection connection = await OpenAsync();
        const string text = "Dr. Müller — 医生 — 😀 — ‏العربية";
        PgResultSet result = await connection.QueryAsync("SELECT $1::text AS value", [text]);
        Assert.Equal(text, result.Rows[0].GetString("value"));
    }

    [Fact]
    public async Task Query_ByteaParameter_RoundTripsEveryByteValue()
    {
        await using PgConnection connection = await OpenAsync();
        byte[] all = Enumerable.Range(0, 256).Select(value => (byte)value).ToArray();
        PgResultSet result = await connection.QueryAsync("SELECT $1::bytea AS value", [all]);
        Assert.Equal(all, result.Rows[0].GetBytes("value"));
    }

    [Fact]
    public async Task Query_BooleanAndIntegerParameters_RoundTrip()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT $1::boolean AS flag, $2::integer AS small, $3::bigint AS big", [true, int.MinValue, long.MaxValue]);
        Assert.True(result.Rows[0].GetBoolean("flag"));
        Assert.Equal(int.MinValue, result.Rows[0].GetInt32("small"));
        Assert.Equal(long.MaxValue, result.Rows[0].GetInt64("big"));
    }

    [Fact]
    public async Task Query_DateAndTimeParameters_RoundTrip()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT $1::date AS day, $2::time AS clock", [new DateOnly(2028, 2, 29), new TimeOnly(23, 59, 59, 999)]);
        Assert.Equal(new DateOnly(2028, 2, 29), result.Rows[0].GetDateOnly("day"));
        Assert.Equal(new TimeOnly(23, 59, 59, 999), result.Rows[0].GetTimeOnly("clock"));
    }

    [Fact]
    public async Task Query_OneMegabyteString_RoundTrips()
    {
        await using PgConnection connection = await OpenAsync();
        string big = new('x', 1024 * 1024);
        PgResultSet result = await connection.QueryAsync("SELECT $1::text AS value", [big]);
        Assert.Equal(big.Length, result.Rows[0].GetString("value").Length);
    }

    [Fact]
    public async Task Query_StringThatLooksLikeSql_IsTreatedAsDataNotCode()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("CREATE TABLE injection_probe (note text)");
        const string hostile = "'); DROP TABLE injection_probe; --";
        await connection.ExecuteAsync("INSERT INTO injection_probe VALUES ($1)", [hostile]);
        PgResultSet result = await connection.QueryAsync("SELECT note FROM injection_probe");
        Assert.Equal(hostile, Assert.Single(result.Rows).GetString("note"));
    }
}

public sealed class PgConnectionQueryBehaviourTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private Task<PgConnection> OpenAsync(Func<PgConnectionSettings, PgConnectionSettings>? customise = null)
        => PgConnection.OpenAsync(customise?.Invoke(database.Settings) ?? database.Settings);

    [Fact]
    public async Task Query_NoRows_StillDescribesTheColumns()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT 1 AS a, 'x'::text AS b WHERE false");
        Assert.Empty(result.Rows);
        Assert.Equal(new[] { "a", "b" }, result.Columns.Select(column => column.Name).ToArray());
    }

    [Fact]
    public async Task Query_FiveThousandRows_ArriveCompleteAndInOrder()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT n FROM generate_series(1, 5000) AS n");
        Assert.Equal(5000, result.Rows.Count);
        Assert.Equal(Enumerable.Range(1, 5000), result.Rows.Select(row => row.GetInt32("n")));
    }

    [Fact]
    public async Task Query_DuplicateColumnNames_ResolveToTheFirstColumn()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT 1 AS a, 2 AS a");
        Assert.Equal(1, result.Rows[0].GetInt32("a"));
        Assert.Equal(2, result.Rows[0].GetInt32(1));
    }

    [Fact]
    public async Task Query_UnknownColumnName_ThrowsKeyNotFound()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT 1 AS a");
        Assert.Throws<KeyNotFoundException>(() => result.Rows[0].GetInt32("missing"));
    }

    [Fact]
    public async Task Query_ParameterCountMismatch_FailsAndTheConnectionStaysUsable()
    {
        await using PgConnection connection = await OpenAsync();
        PgException error = await Assert.ThrowsAsync<PgException>(() => connection.QueryAsync("SELECT $1::int, $2::int", [1]));
        Assert.Equal("08P01", error.SqlState);
        Assert.False(connection.IsBroken);
        Assert.Equal(1, (await connection.QueryAsync("SELECT 1 AS one")).Rows[0].GetInt32("one"));
    }

    [Fact]
    public async Task Query_SyntaxError_CarriesTheSqlStateAndLeavesTheConnectionHealthy()
    {
        await using PgConnection connection = await OpenAsync();
        PgException error = await Assert.ThrowsAsync<PgException>(() => connection.QueryAsync("SELEC 1"));
        Assert.Equal("42601", error.SqlState);
        Assert.False(connection.IsBroken);
        Assert.Equal(PgTransactionStatus.Idle, connection.TransactionStatus);
    }

    [Fact]
    public async Task Query_ErrorInsideATransaction_MarksItFailedUntilRollback()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("BEGIN");
        await Assert.ThrowsAsync<PgException>(() => connection.QueryAsync("SELECT 1/0"));
        Assert.Equal(PgTransactionStatus.Failed, connection.TransactionStatus);
        PgException second = await Assert.ThrowsAsync<PgException>(() => connection.QueryAsync("SELECT 1"));
        Assert.Equal("25P02", second.SqlState);
        await connection.ExecuteAsync("ROLLBACK");
        Assert.Equal(PgTransactionStatus.Idle, connection.TransactionStatus);
    }

    [Fact]
    public async Task Query_EmptyStatement_ReturnsAnEmptyResult()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync(string.Empty);
        Assert.Empty(result.Rows);
        Assert.Equal(0, result.RowsAffected);
    }

    [Fact]
    public async Task Query_TwoStatementsThroughTheExtendedProtocol_AreRejectedByTheServer()
    {
        await using PgConnection connection = await OpenAsync();
        PgException error = await Assert.ThrowsAsync<PgException>(() => connection.QueryAsync("SELECT 1; SELECT 2"));
        Assert.Equal("42601", error.SqlState);
    }
}

public sealed class PgConnectionQueryRowTypeTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private Task<PgConnection> OpenAsync() => PgConnection.OpenAsync(database.Settings);

    [Fact]
    public async Task Query_EnumColumn_IsReadAsItsLabel()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("CREATE TYPE mood AS ENUM ('CALM', 'TENSE')");
        PgResultSet result = await connection.QueryAsync("SELECT 'TENSE'::mood AS value");
        Assert.Equal("TENSE", result.Rows[0].GetString("value"));
    }

    [Fact]
    public async Task Query_EnumParameter_IsAcceptedAsText()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("CREATE TYPE tone AS ENUM ('SOFT', 'LOUD')");
        PgResultSet result = await connection.QueryAsync("SELECT $1::tone AS value", ["LOUD"]);
        Assert.Equal("LOUD", result.Rows[0].GetString("value"));
    }

    [Fact]
    public async Task Query_InvalidEnumLabel_FailsWithInvalidTextRepresentation()
    {
        await using PgConnection connection = await OpenAsync();
        await connection.ExecuteAsync("CREATE TYPE shade AS ENUM ('DARK', 'LIGHT')");
        PgException error = await Assert.ThrowsAsync<PgException>(() => connection.QueryAsync("SELECT $1::shade", ["MEDIUM"]));
        Assert.Equal("22P02", error.SqlState);
    }

    [Fact]
    public async Task Query_CharColumn_IsReadAsPaddedText()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT 'ab'::char(4) AS value");
        Assert.Equal("ab  ", result.Rows[0].GetString("value"));
    }

    [Fact]
    public async Task Query_SmallintColumn_IsReadAsInt32()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT (-5)::smallint AS value");
        Assert.Equal(-5, result.Rows[0].GetInt32("value"));
    }

    [Fact]
    public async Task Query_BigintColumn_CannotBeReadAsInt32()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT 3000000000::bigint AS value");
        Assert.Throws<InvalidCastException>(() => result.Rows[0].GetInt32("value"));   // int8 needs GetInt64: no silent narrowing
        Assert.Equal(3_000_000_000L, result.Rows[0].GetInt64("value"));
    }

    [Fact]
    public async Task Query_ReadingATextColumnAsInteger_IsATypeError()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT '5'::text AS value");
        Assert.Throws<InvalidCastException>(() => result.Rows[0].GetInt32("value"));
    }

    [Fact]
    public async Task Query_ReadingAnIntegerColumnAsString_IsATypeError()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT 5 AS value");
        Assert.Throws<InvalidCastException>(() => result.Rows[0].GetString("value"));
    }

    [Fact]
    public async Task Query_ReadingNullWithoutCheckingFirst_Throws()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT NULL::text AS value");
        Assert.Throws<InvalidOperationException>(() => result.Rows[0].GetString("value"));
        Assert.Null(result.Rows[0].GetStringOrNull("value"));
    }

    [Fact]
    public async Task Query_TimestamptzNull_ReadsAsNullViaTheOrNullAccessor()
    {
        await using PgConnection connection = await OpenAsync();
        PgResultSet result = await connection.QueryAsync("SELECT NULL::timestamptz AS value");
        Assert.Null(result.Rows[0].GetDateTimeOffsetOrNull("value"));
    }
}

public sealed class PgConnectionQueryLimitTests(EmptyDatabaseFixture database) : IClassFixture<EmptyDatabaseFixture>
{
    private Task<PgConnection> OpenAsync(int maximumRows) => PgConnection.OpenAsync(database.Settings with { MaximumRows = maximumRows });

    [Fact]
    public async Task Query_MoreRowsThanTheConfiguredMaximum_ThrowsAndBreaksTheConnection()
    {
        await using PgConnection connection = await OpenAsync(10);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => connection.QueryAsync("SELECT n FROM generate_series(1, 11) AS n"));
        Assert.Contains("10", error.Message);
        Assert.True(connection.IsBroken);
    }

    [Fact]
    public async Task Query_ExactlyTheMaximumRows_IsAccepted()
    {
        await using PgConnection connection = await OpenAsync(10);
        Assert.Equal(10, (await connection.QueryAsync("SELECT n FROM generate_series(1, 10) AS n")).Rows.Count);
    }

    [Fact]
    public async Task Query_OneRowOverAMaximumOfOne_Throws()
    {
        await using PgConnection connection = await OpenAsync(1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.QueryAsync("SELECT n FROM generate_series(1, 2) AS n"));
    }

    [Fact]
    public async Task Query_SingleRowWithAMaximumOfOne_IsAccepted()
    {
        await using PgConnection connection = await OpenAsync(1);
        Assert.Equal(1, (await connection.QueryAsync("SELECT 1 AS n")).Rows.Count);
    }

    [Fact]
    public async Task Query_ZeroRowsWithAMaximumOfOne_IsAccepted()
    {
        await using PgConnection connection = await OpenAsync(1);
        Assert.Empty((await connection.QueryAsync("SELECT 1 AS n WHERE false")).Rows);
    }

    [Fact]
    public async Task Query_AfterTheLimitBrokeTheConnection_FurtherCommandsAreRefused()
    {
        await using PgConnection connection = await OpenAsync(2);
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.QueryAsync("SELECT n FROM generate_series(1, 3) AS n"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.QueryAsync("SELECT 1"));
    }
}
