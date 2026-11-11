using FreeSpace.TestKit;
using static FreeSpace.TestKit.Tests.AssertionProbe;

namespace FreeSpace.TestKit.Tests;

public sealed class AssertTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void True_FailsOnlyWhenConditionIsFalse(bool condition, bool shouldFail) =>
        FreeSpace.TestKit.Assert.Equal(shouldFail, Fails(() => FreeSpace.TestKit.Assert.True(condition)));

    [Fact] public void True_UsesCustomMessage() =>
        FreeSpace.TestKit.Assert.Equal("boom", FailureMessage(() => FreeSpace.TestKit.Assert.True(false, "boom")));
    [Fact] public void True_DefaultMessageMentionsActual() =>
        FreeSpace.TestKit.Assert.Contains("Actual: False", FailureMessage(() => FreeSpace.TestKit.Assert.True(false)));
    [Fact] public void True_AcceptsComputedTruth() => FreeSpace.TestKit.Assert.True(1 + 1 == 2);
    [Fact] public void True_RejectsComputedFalsehood() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.True(1 + 1 == 3)));

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void False_FailsOnlyWhenConditionIsTrue(bool condition, bool shouldFail) =>
        FreeSpace.TestKit.Assert.Equal(shouldFail, Fails(() => FreeSpace.TestKit.Assert.False(condition)));
    [Fact] public void False_UsesCustomMessage() =>
        FreeSpace.TestKit.Assert.Equal("nope", FailureMessage(() => FreeSpace.TestKit.Assert.False(true, "nope")));
    [Fact] public void False_DefaultMessageMentionsActual() =>
        FreeSpace.TestKit.Assert.Contains("Actual: True", FailureMessage(() => FreeSpace.TestKit.Assert.False(true)));
    [Fact] public void False_AcceptsNegatedCondition() => FreeSpace.TestKit.Assert.False("a".Length == 2);
    [Fact] public void False_RejectsNegatedFalsehood() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.False("a".Length == 1)));

    [Theory]
    [InlineData("failure one")]
    [InlineData("")]
    [InlineData("multi\nline")]
    [InlineData("unicode ✓")]
    [InlineData("   ")]
    public void Fail_AlwaysThrowsWithMessage(string message) =>
        FreeSpace.TestKit.Assert.Equal(message, FailureMessage(() => FreeSpace.TestKit.Assert.Fail(message)));

    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(1, 2, true)]
    [InlineData(0, -0, false)]
    [InlineData(int.MaxValue, int.MaxValue, false)]
    [InlineData(int.MinValue, int.MaxValue, true)]
    public void Equal_ComparesIntegers(int expected, int actual, bool shouldFail) =>
        FreeSpace.TestKit.Assert.Equal(shouldFail, Fails(() => FreeSpace.TestKit.Assert.Equal(expected, actual)));
    [Fact] public void Equal_StringsAreCaseSensitive() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Equal("Abc", "abc")));
    [Fact] public void Equal_NullEqualsNull() => FreeSpace.TestKit.Assert.Equal<string?>(null, null);
    [Fact] public void Equal_NullDiffersFromEmptyString() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Equal<string?>(null, "")));
    [Fact] public void Equal_SequencesCompareElementWise() => FreeSpace.TestKit.Assert.Equal(new[] { 1, 2, 3 }, new List<int> { 1, 2, 3 }.ToArray());
    [Fact] public void Equal_SequencesOfDifferentLengthDiffer() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Equal(new[] { 1, 2 }, new[] { 1, 2, 3 })));

    [Theory]
    [InlineData(1, 2, true)]
    [InlineData(1, 1, false)]
    [InlineData(-1, 1, true)]
    [InlineData(0, 0, false)]
    [InlineData(100, 101, true)]
    public void NotEqual_FailsOnlyWhenValuesMatch(int unexpected, int actual, bool passes) =>
        FreeSpace.TestKit.Assert.Equal(!passes, Fails(() => FreeSpace.TestKit.Assert.NotEqual(unexpected, actual)));
    [Fact] public void NotEqual_NullVersusValuePasses() => FreeSpace.TestKit.Assert.NotEqual<string?>(null, "x");

    [Theory]
    [InlineData(1.0, 1.0, 2, false)]
    [InlineData(1.001, 1.004, 2, false)]
    [InlineData(1.001, 1.009, 2, true)]
    [InlineData(0.5, 0.5000001, 3, false)]
    [InlineData(-1.005, -1.0049, 2, false)]
    [InlineData(10.0, 10.1, 0, false)]
    [InlineData(10.0, 10.6, 0, true)]
    public void EqualDouble_RoundsToPrecision(double expected, double actual, int precision, bool shouldFail) =>
        FreeSpace.TestKit.Assert.Equal(shouldFail, Fails(() => FreeSpace.TestKit.Assert.Equal(expected, actual, precision)));
    [Fact] public void EqualDouble_NaNEqualsNaN() => FreeSpace.TestKit.Assert.Equal(double.NaN, double.NaN, 3);
    [Fact] public void EqualDouble_NaNDiffersFromNumber() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Equal(double.NaN, 1.0, 3)));

    [Theory]
    [InlineData(null, false)]
    [InlineData("x", true)]
    [InlineData("", true)]
    [InlineData(0, true)]
    [InlineData(false, true)]
    public void Null_FailsForAnyNonNullValue(object? value, bool shouldFail) =>
        FreeSpace.TestKit.Assert.Equal(shouldFail, Fails(() => FreeSpace.TestKit.Assert.Null(value)));

    [Theory]
    [InlineData(null, true)]
    [InlineData("x", false)]
    [InlineData("", false)]
    [InlineData(0, false)]
    [InlineData(false, false)]
    public void NotNull_FailsOnlyForNull(object? value, bool shouldFail) =>
        FreeSpace.TestKit.Assert.Equal(shouldFail, Fails(() => FreeSpace.TestKit.Assert.NotNull(value)));

    [Fact] public void Same_AcceptsIdenticalReference() { object o = new(); FreeSpace.TestKit.Assert.Same(o, o); }
    [Fact] public void Same_RejectsEqualButDistinctObjects() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Same(new List<int>(), new List<int>())));
    [Fact] public void Same_NullWithNullPasses() => FreeSpace.TestKit.Assert.Same(null, null);
    [Fact] public void Same_NullWithObjectFails() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Same(null, new object())));
    [Fact] public void Same_InternedStringsAreTheSame() => FreeSpace.TestKit.Assert.Same("lit", "lit");

    [Fact] public void NotSame_AcceptsDistinctObjects() => FreeSpace.TestKit.Assert.NotSame(new object(), new object());
    [Fact] public void NotSame_RejectsIdenticalReference() { object o = new(); FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.NotSame(o, o))); }
    [Fact] public void NotSame_NullWithNullFails() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.NotSame(null, null)));
    [Fact] public void NotSame_NullWithObjectPasses() => FreeSpace.TestKit.Assert.NotSame(null, new object());
    [Fact] public void NotSame_EqualListsAreStillDistinct() => FreeSpace.TestKit.Assert.NotSame(new List<int> { 1 }, new List<int> { 1 });

    [Fact] public void Throws_ReturnsTheCapturedException() =>
        FreeSpace.TestKit.Assert.Equal("bad", FreeSpace.TestKit.Assert.Throws<InvalidOperationException>(() => throw new InvalidOperationException("bad")).Message);
    [Fact] public void Throws_FailsWhenNothingIsThrown() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Throws<Exception>(() => { })));
    [Fact] public void Throws_RequiresExactType() =>
        FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Throws<ArgumentException>(() => throw new ArgumentNullException("p"))));
    [Fact] public void Throws_RejectsDifferentType() =>
        FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Throws<ArgumentException>(() => throw new InvalidOperationException())));
    [Fact] public void Throws_NullActionIsRejected() =>
        FreeSpace.TestKit.Assert.Throws<ArgumentNullException>(() => FreeSpace.TestKit.Assert.Throws<Exception>(null!));
    [Fact] public void Throws_FailureMessageNamesExpectedType() =>
        FreeSpace.TestKit.Assert.Contains("FormatException", FailureMessage(() => FreeSpace.TestKit.Assert.Throws<FormatException>(() => { })));

    [Fact] public async Task ThrowsAsync_ReturnsTheCapturedException() =>
        FreeSpace.TestKit.Assert.Equal("x", (await FreeSpace.TestKit.Assert.ThrowsAsync<InvalidOperationException>(async () => { await Task.Yield(); throw new InvalidOperationException("x"); })).Message);
    [Fact] public async Task ThrowsAsync_FailsWhenTaskSucceeds() =>
        FreeSpace.TestKit.Assert.True(await FailsAsync(() => FreeSpace.TestKit.Assert.ThrowsAsync<Exception>(() => Task.CompletedTask)));
    [Fact] public async Task ThrowsAsync_CatchesSynchronousThrowInsideDelegate() =>
        await FreeSpace.TestKit.Assert.ThrowsAsync<ArgumentException>(() => throw new ArgumentException("sync"));
    [Fact] public async Task ThrowsAsync_RejectsWrongExceptionType() =>
        FreeSpace.TestKit.Assert.True(await FailsAsync(() => FreeSpace.TestKit.Assert.ThrowsAsync<ArgumentException>(() => Task.FromException(new InvalidOperationException()))));
    [Fact] public async Task ThrowsAsync_RequiresExactType() =>
        FreeSpace.TestKit.Assert.True(await FailsAsync(() => FreeSpace.TestKit.Assert.ThrowsAsync<ArgumentException>(() => Task.FromException(new ArgumentNullException("p")))));

    [Theory]
    [InlineData("hello world", "world", false)]
    [InlineData("hello world", "World", true)]
    [InlineData("hello", "", false)]
    [InlineData("", "x", true)]
    [InlineData(null, "x", true)]
    [InlineData("abc", "abcd", true)]
    public void ContainsString_IsOrdinalSubstringSearch(string? actual, string expected, bool shouldFail) =>
        FreeSpace.TestKit.Assert.Equal(shouldFail, Fails(() => FreeSpace.TestKit.Assert.Contains(expected, actual)));

    [Theory]
    [InlineData("hello world", "world", true)]
    [InlineData("hello world", "World", false)]
    [InlineData("hello", "", true)]
    [InlineData("", "x", false)]
    [InlineData(null, "x", false)]
    [InlineData("abc", "abcd", false)]
    public void DoesNotContainString_FailsOnlyWhenTheOrdinalSubstringIsPresent(string? actual, string unexpected, bool shouldFail) =>
        FreeSpace.TestKit.Assert.Equal(shouldFail, Fails(() => FreeSpace.TestKit.Assert.DoesNotContain(unexpected, actual)));

    [Fact] public void ContainsItem_FindsExistingItem() => FreeSpace.TestKit.Assert.Contains(2, new[] { 1, 2, 3 });
    [Fact] public void ContainsItem_FailsForMissingItem() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Contains(9, new[] { 1, 2, 3 })));
    [Fact] public void ContainsItem_FailsOnEmptyCollection() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Contains(1, Array.Empty<int>())));
    [Fact] public void ContainsItem_FindsNullElement() => FreeSpace.TestKit.Assert.Contains<string?>(null, new string?[] { "a", null });
    [Fact] public void ContainsItem_NullCollectionThrows() => FreeSpace.TestKit.Assert.Throws<ArgumentNullException>(() => FreeSpace.TestKit.Assert.Contains(1, (IEnumerable<int>)null!));

    [Fact] public void DoesNotContain_PassesWhenAbsent() => FreeSpace.TestKit.Assert.DoesNotContain(9, new[] { 1, 2 });
    [Fact] public void DoesNotContain_FailsWhenPresent() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.DoesNotContain(1, new[] { 1, 2 })));
    [Fact] public void DoesNotContain_PassesOnEmptyCollection() => FreeSpace.TestKit.Assert.DoesNotContain(1, Array.Empty<int>());
    [Fact] public void DoesNotContain_FailsForNullElement() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.DoesNotContain<string?>(null, new string?[] { null })));
    [Fact] public void DoesNotContain_NullCollectionThrows() => FreeSpace.TestKit.Assert.Throws<ArgumentNullException>(() => FreeSpace.TestKit.Assert.DoesNotContain(1, (IEnumerable<int>)null!));

    [Fact] public void Empty_AcceptsEmptyArray() => FreeSpace.TestKit.Assert.Empty(Array.Empty<int>());
    [Fact] public void Empty_AcceptsEmptyString() => FreeSpace.TestKit.Assert.Empty(string.Empty);
    [Fact] public void Empty_RejectsOneElement() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Empty(new[] { 1 })));
    [Fact] public void Empty_RejectsNonEmptyString() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Empty("a")));
    [Fact] public void Empty_NullThrows() => FreeSpace.TestKit.Assert.Throws<ArgumentNullException>(() => FreeSpace.TestKit.Assert.Empty(null!));

    [Fact] public void NotEmpty_AcceptsOneElement() => FreeSpace.TestKit.Assert.NotEmpty(new[] { 1 });
    [Fact] public void NotEmpty_RejectsEmptyList() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.NotEmpty(new List<int>())));
    [Fact] public void NotEmpty_AcceptsNonEmptyString() => FreeSpace.TestKit.Assert.NotEmpty("a");
    [Fact] public void NotEmpty_RejectsEmptyString() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.NotEmpty(string.Empty)));
    [Fact] public void NotEmpty_NullThrows() => FreeSpace.TestKit.Assert.Throws<ArgumentNullException>(() => FreeSpace.TestKit.Assert.NotEmpty(null!));

    [Fact] public void Single_ReturnsTheOnlyElement() => FreeSpace.TestKit.Assert.Equal(7, FreeSpace.TestKit.Assert.Single(new[] { 7 }));
    [Fact] public void Single_FailsOnEmpty() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Single(Array.Empty<int>())));
    [Fact] public void Single_FailsOnTwoElements() => FreeSpace.TestKit.Assert.True(Fails(() => FreeSpace.TestKit.Assert.Single(new[] { 1, 2 })));
    [Fact] public void Single_FailureMessageReportsCount() => FreeSpace.TestKit.Assert.Contains("found 3", FailureMessage(() => FreeSpace.TestKit.Assert.Single(new[] { 1, 2, 3 })));
    [Fact] public void Single_NullThrows() => FreeSpace.TestKit.Assert.Throws<ArgumentNullException>(() => FreeSpace.TestKit.Assert.Single<int>(null!));

    [Theory]
    [InlineData(5, 1, 10, false)]
    [InlineData(1, 1, 10, false)]
    [InlineData(10, 1, 10, false)]
    [InlineData(0, 1, 10, true)]
    [InlineData(11, 1, 10, true)]
    [InlineData(5, 5, 5, false)]
    [InlineData(6, 5, 5, true)]
    public void InRange_IsInclusiveOnBothEnds(int actual, int low, int high, bool shouldFail) =>
        FreeSpace.TestKit.Assert.Equal(shouldFail, Fails(() => FreeSpace.TestKit.Assert.InRange(actual, low, high)));

    [Fact] public void All_PassesWhenEveryElementPasses() => FreeSpace.TestKit.Assert.All(new[] { 2, 4 }, element => FreeSpace.TestKit.Assert.True(element % 2 == 0));
    [Fact] public void All_ReportsIndexOfFirstFailure() =>
        FreeSpace.TestKit.Assert.Contains("index 1", FailureMessage(() => FreeSpace.TestKit.Assert.All(new[] { 2, 3, 4 }, element => FreeSpace.TestKit.Assert.True(element % 2 == 0))));
    [Fact] public void All_PassesOnEmptyCollection() => FreeSpace.TestKit.Assert.All(Array.Empty<int>(), _ => FreeSpace.TestKit.Assert.Fail("never"));
    [Fact] public void All_NonAssertionExceptionsPropagate() =>
        FreeSpace.TestKit.Assert.Throws<InvalidOperationException>(() => FreeSpace.TestKit.Assert.All(new[] { 1 }, _ => throw new InvalidOperationException()));
    [Fact] public void All_NullArgumentsThrow() =>
        FreeSpace.TestKit.Assert.Throws<ArgumentNullException>(() => FreeSpace.TestKit.Assert.All<int>(null!, _ => { }));

    private static async Task<bool> FailsAsync(Func<Task> assertion)
    {
        try { await assertion(); return false; }
        catch (AssertionException) { return true; }
    }
}
