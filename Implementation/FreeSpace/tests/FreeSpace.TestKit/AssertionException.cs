namespace FreeSpace.TestKit;

/// <summary>Thrown by <see cref="Assert"/> when an expectation is not met.</summary>
public sealed class AssertionException : Exception
{
    public AssertionException(string message) : base(message) { }
}
