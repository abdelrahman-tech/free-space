using FreeSpace.TestKit;

namespace FreeSpace.TestKit.Tests;

/// <summary>Helper that observes whether an assertion fails without using the assertions under test.</summary>
internal static class AssertionProbe
{
    public static bool Fails(Action assertion)
    {
        try { assertion(); return false; }
        catch (AssertionException) { return true; }
    }

    public static string? FailureMessage(Action assertion)
    {
        try { assertion(); return null; }
        catch (AssertionException ex) { return ex.Message; }
    }
}
