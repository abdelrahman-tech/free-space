using FreeSpace.Domain.Common;
using FreeSpace.TestKit;
using FreeSpace.Web.Setup;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;

namespace FreeSpace.Web.Tests.Setup;

/// <summary>The optional <c>freespace.local.json</c> written by setup: lowest-priority configuration, so command line and environment still win.</summary>
public sealed class LocalConfigFileTests
{
    private static string WriteFile(string json)
    {
        string path = Path.Combine(Path.GetTempPath(), "fs-local-" + Guid.NewGuid().ToString("N"), "freespace.local.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return path;
    }

    [Fact] public void ResolvePath_NothingConfigured_IsInTheCurrentDirectory() => Assert.Equal(Path.Combine("C:\\work", "freespace.local.json"), LocalConfigFile.ResolvePath(null, "C:\\work"));

    [Fact] public void ResolvePath_ConfiguredAbsolutePath_IsUsedAsIs() => Assert.Equal(Path.GetFullPath("/etc/fs.json"), LocalConfigFile.ResolvePath("/etc/fs.json", "/work"));

    [Fact] public void ResolvePath_ConfiguredRelativePath_IsRelativeToTheCurrentDirectory() => Assert.Equal(Path.Combine("/work", "cfg", "fs.json"), LocalConfigFile.ResolvePath("cfg/fs.json", "/work"));

    [Fact]
    public void AddTo_ValuesInTheFile_AreVisibleInConfiguration()
    {
        string path = WriteFile("{\"FreeSpace\":{\"PublicBaseUrl\":\"https://from.file\"}}");
        ConfigurationManager configuration = new();
        LocalConfigFile.AddTo(configuration, path);
        Assert.Equal("https://from.file", configuration["FreeSpace:PublicBaseUrl"]);
    }

    [Fact] public void ResolvePath_BlankConfiguredPath_UsesTheDefault() => Assert.Equal(Path.Combine("/work", "freespace.local.json"), LocalConfigFile.ResolvePath("   ", "/work"));

    [Fact] public void ResolvePath_ConfiguredPathWithSpaces_IsKept() => Assert.Equal(Path.Combine("/work", "my project", "fs.json"), LocalConfigFile.ResolvePath("my project/fs.json", "/work"));

    [Fact]
    public void AddTo_MissingFile_IsIgnored()
    {
        ConfigurationManager configuration = new();
        LocalConfigFile.AddTo(configuration, Path.Combine(Path.GetTempPath(), "nope-" + Guid.NewGuid().ToString("N") + ".json"));
        Assert.Null(configuration["FreeSpace:PublicBaseUrl"]);
    }

    [Fact]
    public void AddTo_MalformedJson_ExplainsWhichFileIsBroken()
    {
        string path = WriteFile("{ not json");
        DomainValidationException error = Assert.Throws<DomainValidationException>(() => LocalConfigFile.AddTo(new ConfigurationManager(), path));
        Assert.Contains(path, error.Message);
    }

    [Fact]
    public void AddTo_EmptyFile_IsTreatedAsMalformedWithAClearMessage()
    {
        string path = WriteFile("");
        Assert.Throws<DomainValidationException>(() => LocalConfigFile.AddTo(new ConfigurationManager(), path));
    }

    [Fact]
    public async Task AddTo_EnvironmentOrArguments_OverrideTheFile()
    {
        string path = WriteFile("{\"FreeSpace\":{\"PublicBaseUrl\":\"https://from.file\",\"SessionHours\":3}}");
        WebApplicationBuilder builder = WebApplication.CreateBuilder(["--FreeSpace:PublicBaseUrl=https://from.args"]);
        LocalConfigFile.AddTo(builder.Configuration, path);
        LocalConfigFile.ReapplyHigherPrioritySources(builder.Configuration, ["--FreeSpace:PublicBaseUrl=https://from.args"]);
        Assert.Equal("https://from.args", builder.Configuration["FreeSpace:PublicBaseUrl"]);
        Assert.Equal("3", builder.Configuration["FreeSpace:SessionHours"]);
        await Task.CompletedTask;
    }

    [Fact]
    public void AddTo_FileValues_DoNotOverrideWhatTheCallerAddsAfterwards()
    {
        string path = WriteFile("{\"FreeSpace\":{\"SessionHours\":3}}");
        ConfigurationManager configuration = new();
        LocalConfigFile.AddTo(configuration, path);
        configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["FreeSpace:SessionHours"] = "9" });
        Assert.Equal("9", configuration["FreeSpace:SessionHours"]);
    }
}
