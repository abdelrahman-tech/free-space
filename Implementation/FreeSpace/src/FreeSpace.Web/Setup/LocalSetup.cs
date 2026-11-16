using System.Text.Json;
using FreeSpace.Infrastructure.Postgres;

namespace FreeSpace.Web.Setup;

public sealed class SetupException(string message) : Exception(message);

public sealed record SetupResult(bool CreatedRole, bool CreatedDatabase, string RoleName, string DatabaseName, string AdminUsername, string? AdminPassword, string ConfigPath, bool ExistingAccountsKept);

/// <summary>
/// First-run setup for a local machine: with a PostgreSQL administrator login it creates a least-privilege application role and an
/// empty database owned by it, generates the secrets, and writes them to a local config file the application reads at startup.
/// </summary>
public static class LocalSetup
{
    public static async Task<SetupResult> RunAsync(SetupArguments arguments, CancellationToken cancellationToken)
    {
        // Checked before any database change: a refused overwrite must leave the server untouched.
        if (File.Exists(arguments.OutputPath) && !arguments.Force)
            throw new SetupException($"{arguments.OutputPath} already exists, so setup has already been done. Run again with --force to replace it (this also gives the database role a new password).");

        string rolePassword = SetupSecrets.RandomToken(32);
        string adminPassword = SetupSecrets.AdminPassword();
        bool createdRole, createdDatabase;

        PgConnectionSettings superuser = new() { Host = arguments.Host, Port = arguments.Port, Database = "postgres", Username = arguments.SuperuserName, Password = arguments.SuperuserPassword ?? string.Empty };
        await using (PgConnection connection = await PgConnection.OpenAsync(superuser, cancellationToken))
        {
            // Names are validated to [a-z0-9_] and the password is alphanumeric, so they are safe inside the statements; DDL takes no parameters.
            createdRole = (await connection.QueryAsync("SELECT 1 FROM pg_roles WHERE rolname = $1", [arguments.RoleName], cancellationToken)).Rows.Count == 0;
            await connection.ExecuteAsync(createdRole
                ? $"CREATE ROLE \"{arguments.RoleName}\" LOGIN PASSWORD '{rolePassword}'"
                : $"ALTER ROLE \"{arguments.RoleName}\" LOGIN PASSWORD '{rolePassword}'", null, cancellationToken);

            // A login that may create roles but is not a superuser cannot assign ownership to a role it cannot SET ROLE to (PostgreSQL 16+).
            bool isSuperuser = (await connection.QueryAsync("SELECT rolsuper FROM pg_roles WHERE rolname = current_user", null, cancellationToken)).Rows[0].GetBoolean(0);
            if (!isSuperuser) await connection.ExecuteAsync($"GRANT \"{arguments.RoleName}\" TO CURRENT_USER WITH SET TRUE", null, cancellationToken);

            createdDatabase = (await connection.QueryAsync("SELECT 1 FROM pg_database WHERE datname = $1", [arguments.DatabaseName], cancellationToken)).Rows.Count == 0;
            if (createdDatabase) await connection.ExecuteAsync($"CREATE DATABASE \"{arguments.DatabaseName}\" TEMPLATE template0 OWNER \"{arguments.RoleName}\" ENCODING 'UTF8'", null, cancellationToken);
        }

        // PostgreSQL 15+ no longer lets ordinary users create tables in "public". A database made by hand (owned by the administrator)
        // would reject the migrations, so the role is granted the schema explicitly; it is a no-op for a database the role owns.
        bool existingAccounts;
        await using (PgConnection target = await PgConnection.OpenAsync(superuser with { Database = arguments.DatabaseName }, cancellationToken))
        {
            await target.ExecuteAsync($"GRANT USAGE, CREATE ON SCHEMA public TO \"{arguments.RoleName}\"", null, cancellationToken);
            // The application only creates its first administrator in an empty system. A password generated here would never take effect
            // if accounts already exist, so none is generated and the existing sign-ins are left alone.
            existingAccounts = (await target.QueryAsync("SELECT to_regclass('public.users') IS NOT NULL", null, cancellationToken)).Rows[0].GetBoolean(0)
                && (await target.QueryAsync("SELECT 1 FROM users LIMIT 1", null, cancellationToken)).Rows.Count > 0;
        }

        string connectionString = $"Host={arguments.Host};Port={arguments.Port};Database={arguments.DatabaseName};Username={arguments.RoleName};Password={rolePassword}";
        Dictionary<string, object> section = new()
        {
            ["ConnectionString"] = connectionString,
            ["SessionSigningKey"] = SetupSecrets.SigningKey(),
            ["SecureCookies"] = true,
            ["Lan"] = new { Enabled = true },
        };
        if (!existingAccounts) section["Bootstrap"] = new { AdminUsername = arguments.AdminUsername, AdminPassword = adminPassword };
        var document = new { FreeSpace = section };
        if (Path.GetDirectoryName(arguments.OutputPath) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(arguments.OutputPath, JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(arguments.OutputPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);   // holds secrets
        return new SetupResult(createdRole, createdDatabase, arguments.RoleName, arguments.DatabaseName, arguments.AdminUsername, existingAccounts ? null : adminPassword, arguments.OutputPath, existingAccounts);
    }
}
