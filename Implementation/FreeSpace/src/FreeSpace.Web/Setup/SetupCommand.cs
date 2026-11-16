using System.Text;
using FreeSpace.Domain.Common;
using FreeSpace.Web.Hosting;

namespace FreeSpace.Web.Setup;

/// <summary><c>dotnet run --project src/FreeSpace.Web -c Release -- setup</c>: prompts, runs <see cref="LocalSetup"/>, prints the result or a plain explanation.</summary>
public static class SetupCommand
{
    /// <returns>0 on success, 1 when setup could not complete, 2 when the arguments were wrong.</returns>
    public static async Task<int> ExecuteAsync(IReadOnlyList<string> args, TextWriter output, TextWriter errors, Func<string?> promptForPassword, CancellationToken cancellationToken)
    {
        SetupArguments arguments;
        try { arguments = SetupArguments.Parse(args); }
        catch (DomainValidationException error)
        {
            await errors.WriteLineAsync(error.Message);
            return 2;
        }

        if (arguments.SuperuserPassword is null)
        {
            string? fromEnvironment = Environment.GetEnvironmentVariable("PGPASSWORD");
            arguments = arguments with { SuperuserPassword = !string.IsNullOrEmpty(fromEnvironment) ? fromEnvironment : promptForPassword() ?? string.Empty };
        }

        try
        {
            SetupResult result = await LocalSetup.RunAsync(arguments, cancellationToken);
            await output.WriteLineAsync(Summarize(result));
            return 0;
        }
        catch (SetupException error)
        {
            await errors.WriteLineAsync($"\n{error.Message}\n");
            return 1;
        }
        catch (FreeSpace.Infrastructure.Postgres.PgException error) when (error.SqlState is "28P01" or "28000")
        {
            await errors.WriteLineAsync($"\nPostgreSQL rejected the administrator login '{arguments.SuperuserName}'. Give its password with --superuser-password, or set the PGPASSWORD variable, or choose another account with --superuser.\n");
            return 1;
        }
        catch (Exception error) when (StartupDiagnostics.Describe(error, $"Host={arguments.Host};Port={arguments.Port};Database=postgres;Username={arguments.SuperuserName}") is { } explanation)
        {
            await errors.WriteLineAsync($"\nSetup could not finish.\n{explanation}\n");
            return 1;
        }
    }

    public static string Summarize(SetupResult result)
    {
        StringBuilder text = new();
        text.AppendLine().AppendLine("Setup finished.").AppendLine();
        text.AppendLine(result.CreatedRole ? $"  Database user '{result.RoleName}' created." : $"  Database user '{result.RoleName}' already existed; it was given a new password.");
        text.AppendLine(result.CreatedDatabase ? $"  Database '{result.DatabaseName}' created." : $"  Database '{result.DatabaseName}' already existed and was kept.");
        text.AppendLine($"  Settings and generated secrets saved to {result.ConfigPath}").AppendLine("  (keep that file private; it is ignored by git).").AppendLine();
        if (result.ExistingAccountsKept)
        {
            text.AppendLine("  The database already has accounts, so every sign-in is unchanged and no new administrator password was made.");
            text.AppendLine("  Forgot the administrator password? Set a new one with:").AppendLine("    dotnet run --project src/FreeSpace.Web -c Release -- reset-admin").AppendLine();
        }
        else
        {
            text.AppendLine("  First administrator account (shown only now - change the password after signing in):");
            text.AppendLine($"    username: {result.AdminUsername}");
            text.AppendLine($"    password: {result.AdminPassword}").AppendLine();
        }
        text.AppendLine("  Start the site with:").AppendLine("    dotnet run --project src/FreeSpace.Web -c Release");
        return text.ToString();
    }
}
