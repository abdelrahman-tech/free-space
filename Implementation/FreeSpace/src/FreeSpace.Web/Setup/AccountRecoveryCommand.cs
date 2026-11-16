using FreeSpace.Domain.Common;
using FreeSpace.Web.Hosting;

namespace FreeSpace.Web.Setup;

/// <summary><c>dotnet run --project src/FreeSpace.Web -c Release -- reset-admin [--username NAME]</c></summary>
public static class AccountRecoveryCommand
{
    /// <returns>0 on success, 1 when the reset could not be done, 2 when the arguments were wrong.</returns>
    public static async Task<int> ExecuteAsync(IReadOnlyList<string> args, TextWriter output, TextWriter errors, CancellationToken cancellationToken)
    {
        AccountRecoveryArguments arguments;
        try { arguments = AccountRecoveryArguments.Parse(args); }
        catch (DomainValidationException error)
        {
            await errors.WriteLineAsync(error.Message);
            return 2;
        }

        try
        {
            await using WebApplication app = await FreeSpaceApplication.CreateAsync([]);
            string password = await AccountRecovery.ResetAsync(app.Services, arguments.Username, cancellationToken);
            await output.WriteLineAsync($"\nNew password for '{arguments.Username}' (shown only now; change it after signing in):\n    {password}\n\nSessions that were already open in a site that is currently running are not ended by this command (a separate program cannot reach the running site's memory). They expire by themselves, 8 hours after sign-in. To end them at once, stop the site and run setup with --force, which also changes the key that signs sessions.");
            return 0;
        }
        catch (SetupException error)
        {
            await errors.WriteLineAsync($"\n{error.Message}\n");
            return 1;
        }
        catch (Exception error) when (error is StartupFailedException or DomainValidationException)
        {
            await errors.WriteLineAsync($"\nCould not reach the database.\n{(error is StartupFailedException ? error.Message : StartupDiagnostics.Describe(error, null))}\n");
            return 1;
        }
    }
}
