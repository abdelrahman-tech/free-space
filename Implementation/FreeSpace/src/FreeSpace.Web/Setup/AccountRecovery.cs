using FreeSpace.Application.Abstractions;
using FreeSpace.Application.Common;
using FreeSpace.Application.Users;
using FreeSpace.Domain.Common;
using FreeSpace.Domain.Users;

namespace FreeSpace.Web.Setup;

public sealed record AccountRecoveryArguments(string Username)
{
    public static AccountRecoveryArguments Parse(IReadOnlyList<string> args)
    {
        string username = "admin";
        for (int index = 0; index < args.Count; index++)
        {
            string argument = args[index];
            string name = argument, value = string.Empty;
            int equals = argument.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0) { name = argument[..equals]; value = argument[(equals + 1)..]; }
            if (name != "--username") throw new DomainValidationException(name, $"Unknown option '{name}'. The only option is --username.");
            if (equals <= 0)
            {
                if (index + 1 >= args.Count) throw new DomainValidationException(name, "Option '--username' needs a value.");
                value = args[++index];
            }
            username = string.IsNullOrWhiteSpace(value) ? throw new DomainValidationException(name, "The username must not be blank.") : value.Trim();
        }
        return new AccountRecoveryArguments(username);
    }
}

/// <summary>
/// Recovery for a lost or never-applied password. It acts directly on the database, as the installer: whoever can run this on the
/// server (and so can read the saved database credentials) could already change the data, so it needs no extra proof.
/// </summary>
public static class AccountRecovery
{
    /// <returns>The new password, shown once by the caller.</returns>
    public static async Task<string> ResetAsync(IServiceProvider services, string username, CancellationToken cancellationToken)
    {
        IUserRepository users = services.GetRequiredService<IUserRepository>();
        User user = await users.FindByUsernameAsync(username, cancellationToken)
            ?? throw new SetupException($"There is no account named '{username}'. Sign in as an administrator and open Users to see the names, or create the account there.");

        UserManagementService management = services.GetRequiredService<UserManagementService>();
        Actor installer = new(Guid.CreateVersion7(), UserType.Admin, PermissionCodes.All.ToHashSet(StringComparer.Ordinal));
        string password = SetupSecrets.AdminPassword();
        if (!user.IsActive) await management.ActivateUserAsync(installer, user.Id, cancellationToken);
        await management.ResetPasswordAsync(installer, user.Id, password, cancellationToken);
        return password;
    }
}
