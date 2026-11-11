using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Postgres;

public sealed class PgRowNullAndOrdinalTests
{
    private static PgResultSet Build(IReadOnlyList<PgColumn> columns, params string?[][] rows) => new(columns, rows.ToList(), rows.Length);

    private static readonly PgColumn[] Columns = [new("id", PgOid.Uuid), new("label", PgOid.Text), new("count", PgOid.Int4)];

    [Fact] public void IsNull_NullValue_IsTrue() => Assert.True(Build(Columns, [null, "x", "1"]).Rows[0].IsNull(0));
    [Fact] public void IsNull_PresentValue_IsFalse() => Assert.False(Build(Columns, [null, "x", "1"]).Rows[0].IsNull(1));
    [Fact] public void IsNull_ByName_MatchesByOrdinal() => Assert.True(Build(Columns, [null, "x", "1"]).Rows[0].IsNull("id"));
    [Fact] public void IsNull_EmptyStringIsNotNull() => Assert.False(Build(Columns, [null, string.Empty, "1"]).Rows[0].IsNull("label"));
    [Fact] public void IsNull_OrdinalPastTheEnd_Throws() => Assert.Throws<IndexOutOfRangeException>(() => Build(Columns, [null, "x", "1"]).Rows[0].IsNull(3));
    [Fact] public void IsNull_NegativeOrdinal_Throws() => Assert.Throws<IndexOutOfRangeException>(() => Build(Columns, [null, "x", "1"]).Rows[0].IsNull(-1));
    [Fact] public void IsNull_UnknownName_Throws() => Assert.Throws<KeyNotFoundException>(() => Build(Columns, [null, "x", "1"]).Rows[0].IsNull("nope"));

    [Fact] public void Shape_FieldCountEqualsTheNumberOfValues() => Assert.Equal(3, Build(Columns, [null, "x", "1"]).Rows[0].FieldCount);
    [Fact] public void Shape_RowsAffectedIsKeptAsGiven() => Assert.Equal(1, Build(Columns, [null, "x", "1"]).RowsAffected);
    [Fact] public void Shape_RowsPreserveTheirOrder() => Assert.Equal(new[] { "a", "b", "c" }, Build(Columns, [null, "a", "1"], [null, "b", "2"], [null, "c", "3"]).Rows.Select(row => row.GetString("label")).ToArray());

    [Fact] public void Shape_ColumnsAreExposedInOrder() => Assert.Equal(new[] { "id", "label", "count" }, Build(Columns).Columns.Select(column => column.Name).ToArray());
    [Fact] public void Shape_NoRows_YieldsAnEmptyList() => Assert.Empty(Build(Columns).Rows);
}
