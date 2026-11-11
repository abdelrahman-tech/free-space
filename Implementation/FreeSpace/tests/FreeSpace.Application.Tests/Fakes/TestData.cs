using FreeSpace.TestKit;
using FreeSpace.Domain.Common;

namespace FreeSpace.Application.Tests;

/// <summary>Small helpers shared by the Application tests.</summary>
internal static class TestData
{
    public static string ValidationParameter(Action action) => Assert.Throws<DomainValidationException>(action).ParameterName;

    public static async Task<string> ValidationParameterAsync(Func<Task> action) => (await Assert.ThrowsAsync<DomainValidationException>(action)).ParameterName;
}
