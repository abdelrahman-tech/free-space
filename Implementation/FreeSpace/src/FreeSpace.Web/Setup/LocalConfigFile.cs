using System.Text.Json;
using FreeSpace.Domain.Common;
using Microsoft.Extensions.Configuration;

namespace FreeSpace.Web.Setup;

/// <summary>The optional <c>freespace.local.json</c> written by <c>setup</c>; read as the lowest-priority source after appsettings.</summary>
public static class LocalConfigFile
{
    public const string FileName = "freespace.local.json";
    public const string PathSettingName = "FreeSpace:LocalConfigFile";

    public static string ResolvePath(string? configuredPath, string currentDirectory)
        => string.IsNullOrWhiteSpace(configuredPath) ? Path.Combine(currentDirectory, FileName) : Path.GetFullPath(Path.Combine(currentDirectory, configuredPath));

    public static void AddTo(IConfigurationBuilder configuration, string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            using JsonDocument _ = JsonDocument.Parse(File.ReadAllText(path));   // validate here so the message can name the file
        }
        catch (JsonException error)
        {
            throw new DomainValidationException("LocalConfigFile", $"The configuration file {path} is not valid JSON ({error.Message}). Fix it, or delete it and run setup again.");
        }
        configuration.AddJsonFile(new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.GetDirectoryName(Path.GetFullPath(path))!, Microsoft.Extensions.FileProviders.Physical.ExclusionFilters.None), Path.GetFileName(path), optional: false, reloadOnChange: false);
    }

    /// <summary>Environment variables and the command line must beat the file, so they are added again after it.</summary>
    public static void ReapplyHigherPrioritySources(IConfigurationBuilder configuration, string[] args)
    {
        configuration.AddEnvironmentVariables();
        if (args.Length > 0) configuration.AddCommandLine(args);
    }
}
