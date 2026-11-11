using System.Reflection;
using FreeSpace.TestKit;

namespace FreeSpace.TestKit.Tests;

public sealed class TestRunnerTests
{
    private static MethodInfo Target(string name) => typeof(ConversionTargets).GetMethod(name)!;
    private static object?[] Convert(string method, params object?[] values) => TestRunner.ConvertArguments(Target(method), values);

    // ---- ConvertArguments ------------------------------------------------------------------
    [Fact] public void ConvertArguments_WidensIntToLong() { object? v = Convert("OneLong", 5)[0]; Assert.Equal(typeof(long), v!.GetType()); Assert.Equal(5L, (long)v); }
    [Fact] public void ConvertArguments_ParsesGuidFromString() => Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), (Guid)Convert("OneGuid", "11111111-2222-3333-4444-555555555555")[0]!);
    [Fact] public void ConvertArguments_ParsesEnumFromNameCaseInsensitively() => Assert.Equal(DayOfWeek.Friday, (DayOfWeek)Convert("OneEnum", "friday")[0]!);
    [Fact] public void ConvertArguments_ParsesEnumFromNumber() => Assert.Equal(DayOfWeek.Tuesday, (DayOfWeek)Convert("OneEnum", 2)[0]!);
    [Fact] public void ConvertArguments_NullBecomesDefaultForValueType() => Assert.Equal(0, (int)Convert("OneInt", (object?)null)[0]!);
    [Fact] public void ConvertArguments_NullStaysNullForNullableAndReferenceTypes() { Assert.Null(Convert("OneNullableInt", (object?)null)[0]); Assert.Null(Convert("OneString", (object?)null)[0]); }
    [Fact] public void ConvertArguments_ParsesDateAndTimeStrings() { Assert.Equal(new DateOnly(2026, 10, 5), (DateOnly)Convert("OneDate", "2026-10-05")[0]!); Assert.Equal(new TimeOnly(10, 30), (TimeOnly)Convert("OneTime", "10:30")[0]!); }
    [Fact] public void ConvertArguments_ParsesDateTimeOffsetPreservingOffset() => Assert.Equal(TimeSpan.FromHours(3), ((DateTimeOffset)Convert("OneOffset", "2026-10-05T10:05:00+03:00")[0]!).Offset);
    [Fact] public void ConvertArguments_ConvertsIntToDouble() => Assert.Equal(3.0, (double)Convert("OneDouble", 3)[0]!);
    [Fact] public void ConvertArguments_WrongArgumentCountThrows() => Assert.Throws<InvalidOperationException>(() => Convert("Two", 1));

    // ---- Discover --------------------------------------------------------------------------
    private static List<TestRunner.TestCase> Cases(params Type[] types) => TestRunner.Discover(types).ToList();

    [Fact] public void Discover_CountsFactsAndTheoryRows() => Assert.Equal(5, Cases(typeof(PassingSample)).Count);
    [Fact] public void Discover_IgnoresMethodsWithoutAttribute() => Assert.DoesNotContain("NotATest", Cases(typeof(PassingSample)).Select(testCase => testCase.Method.Name));
    [Fact] public void Discover_ExpandsMemberDataRows() => Assert.Equal(4, Cases(typeof(MemberDataSample)).Count);
    [Fact] public void Discover_TheoryWithoutRowsIsReportedAsSkipped() => Assert.Contains("no data rows", Cases(typeof(SkippedSample)).Single(testCase => testCase.Method.Name == "TheoryWithoutRows").SkipReason);
    [Fact] public void Discover_CarriesSkipReason() => Assert.Equal("not today", Cases(typeof(SkippedSample)).Single(testCase => testCase.Method.Name == "Skipped").SkipReason);
    [Fact] public void Discover_DisplayNameIncludesArguments() => Assert.Contains("PassingSample.Rows(2)", Cases(typeof(PassingSample)).Select(testCase => testCase.DisplayName));
    [Fact] public void Discover_PreservesDeclarationOrderWithinClass() => Assert.Equal(new[] { "First", "Second" }, Cases(typeof(PassingSample)).Where(testCase => testCase.Arguments.Length == 0).Select(testCase => testCase.Method.Name).ToArray());
    [Fact] public void Discover_EmptyTypeListYieldsNothing() => Assert.Empty(Cases());

    // ---- RunAsync (end to end on sample classes) -------------------------------------------
    private static async Task<(int ExitCode, List<string[]> Rows)> RunSample(Type[] types, params string[] extraArgs)
    {
        string tsv = Path.Combine(Path.GetTempPath(), $"freespace-testkit-{Guid.NewGuid():N}.tsv");
        try
        {
            TextWriter original = Console.Out;
            Console.SetOut(TextWriter.Null); // sample runs must not pollute the real log
            int exitCode;
            try { exitCode = await TestRunner.RunAsync(types, ["--quiet", "--tsv", tsv, .. extraArgs]); }
            finally { Console.SetOut(original); }
            List<string[]> rows = File.Exists(tsv) ? File.ReadAllLines(tsv).Skip(1).Select(line => line.Split('\t')).ToList() : [];
            return (exitCode, rows);
        }
        finally { if (File.Exists(tsv)) File.Delete(tsv); }
    }

    [Fact] public async Task RunAsync_AllPassingReturnsZero() { (int code, var rows) = await RunSample([typeof(PassingSample)]); Assert.Equal(0, code); Assert.All(rows, resultRow => Assert.Equal("Passed", resultRow[3])); }
    [Fact] public async Task RunAsync_AnyFailureReturnsOne() { (int code, var rows) = await RunSample([typeof(FailingSample)]); Assert.Equal(1, code); Assert.Equal(2, rows.Count(resultRow => resultRow[3] == "Failed")); }
    [Fact] public async Task RunAsync_SkippedCasesDoNotFailTheRun() { (int code, var rows) = await RunSample([typeof(SkippedSample)]); Assert.Equal(0, code); Assert.All(rows, resultRow => Assert.Equal("Skipped", resultRow[3])); }
    [Fact] public async Task RunAsync_RunsAsyncAndValueTaskTestsAndReportsAsyncFailure() { (_, var rows) = await RunSample([typeof(AsyncSample)]); Assert.Equal(2, rows.Count(resultRow => resultRow[3] == "Passed")); Assert.Contains("async failure", rows.Single(resultRow => resultRow[3] == "Failed")[5]); }
    [Fact] public async Task RunAsync_FilterSelectsMatchingCasesOnly() { (_, var rows) = await RunSample([typeof(PassingSample), typeof(FailingSample)], "--filter", "PassingSample.Rows"); Assert.Equal(3, rows.Count); }
    [Fact] public async Task RunAsync_NoMatchingTestsIsNotSilentlyGreen() { (int code, _) = await RunSample([typeof(PassingSample)], "--filter", "does-not-exist"); Assert.Equal(1, code); }
    [Fact] public async Task RunAsync_UnknownArgumentThrows() => await Assert.ThrowsAsync<ArgumentException>(() => RunSample([typeof(PassingSample)], "--bogus"));
    [Fact] public async Task RunAsync_TimeoutFailsHangingTest() { (int code, var rows) = await RunSample([typeof(HangingSample)], "--timeout", "0.3"); Assert.Equal(1, code); Assert.Contains("Timed out after 0.3s", rows.Single()[5]); }
    [Fact] public async Task RunAsync_TsvHasOneRowPerCaseEvenWhenArgumentsContainLineBreaksOrTabs()
    {
        (_, var rows) = await RunSample([typeof(PassingSample), typeof(NewlineArgumentSample)]);
        Assert.Equal(7, rows.Count);
        Assert.All(rows, resultRow => Assert.Equal(6, resultRow.Length));
        Assert.Equal(2, rows.Count(resultRow => resultRow[0] == "NewlineArgumentSample"));
    }
    [Fact] public async Task RunAsync_ListOnlyDoesNotExecuteTests() { (int code, var rows) = await RunSample([typeof(FailingSample)], "--list"); Assert.Equal(0, code); Assert.Empty(rows); }

    // ---- Fixtures --------------------------------------------------------------------------
    private static void ResetFixtureCounters() => (CountingFixture.Created, CountingFixture.Initialized, CountingFixture.Disposed) = (0, 0, 0);

    [Fact]
    public async Task Fixture_IsCreatedOncePerClassAndDisposedAfterwards()
    {
        ResetFixtureCounters();
        (int code, _) = await RunSample([typeof(FixtureSample)]);
        Assert.Equal(0, code);
        Assert.Equal((1, 1, 1), (CountingFixture.Created, CountingFixture.Initialized, CountingFixture.Disposed));
    }

    [Fact]
    public async Task Fixture_WithoutDeclaredInterfaceFailsEveryCase()
    {
        (int code, var rows) = await RunSample([typeof(UnfixturedSample)]);
        Assert.Equal(1, code);
        Assert.Contains("IClassFixture", rows.Single()[5]);
    }

    [Fact]
    public async Task Fixture_SameInstanceIsSharedByAllTestsOfTheClass()
    {
        FixtureIdentitySample.SeenFixtureHashes.Clear();
        await RunSample([typeof(FixtureIdentitySample)]);
        Assert.Equal(3, FixtureIdentitySample.SeenFixtureHashes.Count);
        Assert.Equal(1, FixtureIdentitySample.SeenFixtureHashes.Distinct().Count());
    }

    [Fact]
    public async Task Fixture_IsInitializedBeforeAnyTestRuns()
    {
        FixtureIdentitySample.SeenInitializedFlags.Clear();
        await RunSample([typeof(FixtureIdentitySample)]);
        Assert.All(FixtureIdentitySample.SeenInitializedFlags, flag => Assert.True(flag));
    }

    [Fact]
    public async Task Fixture_DifferentClassesGetTheirOwnInstances()
    {
        ResetFixtureCounters();
        await RunSample([typeof(FixtureSample), typeof(OtherFixtureSample)]);
        Assert.Equal((2, 2, 2), (CountingFixture.Created, CountingFixture.Initialized, CountingFixture.Disposed));
    }

    // ---- Lifecycle -------------------------------------------------------------------------
    [Fact]
    public async Task Lifecycle_RunsConstructorInitBodyThenDisposals()
    {
        LifecycleSample.Log.Clear();
        await RunSample([typeof(LifecycleSample)]);
        Assert.Equal(new[] { "ctor", "init", "body", "disposeAsync", "dispose" }, LifecycleSample.Log.ToArray());
    }

    [Fact]
    public async Task Lifecycle_CreatesANewInstancePerTestCase()
    {
        PerTestInstanceSample.Constructed = 0;
        await RunSample([typeof(PerTestInstanceSample)]);
        Assert.Equal(3, PerTestInstanceSample.Constructed);
    }

    [Fact]
    public async Task Lifecycle_DisposesEvenWhenTheTestFails()
    {
        DisposeAfterFailureSample.Disposed = false;
        (int code, _) = await RunSample([typeof(DisposeAfterFailureSample)]);
        Assert.Equal(1, code);
        Assert.True(DisposeAfterFailureSample.Disposed);
    }

    [Fact]
    public async Task Lifecycle_SupportsAsyncDisposableOnlyClasses()
    {
        AsyncDisposableOnlySample.Disposed = false;
        await RunSample([typeof(AsyncDisposableOnlySample)]);
        Assert.True(AsyncDisposableOnlySample.Disposed);
    }

    [Fact]
    public async Task Lifecycle_FailedInitializationSkipsTheBodyButStillCleansUp()
    {
        ThrowingInitializeSample.DisposeCalled = false;
        (int code, var rows) = await RunSample([typeof(ThrowingInitializeSample)]);
        Assert.Equal(1, code);
        Assert.Contains("init failed", rows.Single()[5]);
        Assert.True(ThrowingInitializeSample.DisposeCalled);
    }
}
