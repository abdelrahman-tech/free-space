using FreeSpace.TestKit;

namespace FreeSpace.TestKit.Tests;

// Internal on purpose: assembly-level discovery only picks up public top-level classes,
// so these deliberately failing samples never run as part of the real suite.

internal sealed class PassingSample
{
    [Fact] public void First() { }
    [Fact] public void Second() { }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Rows(int value) => Assert.InRange(value, 1, 3);

    public void NotATest() => throw new InvalidOperationException("must never be invoked");
}

internal sealed class NewlineArgumentSample
{
    [Theory]
    [InlineData("line one\nline two")]
    [InlineData("tab\there")]
    public void Row(string text) => Assert.NotNull(text);
}

internal sealed class FailingSample
{
    [Fact] public void AssertionFails() => Assert.True(false, "expected failure");
    [Fact] public void UnexpectedExceptionFails() => throw new InvalidOperationException("kaboom");
    [Fact] public void Passes() { }
}

internal sealed class SkippedSample
{
    [Fact(Skip = "not today")] public void Skipped() => Assert.Fail("must not run");
    [Theory] public void TheoryWithoutRows(int value) => Assert.Fail("must not run " + value);
}

internal sealed class AsyncSample
{
    [Fact] public async Task AsyncPasses() => await Task.Delay(5);
    [Fact] public ValueTask ValueTaskPasses() => ValueTask.CompletedTask;
    [Fact] public async Task AsyncFails() { await Task.Yield(); Assert.Fail("async failure"); }
}

internal sealed class HangingSample
{
    [Fact] public Task NeverFinishesInTime() => Task.Delay(TimeSpan.FromSeconds(30));
}

internal sealed class CountingFixture : IAsyncLifetime
{
    public static int Created, Initialized, Disposed;
    public bool IsInitialized { get; private set; }
    public CountingFixture() => Created++;
    public Task InitializeAsync() { Initialized++; IsInitialized = true; return Task.CompletedTask; }
    public Task DisposeAsync() { Disposed++; return Task.CompletedTask; }
}

internal sealed class FixtureIdentitySample : IClassFixture<CountingFixture>
{
    public static readonly List<int> SeenFixtureHashes = [];
    public static readonly List<bool> SeenInitializedFlags = [];
    private readonly CountingFixture _fixture;
    public FixtureIdentitySample(CountingFixture fixture) => _fixture = fixture;
    [Fact] public void A() => Record();
    [Fact] public void B() => Record();
    [Fact] public void C() => Record();
    private void Record()
    {
        SeenFixtureHashes.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_fixture));
        SeenInitializedFlags.Add(_fixture.IsInitialized);
    }
}

internal sealed class OtherFixtureSample : IClassFixture<CountingFixture>
{
    public OtherFixtureSample(CountingFixture fixture) { _ = fixture; }
    [Fact] public void Only() { }
}

internal sealed class PerTestInstanceSample
{
    public static int Constructed;
    public PerTestInstanceSample() => Constructed++;
    [Fact] public void A() { }
    [Fact] public void B() { }
    [Fact] public void C() { }
}

internal sealed class DisposeAfterFailureSample : IDisposable
{
    public static bool Disposed;
    [Fact] public void Throws() => throw new InvalidOperationException("fails on purpose");
    public void Dispose() => Disposed = true;
}

internal sealed class AsyncDisposableOnlySample : IAsyncDisposable
{
    public static bool Disposed;
    [Fact] public void Body() { }
    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
}

internal sealed class ThrowingInitializeSample : IAsyncLifetime
{
    public static bool DisposeCalled;
    public Task InitializeAsync() => throw new InvalidOperationException("init failed");
    [Fact] public void NeverRuns() => Assert.Fail("body must not run when initialization fails");
    public Task DisposeAsync() { DisposeCalled = true; return Task.CompletedTask; }
}

internal sealed class FixtureSample : IClassFixture<CountingFixture>
{
    private readonly CountingFixture _fixture;
    public FixtureSample(CountingFixture fixture) => _fixture = fixture;
    [Fact] public void One() => Assert.NotNull(_fixture);
    [Fact] public void Two() => Assert.NotNull(_fixture);
    [Fact] public void Three() => Assert.NotNull(_fixture);
}

internal sealed class LifecycleSample : IAsyncLifetime, IDisposable
{
    public static readonly List<string> Log = [];
    public LifecycleSample() => Log.Add("ctor");
    public Task InitializeAsync() { Log.Add("init"); return Task.CompletedTask; }
    [Fact] public void Body() => Log.Add("body");
    public Task DisposeAsync() { Log.Add("disposeAsync"); return Task.CompletedTask; }
    public void Dispose() => Log.Add("dispose");
}

internal sealed class MemberDataSample
{
    public static IEnumerable<object?[]> Rows => [[1, "a"], [2, "b"], [3, "c"], [4, "d"]];
    [Theory] [MemberData(nameof(Rows))] public void FromMember(int number, string text) => Assert.NotNull(text + number);
}

internal sealed class UnfixturedSample
{
    public UnfixturedSample(CountingFixture undeclared) { _ = undeclared; }
    [Fact] public void Anything() { }
}

internal static class ConversionTargets
{
    public static void OneLong(long value) { }
    public static void OneGuid(Guid value) { }
    public static void OneEnum(DayOfWeek value) { }
    public static void OneInt(int value) { }
    public static void OneNullableInt(int? value) { }
    public static void OneString(string? value) { }
    public static void OneDate(DateOnly value) { }
    public static void OneTime(TimeOnly value) { }
    public static void OneOffset(DateTimeOffset value) { }
    public static void OneDouble(double value) { }
    public static void Two(int first, int second) { }
}
