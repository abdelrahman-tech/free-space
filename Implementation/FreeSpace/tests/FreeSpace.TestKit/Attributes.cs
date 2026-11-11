namespace FreeSpace.TestKit;

/// <summary>Marks a parameterless method as a single test case (xUnit-compatible name).</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public class FactAttribute : Attribute
{
    /// <summary>When set, the test is reported as skipped with this reason.</summary>
    public string? Skip { get; init; }
}

/// <summary>Marks a method whose cases come from <see cref="InlineDataAttribute"/> / <see cref="MemberDataAttribute"/>.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class TheoryAttribute : FactAttribute;

/// <summary>Supplies one argument row to a <see cref="TheoryAttribute"/> method.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class InlineDataAttribute(params object?[]? data) : Attribute
{
    public object?[] Data { get; } = data ?? [null];
}

/// <summary>Supplies argument rows from a static property or method returning <c>IEnumerable&lt;object?[]&gt;</c>.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class MemberDataAttribute(string memberName) : Attribute
{
    public string MemberName { get; } = memberName;
}

/// <summary>Shares one fixture instance across all tests of a class (constructor-injected).</summary>
public interface IClassFixture<TFixture> where TFixture : class;

/// <summary>Async setup/teardown for test classes and fixtures.</summary>
public interface IAsyncLifetime
{
    Task InitializeAsync();
    Task DisposeAsync();
}
