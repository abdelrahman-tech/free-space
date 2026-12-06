using System.Net.Sockets;
using FreeSpace.Domain.Common;
using FreeSpace.Infrastructure.Postgres;

namespace FreeSpace.Web.Hosting;

/// <summary>Turns the exceptions a first run can hit (database down, wrong password, bad setting) into a short, actionable message.</summary>
public static class StartupDiagnostics
{
    private const string SetupHint = "dotnet run --project src/FreeSpace.Web -c Release -- setup";

    /// <summary>Returns the message to show, or <c>null</c> when the exception is not a known start-up problem (the caller should let it surface).</summary>
    public static string? Describe(Exception error, string? connectionString)
    {
        (string Host, int Port, string Database, string User)? target = ParseTarget(connectionString);
        string where = target is { } known ? $"{known.Host}:{known.Port}" : "the configured address";

        foreach (Exception current in Chain(error))
        {
            switch (current)
            {
                case DomainValidationException validation:
                    return $"Configuration problem: {validation.Message}"
                           + (validation.ParameterName is "ConnectionString" or "SessionSigningKey" or "PublicBaseUrl" ? $"\n  First time here? Create all the settings with:  {SetupHint}" : string.Empty);
                case SocketException { SocketErrorCode: SocketError.ConnectionRefused }:
                    return $"Cannot reach PostgreSQL at {where}: the connection was refused.\n"
                           + "  - Is PostgreSQL running? Start the PostgreSQL service and try again.\n"
                           + "  - Is it on another port or machine? Fix FreeSpace:ConnectionString.\n"
                           + $"  - First time here? Create the database and settings with:  {SetupHint}";
                case SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData }:
                    return $"Cannot find the database host '{target?.Host ?? "(unknown)"}': the name does not resolve. Check FreeSpace:ConnectionString.";
                case SocketException { SocketErrorCode: SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable }:
                    return $"PostgreSQL at {where} did not answer. Check the address, the network and any firewall.";
                case PgException { SqlState: "28P01" or "28000" }:
                    return $"PostgreSQL rejected the user '{target?.User ?? "(unknown)"}' or its password. Check FreeSpace:ConnectionString, or run:  {SetupHint}";
                case PgException { SqlState: "42501" }:
                    return $"The database user '{target?.User ?? "(unknown)"}' is not allowed to create tables in '{target?.Database ?? "(unknown)"}' (the database was probably created by someone else).\n"
                           + $"  - Run:  {SetupHint} --force   (it re-grants the access and writes a new password)\n"
                           + $"  - Or, as the PostgreSQL administrator, connect to that database and run:  GRANT ALL ON SCHEMA public TO {target?.User ?? "<user>"};";
                case PgException { SqlState: "3D000" }:
                    return $"The database '{target?.Database ?? "(unknown)"}' does not exist on {where}. Create it with:  {SetupHint}";
                case PgProtocolException protocol when protocol.Message.Contains("TLS", StringComparison.OrdinalIgnoreCase):
                    return $"The database connection needs TLS but {where} does not offer it. Enable TLS on the server, or (trusted private network only) add 'Ssl Mode=Disable' to FreeSpace:ConnectionString.";
            }
        }
        return null;
    }

    private static IEnumerable<Exception> Chain(Exception error)
    {
        Queue<Exception> pending = new([error]);
        while (pending.TryDequeue(out Exception? current))
        {
            yield return current;
            if (current is AggregateException aggregate) foreach (Exception inner in aggregate.InnerExceptions) pending.Enqueue(inner);
            else if (current.InnerException is { } single) pending.Enqueue(single);
        }
    }

    private static (string Host, int Port, string Database, string User)? ParseTarget(string? connectionString)
    {
        try
        {
            PgConnectionSettings settings = PgConnectionSettings.Parse(connectionString);
            return (settings.Host, settings.Port, settings.Database, settings.Username);
        }
        catch (Exception parseError) when (parseError is DomainValidationException or ArgumentException or FormatException)
        {
            return null;
        }
    }
}

/// <summary>A start-up problem that has already been explained in plain words; <see cref="Exception.Message"/> is what to show.</summary>
public sealed class StartupFailedException(string message, Exception innerException) : Exception(message, innerException);
