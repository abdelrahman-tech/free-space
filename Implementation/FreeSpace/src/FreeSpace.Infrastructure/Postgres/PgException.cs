namespace FreeSpace.Infrastructure.Postgres;

/// <summary>SQLSTATE codes (PostgreSQL appendix A) that the repositories translate into application exceptions.</summary>
public static class PgSqlStates
{
    public const string NotNullViolation = "23502";
    public const string ForeignKeyViolation = "23503";

    /// <summary>PostgreSQL 18 reports a violated <c>ON DELETE RESTRICT</c> with this code (older releases used 23503).</summary>
    public const string RestrictViolation = "23001";
    public const string UniqueViolation = "23505";
    public const string CheckViolation = "23514";
    public const string SerializationFailure = "40001";
    public const string DeadlockDetected = "40P01";
    public const string QueryCanceled = "57014";
}

/// <summary>The server answered a statement with an ErrorResponse. The connection itself stays usable.</summary>
public sealed class PgException : Exception
{
    public PgException(string severity, string sqlState, string message, string? detail, string? constraintName, string? tableName)
        : base(message)
    {
        Severity = severity;
        SqlState = sqlState;
        Detail = detail;
        ConstraintName = constraintName;
        TableName = tableName;
    }

    public string Severity { get; }

    /// <summary>Five-character SQLSTATE, for example <c>23505</c> for a unique violation.</summary>
    public string SqlState { get; }

    public string? Detail { get; }

    /// <summary>The violated constraint or index (field <c>n</c> of the ErrorResponse), when the server reports one.</summary>
    public string? ConstraintName { get; }

    public string? TableName { get; }

    public bool IsUniqueViolation => SqlState == PgSqlStates.UniqueViolation;

    public bool IsForeignKeyViolation => SqlState == PgSqlStates.ForeignKeyViolation;

    public bool IsRestrictViolation => SqlState == PgSqlStates.RestrictViolation;

    /// <summary>True for any "this row is still referenced / references nothing" error: 23503, or 23001 from RESTRICT.</summary>
    public bool IsReferentialIntegrityViolation => IsForeignKeyViolation || IsRestrictViolation;

    /// <summary>Builds the exception from the <c>code → text</c> fields of an ErrorResponse payload.</summary>
    internal static PgException FromFields(IReadOnlyDictionary<char, string> fields)
    {
        string Field(char code) => fields.TryGetValue(code, out string? value) ? value : string.Empty;
        string? Optional(char code) => fields.TryGetValue(code, out string? value) ? value : null;
        string sqlState = Field('C');
        return new PgException(Field('S'), sqlState.Length == 0 ? "XX000" : sqlState, Field('M').Length == 0 ? "Unknown database error." : Field('M'),
            Optional('D'), Optional('n'), Optional('t'));
    }
}

/// <summary>The peer violated the wire protocol (or the stream died mid-message). The connection is unusable afterwards.</summary>
public sealed class PgProtocolException(string message, Exception? innerException = null) : Exception(message, innerException);
