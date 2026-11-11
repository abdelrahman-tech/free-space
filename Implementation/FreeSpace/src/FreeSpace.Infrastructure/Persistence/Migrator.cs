using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FreeSpace.Infrastructure.Postgres;

namespace FreeSpace.Infrastructure.Persistence;

/// <summary>A migration failed, was tampered with, or the set of scripts is inconsistent with the database.</summary>
public sealed class MigrationException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>One versioned SQL file. File names look like <c>0003_add_room_notes.sql</c>; the checksum ignores line-ending style.</summary>
public sealed partial record MigrationScript
{
    private MigrationScript(int version, string name, string sql, string checksum)
    {
        Version = version;
        Name = name;
        Sql = sql;
        Checksum = checksum;
    }

    public int Version { get; }

    public string Name { get; }

    public string Sql { get; }

    /// <summary>Lower-case hex SHA-256 of the script text with LF line endings.</summary>
    public string Checksum { get; }

    public static MigrationScript Create(string fileName, string sql)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(sql);
        Match match = FileNamePattern().Match(fileName);
        if (!match.Success)
            throw new MigrationException($"'{fileName}' is not a valid migration file name (expected NNNN_snake_case_name.sql).");
        if (string.IsNullOrWhiteSpace(sql))
            throw new MigrationException($"Migration '{fileName}' is empty.");
        int version = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        if (version == 0)
            throw new MigrationException($"Migration '{fileName}' uses version 0; versions start at 1.");
        string normalised = sql.Replace("\r\n", "\n", StringComparison.Ordinal);
        string checksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalised)));
        return new MigrationScript(version, match.Groups[2].Value, normalised, checksum);
    }

    /// <summary>Reads every <c>Migrations\*.sql</c> embedded in the assembly, ordered by version.</summary>
    public static IReadOnlyList<MigrationScript> LoadEmbedded(Assembly? assembly = null)
    {
        Assembly source = assembly ?? typeof(MigrationScript).Assembly;
        List<MigrationScript> scripts = [];
        foreach (string resourceName in source.GetManifestResourceNames())
        {
            int marker = resourceName.IndexOf(".Migrations.", StringComparison.Ordinal);
            if (marker < 0 || !resourceName.EndsWith(".sql", StringComparison.Ordinal)) continue;
            using Stream stream = source.GetManifestResourceStream(resourceName)!;
            using StreamReader reader = new(stream, Encoding.UTF8);
            scripts.Add(Create(resourceName[(marker + ".Migrations.".Length)..], reader.ReadToEnd()));
        }
        return scripts.OrderBy(script => script.Version).ToList();
    }

    [GeneratedRegex(@"^(\d{4})_([a-z0-9]+(?:_[a-z0-9]+)*)\.sql$", RegexOptions.CultureInvariant)]
    private static partial Regex FileNamePattern();
}

public sealed record MigrationReport(IReadOnlyList<int> AppliedNow, int AlreadyApplied);

/// <summary>
/// Applies versioned scripts exactly once, each in its own transaction together with its bookkeeping row.
/// A session-level advisory lock serialises several application instances starting at the same time.
/// </summary>
public sealed class Migrator(PgDataSource dataSource)
{
    /// <summary>Arbitrary but fixed 64-bit key ("FreeSpac" in ASCII) identifying this application's migration lock.</summary>
    private const long AdvisoryLockKey = 0x4672656553706163;

    public Task<MigrationReport> MigrateAsync(CancellationToken cancellationToken = default)
        => MigrateAsync(MigrationScript.LoadEmbedded(), cancellationToken);

    public async Task<MigrationReport> MigrateAsync(IReadOnlyList<MigrationScript> scripts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        ValidateSequence(scripts);

        await using PgSession session = await dataSource.OpenSessionAsync(cancellationToken).ConfigureAwait(false);
        await session.ExecuteAsync("SELECT pg_advisory_lock($1)", [AdvisoryLockKey], cancellationToken).ConfigureAwait(false);
        try
        {
            await session.ExecuteAsync(
                """
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    version    integer     PRIMARY KEY CHECK (version > 0),
                    name       text        NOT NULL,
                    checksum   char(64)    NOT NULL,
                    applied_at timestamptz NOT NULL DEFAULT now()
                )
                """, null, cancellationToken).ConfigureAwait(false);

            Dictionary<int, (string Name, string Checksum)> applied = await ReadAppliedAsync(session, cancellationToken).ConfigureAwait(false);
            VerifyApplied(scripts, applied);

            List<int> appliedNow = [];
            foreach (MigrationScript script in scripts.Where(script => !applied.ContainsKey(script.Version)))
            {
                await ApplyAsync(session, script, cancellationToken).ConfigureAwait(false);
                appliedNow.Add(script.Version);
            }
            return new MigrationReport(appliedNow, applied.Count);
        }
        finally
        {
            await TryUnlockAsync(session).ConfigureAwait(false);
        }
    }

    private static void ValidateSequence(IReadOnlyList<MigrationScript> scripts)
    {
        for (int index = 0; index < scripts.Count; index++)
        {
            if (scripts[index].Version != index + 1)
                throw new MigrationException($"Migration versions must be 1, 2, 3, … without gaps or duplicates; found version {scripts[index].Version} at position {index + 1}.");
        }
    }

    private static async Task<Dictionary<int, (string Name, string Checksum)>> ReadAppliedAsync(PgSession session, CancellationToken cancellationToken)
    {
        PgResultSet rows = await session.QueryAsync("SELECT version, name, checksum FROM schema_migrations ORDER BY version", null, cancellationToken).ConfigureAwait(false);
        return rows.Rows.ToDictionary(row => row.GetInt32("version"), row => (row.GetString("name"), row.GetString("checksum")));
    }

    private static void VerifyApplied(IReadOnlyList<MigrationScript> scripts, Dictionary<int, (string Name, string Checksum)> applied)
    {
        foreach ((int version, (string name, string checksum)) in applied.OrderBy(pair => pair.Key))
        {
            MigrationScript? script = scripts.FirstOrDefault(candidate => candidate.Version == version);
            if (script is null)
                throw new MigrationException($"The database has migration {version} ('{name}') applied, but this application does not know it. Refusing to run against a newer schema.");
            if (!string.Equals(script.Checksum, checksum, StringComparison.Ordinal))
                throw new MigrationException($"Migration {version} ('{script.Name}') was modified after it was applied. Add a new migration instead of editing an old one.");
        }
    }

    private static async Task ApplyAsync(PgSession session, MigrationScript script, CancellationToken cancellationToken)
    {
        try
        {
            await session.InTransactionAsync(async () =>
            {
                await session.RunScriptAsync(script.Sql, cancellationToken).ConfigureAwait(false);
                await session.ExecuteAsync("INSERT INTO schema_migrations (version, name, checksum) VALUES ($1, $2, $3)",
                    [script.Version, script.Name, script.Checksum], cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (PgException error)
        {
            throw new MigrationException($"Migration {script.Version} ('{script.Name}') failed: {error.Message} (SQLSTATE {error.SqlState}). It was rolled back.", error);
        }
    }

    private static async Task TryUnlockAsync(PgSession session)
    {
        try { await session.ExecuteAsync("SELECT pg_advisory_unlock($1)", [AdvisoryLockKey]).ConfigureAwait(false); }
        catch (Exception error) when (error is PgException or PgProtocolException or IOException or TimeoutException or InvalidOperationException) { }
    }
}
