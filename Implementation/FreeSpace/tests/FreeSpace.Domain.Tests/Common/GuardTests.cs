using System.Text.RegularExpressions;
using FreeSpace.Domain.Common;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

public sealed class GuardTests
{
    // ---- RequiredText ----------------------------------------------------------------------------------------------
    [Fact]
    public void RequiredText_TrimsSurroundingWhitespace() => Assert.Equal("Alice", Guard.RequiredText("  Alice \t", "name", 10));

    [Fact]
    public void RequiredText_AcceptsExactMaximumLengthAfterTrimming()
        => Assert.Equal(150, Guard.RequiredText("  " + TestData.Repeat('x', 150) + "  ", "name", 150).Length);

    [Fact]
    public void RequiredText_RejectsOneCharacterOverMaximum()
        => Assert.Equal("name", TestData.ValidationParameter(() => Guard.RequiredText(TestData.Repeat('x', 151), "name", 150)));

    [Fact]
    public void RequiredText_RejectsNullAndNamesTheParameter()
        => Assert.Equal("title", TestData.ValidationParameter(() => Guard.RequiredText(null, "title", 10)));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("  ")]
    public void RequiredText_RejectsBlankText(string blank)
        => Assert.Equal("name", TestData.ValidationParameter(() => Guard.RequiredText(blank, "name", 10)));

    [Fact]
    public void RequiredText_RejectsTextMadeOnlyOfInvisibleFormatCharacters()
        => Assert.Equal("name", TestData.ValidationParameter(() => Guard.RequiredText("​﻿‍", "name", 10)));

    [Theory]
    [InlineData("a\u0000b")]
    [InlineData("line1\nline2")]
    public void RequiredText_RejectsControlCharacters(string text)
        => Assert.Equal("name", TestData.ValidationParameter(() => Guard.RequiredText(text, "name", 50)));

    // ---- OptionalText ----------------------------------------------------------------------------------------------
    [Fact] public void OptionalText_ReturnsNullForNull() => Assert.Null(Guard.OptionalText(null, "note", 10));
    [Fact] public void OptionalText_ReturnsNullForEmpty() => Assert.Null(Guard.OptionalText("", "note", 10));
    [Fact] public void OptionalText_ReturnsNullForWhitespaceOnly() => Assert.Null(Guard.OptionalText(" \t ", "note", 10));
    [Fact] public void OptionalText_ReturnsNullForInvisibleCharactersOnly() => Assert.Null(Guard.OptionalText("​﻿", "note", 10));
    [Fact] public void OptionalText_TrimsValue() => Assert.Equal("hi", Guard.OptionalText("  hi  ", "note", 10));
    [Fact] public void OptionalText_AcceptsExactMaximum() => Assert.Equal(10, Guard.OptionalText(TestData.Repeat('z', 10), "note", 10)!.Length);

    [Fact]
    public void OptionalText_RejectsOverMaximum()
        => Assert.Equal("note", TestData.ValidationParameter(() => Guard.OptionalText(TestData.Repeat('z', 11), "note", 10)));

    [Fact]
    public void OptionalText_RejectsControlCharacters()
        => Assert.Equal("note", TestData.ValidationParameter(() => Guard.OptionalText("a\tb", "note", 10)));

    // ---- NotEmpty --------------------------------------------------------------------------------------------------
    [Fact]
    public void NotEmpty_RejectsDefaultGuid() => Assert.Equal("id", TestData.ValidationParameter(() => Guard.NotEmpty(Guid.Empty, "id")));

    [Fact]
    public void NotEmpty_ReturnsTheSameGuid()
    {
        Guid value = Guid.NewGuid();
        Assert.Equal(value, Guard.NotEmpty(value, "id"));
    }

    [Fact] public void NotEmpty_AcceptsVersion7Guid() => Guard.NotEmpty(Guid.CreateVersion7(), "id");
    [Fact] public void NotEmpty_AcceptsAllBitsSetGuid() => Assert.Equal(Guid.AllBitsSet, Guard.NotEmpty(Guid.AllBitsSet, "id"));
    [Fact] public void NotEmpty_MessageMentionsTheParameter() => Assert.Contains("roomId", Assert.Throws<DomainValidationException>(() => Guard.NotEmpty(Guid.Empty, "roomId")).Message);

    // ---- InRange ---------------------------------------------------------------------------------------------------
    [Fact] public void InRange_AcceptsLowerBound() => Assert.Equal(1, Guard.InRange(1, 1, 5, "n"));
    [Fact] public void InRange_AcceptsUpperBound() => Assert.Equal(5, Guard.InRange(5, 1, 5, "n"));
    [Fact] public void InRange_RejectsJustBelowLowerBound() => Assert.Equal("n", TestData.ValidationParameter(() => Guard.InRange(0, 1, 5, "n")));
    [Fact] public void InRange_RejectsJustAboveUpperBound() => Assert.Equal("n", TestData.ValidationParameter(() => Guard.InRange(6, 1, 5, "n")));
    [Fact] public void InRange_AcceptsSinglePointRange() => Assert.Equal(7, Guard.InRange(7, 7, 7, "n"));
    [Fact] public void InRange_AcceptsIntMaxValueWhenItIsTheBound() => Assert.Equal(int.MaxValue, Guard.InRange(int.MaxValue, 1, int.MaxValue, "n"));
    [Fact] public void InRange_RejectsIntMinValue() => Assert.Equal("n", TestData.ValidationParameter(() => Guard.InRange(int.MinValue, 0, 10, "n")));
    [Fact] public void InRange_MessageStatesBothBounds()
    {
        string message = Assert.Throws<DomainValidationException>(() => Guard.InRange(99, 1, 5, "n")).Message;
        Assert.True(message.Contains('1') && message.Contains('5'), message);
    }

    // ---- NotNull ---------------------------------------------------------------------------------------------------
    [Fact] public void NotNull_RejectsNull() => Assert.Equal("session", TestData.ValidationParameter(() => Guard.NotNull<object>(null, "session")));

    [Fact]
    public void NotNull_ReturnsTheSameInstance()
    {
        object value = new();
        Assert.Same(value, Guard.NotNull(value, "value"));
    }

    [Fact] public void NotNull_AcceptsEmptyString() => Assert.Equal("", Guard.NotNull("", "text"));
    [Fact] public void NotNull_AcceptsEmptyCollection() => Assert.Empty(Guard.NotNull(new List<int>(), "items"));
    [Fact] public void NotNull_MessageMentionsTheParameter() => Assert.Contains("device", Assert.Throws<DomainValidationException>(() => Guard.NotNull<string>(null, "device")).Message);

    // ---- Matches ---------------------------------------------------------------------------------------------------
    private static readonly Regex LowerLetters = new("^[a-z]+$", RegexOptions.CultureInvariant);

    [Fact] public void Matches_ReturnsTheValueWhenItMatches() => Assert.Equal("abc", Guard.Matches("abc", LowerLetters, "code", "must be lower-case letters"));

    [Fact]
    public void Matches_RejectsNonMatchingValue()
        => Assert.Equal("code", TestData.ValidationParameter(() => Guard.Matches("ABC", LowerLetters, "code", "must be lower-case letters")));

    [Fact]
    public void Matches_MessageContainsParameterAndExpectation()
    {
        string message = Assert.Throws<DomainValidationException>(() => Guard.Matches("1", LowerLetters, "code", "must be lower-case letters")).Message;
        Assert.Contains("code must be lower-case letters", message);
    }

    [Fact]
    public void Matches_RejectsNullPattern()
        => Assert.Throws<ArgumentNullException>(() => Guard.Matches("abc", null!, "code", "x"));

    [Fact]
    public void Matches_RejectsNullValue()
        => Assert.Throws<ArgumentNullException>(() => Guard.Matches(null!, LowerLetters, "code", "x"));

    [Fact]
    public void Matches_RejectsTrailingNewlineThatDollarAnchorWouldAccept()
        => Assert.Equal("code", TestData.ValidationParameter(() => Guard.Matches("abc\n", LowerLetters, "code", "must be lower-case letters")));

    [Fact]
    public void Matches_AcceptsEmptyValueWhenPatternAllowsIt()
        => Assert.Equal("", Guard.Matches("", new Regex("^[a-z]*$", RegexOptions.CultureInvariant), "code", "x"));
}
