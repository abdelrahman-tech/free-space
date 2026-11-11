using System.Globalization;
using System.Text.RegularExpressions;
using FreeSpace.Domain.Common;

namespace FreeSpace.Web.Setup;

/// <summary>Options of the <c>setup</c> command. Names are restricted to a safe alphabet because they end up inside SQL identifiers.</summary>
public sealed partial record SetupArguments
{
    public string Host { get; init; } = "127.0.0.1";

    public int Port { get; init; } = 5432;

    public string SuperuserName { get; init; } = "postgres";

    public string? SuperuserPassword { get; init; }

    public string DatabaseName { get; init; } = "freespace";

    public string RoleName { get; init; } = "freespace_app";

    public string AdminUsername { get; init; } = "admin";

    public string OutputPath { get; init; } = Path.Combine(Directory.GetCurrentDirectory(), "freespace.local.json");

    public bool Force { get; init; }

    public static SetupArguments Parse(IReadOnlyList<string> args)
    {
        SetupArguments result = new();
        for (int index = 0; index < args.Count; index++)
        {
            string argument = args[index];
            string name = argument;
            string? value = null;
            int equals = argument.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0) { name = argument[..equals]; value = argument[(equals + 1)..]; }

            if (name == "--force") { result = result with { Force = true }; continue; }
            if (name is not ("--host" or "--port" or "--superuser" or "--superuser-password" or "--database" or "--role" or "--output" or "--admin-username"))
                throw new DomainValidationException(name, $"Unknown option '{name}'. Options: --host, --port, --superuser, --superuser-password, --database, --role, --admin-username, --output, --force.");
            if (value is null)
            {
                if (index + 1 >= args.Count) throw new DomainValidationException(name, $"Option '{name}' needs a value.");
                value = args[++index];
            }
            result = name switch
            {
                "--host" => result with { Host = value },
                "--port" => result with { Port = ParsePort(value) },
                "--superuser" => result with { SuperuserName = value },
                "--superuser-password" => result with { SuperuserPassword = value },
                "--database" => result with { DatabaseName = RequireIdentifier(name, value) },
                "--role" => result with { RoleName = RequireIdentifier(name, value) },
                "--admin-username" => result with { AdminUsername = RequireAdminUsername(value) },
                _ => result with { OutputPath = Path.GetFullPath(value) },
            };
        }
        return result;
    }

    private static int ParsePort(string text)
        => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is >= 1 and <= 65535
            ? port
            : throw new DomainValidationException("--port", $"'{text}' is not a valid port (1-65535).");

    private static string RequireIdentifier(string option, string value)
        => IdentifierPattern().IsMatch(value)
            ? value
            : throw new DomainValidationException(option, $"'{value}' is not allowed for {option}: use lower-case letters, digits and underscores, starting with a letter (at most 31 characters).");

    private static string RequireAdminUsername(string value)
        => value.Trim().Length >= 3 ? value.Trim() : throw new DomainValidationException("--admin-username", "The administrator username needs at least 3 characters.");

    [GeneratedRegex("^[a-z][a-z0-9_]{0,30}$")]
    private static partial Regex IdentifierPattern();
}
