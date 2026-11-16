using FreeSpace.Domain.Common;
using FreeSpace.Web;
using FreeSpace.Web.Hosting;

if (args.Length > 0 && args[0].Equals("setup", StringComparison.OrdinalIgnoreCase))
    return await FreeSpace.Web.Setup.SetupCommand.ExecuteAsync(args[1..], Console.Out, Console.Error, PromptForPassword, CancellationToken.None);

if (args.Length > 0 && args[0].Equals("reset-admin", StringComparison.OrdinalIgnoreCase))
    return await FreeSpace.Web.Setup.AccountRecoveryCommand.ExecuteAsync(args[1..], Console.Out, Console.Error, CancellationToken.None);

try
{
    WebApplication app = await FreeSpaceApplication.CreateAsync(args);
    if (app.Services.GetService<FreeSpace.Web.Lan.LanPlan>() is { } lanPlan)
        Console.WriteLine(FreeSpace.Web.Lan.LanBanner.Render(lanPlan, app.Services.GetRequiredService<FreeSpace.Web.Configuration.FreeSpaceSettings>().Lan.HttpsPort));
    await app.RunAsync();
}
catch (Exception error) when (error is StartupFailedException or DomainValidationException)
{
    await Console.Error.WriteLineAsync($"\nFree Space could not start.\n{(error is StartupFailedException ? error.Message : StartupDiagnostics.Describe(error, null))}\n");
    return 1;
}
return 0;

// Reads a password without echoing it. Returns null when input is redirected (a script must pass --superuser-password or PGPASSWORD).
static string? PromptForPassword()
{
    if (Console.IsInputRedirected) return null;
    Console.Write("PostgreSQL administrator ('postgres') password: ");
    System.Text.StringBuilder typed = new();
    while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } key)
    {
        if (key.Key == ConsoleKey.Backspace) { if (typed.Length > 0) typed.Length--; }
        else if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
    }
    Console.WriteLine();
    return typed.ToString();
}
