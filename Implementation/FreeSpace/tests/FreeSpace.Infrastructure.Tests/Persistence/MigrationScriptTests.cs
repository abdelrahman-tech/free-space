using FreeSpace.Infrastructure.Persistence;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Persistence;

public sealed class MigrationScriptCreateTests
{
    [Fact]
    public void Create_ValidFileName_ParsesVersionAndName()
    {
        MigrationScript script = MigrationScript.Create("0007_add_room_notes.sql", "ALTER TABLE rooms ADD COLUMN notes text;");
        Assert.Equal(7, script.Version);
        Assert.Equal("add_room_notes", script.Name);
    }

    [Theory]
    [InlineData("1_short.sql")]
    [InlineData("0001_Upper.sql")]
    [InlineData("0001-dash.sql")]
    [InlineData("0001_.sql")]
    [InlineData("0001__double.sql")]
    [InlineData("0001_ok.txt")]
    [InlineData("abcd_ok.sql")]
    public void FileName_InvalidNameIsRejected(string fileName) => Assert.Throws<MigrationException>(() => MigrationScript.Create(fileName, "SELECT 1;"));

    [Fact] public void Create_VersionZero_Throws() => Assert.Throws<MigrationException>(() => MigrationScript.Create("0000_zero.sql", "SELECT 1;"));
    [Fact] public void Create_EmptySql_Throws() => Assert.Throws<MigrationException>(() => MigrationScript.Create("0001_x.sql", string.Empty));
    [Fact] public void Create_WhitespaceOnlySql_Throws() => Assert.Throws<MigrationException>(() => MigrationScript.Create("0001_x.sql", " \n\t "));
    [Fact] public void Create_NullArguments_Throw() { Assert.Throws<ArgumentNullException>(() => MigrationScript.Create(null!, "x")); Assert.Throws<ArgumentNullException>(() => MigrationScript.Create("0001_x.sql", null!)); }
}

public sealed class MigrationScriptChecksumTests
{
    [Fact] public void Checksum_IsSixtyFourLowerCaseHexCharacters() { string checksum = MigrationScript.Create("0001_x.sql", "SELECT 1;").Checksum; Assert.Equal(64, checksum.Length); Assert.True(checksum.All(character => char.IsAsciiHexDigitLower(character))); }
    [Fact] public void Checksum_IgnoresLineEndingStyle() => Assert.Equal(MigrationScript.Create("0001_x.sql", "SELECT 1;\nSELECT 2;").Checksum, MigrationScript.Create("0001_x.sql", "SELECT 1;\r\nSELECT 2;").Checksum);
    [Fact] public void Checksum_ChangesWithAnyCharacter() => Assert.NotEqual(MigrationScript.Create("0001_x.sql", "SELECT 1;").Checksum, MigrationScript.Create("0001_x.sql", "SELECT 2;").Checksum);
    [Fact] public void Checksum_IsStableForTheSameText() => Assert.Equal(MigrationScript.Create("0001_x.sql", "SELECT 1;").Checksum, MigrationScript.Create("0001_x.sql", "SELECT 1;").Checksum);
    [Fact] public void Checksum_TrailingWhitespaceCounts() => Assert.NotEqual(MigrationScript.Create("0001_x.sql", "SELECT 1;").Checksum, MigrationScript.Create("0001_x.sql", "SELECT 1; ").Checksum);
    [Fact] public void Checksum_DoesNotDependOnTheFileName() => Assert.Equal(MigrationScript.Create("0001_a.sql", "SELECT 1;").Checksum, MigrationScript.Create("0002_b.sql", "SELECT 1;").Checksum);
}

public sealed class MigrationScriptEmbeddedTests
{
    [Fact] public void LoadEmbedded_FindsTheInitialSchema() => Assert.Equal("initial_schema", MigrationScript.LoadEmbedded()[0].Name);
    [Fact] public void LoadEmbedded_VersionsStartAtOneWithoutGaps() { IReadOnlyList<MigrationScript> scripts = MigrationScript.LoadEmbedded(); Assert.Equal(Enumerable.Range(1, scripts.Count), scripts.Select(script => script.Version)); }
    [Fact] public void LoadEmbedded_InitialSchemaContainsNoTransactionControl() { string sql = MigrationScript.LoadEmbedded()[0].Sql; Assert.False(sql.Contains("\nBEGIN;", StringComparison.Ordinal)); Assert.False(sql.Contains("\nCOMMIT;", StringComparison.Ordinal)); }
    [Fact] public void LoadEmbedded_InitialSchemaUsesUuidV7Defaults() => Assert.Contains("DEFAULT uuidv7()", MigrationScript.LoadEmbedded()[0].Sql);
    [Fact] public void LoadEmbedded_InitialSchemaSeedsAllSixPermissions() { string sql = MigrationScript.LoadEmbedded()[0].Sql; foreach (string code in new[] { "VIEW_ROOMS", "CHECK_IN", "MANAGE_USERS", "MANAGE_DEVICES", "MANAGE_ROOMS", "VIEW_REPORTS" }) Assert.Contains("'" + code + "'", sql); }
    [Fact] public void LoadEmbedded_ReadsTheSameBytesTwice() => Assert.Equal(MigrationScript.LoadEmbedded()[0].Checksum, MigrationScript.LoadEmbedded()[0].Checksum);
}
