using System.Collections;
using System.Globalization;

namespace FreeSpace.TestKit;

/// <summary>Minimal assertion library with xUnit-compatible method names.</summary>
public static class Assert
{
    public static void True(bool condition, string? message = null)
    {
        if (!condition) throw new AssertionException(message ?? "Expected: True, Actual: False");
    }

    public static void False(bool condition, string? message = null)
    {
        if (condition) throw new AssertionException(message ?? "Expected: False, Actual: True");
    }

    public static void Fail(string message) => throw new AssertionException(message);

    public static void Equal<T>(T expected, T actual)
    {
        if (!AreEqual(expected, actual))
            throw new AssertionException($"Values differ.{Environment.NewLine}Expected: {Format(expected)}{Environment.NewLine}Actual:   {Format(actual)}");
    }

    /// <summary>Compares floating point values rounded to <paramref name="precision"/> decimals.</summary>
    public static void Equal(double expected, double actual, int precision)
    {
        if (double.IsNaN(expected) || double.IsNaN(actual))
        {
            if (double.IsNaN(expected) && double.IsNaN(actual)) return;
        }
        else if (Math.Round(expected, precision, MidpointRounding.AwayFromZero) == Math.Round(actual, precision, MidpointRounding.AwayFromZero))
        {
            return;
        }
        throw new AssertionException($"Values differ (precision {precision}).{Environment.NewLine}Expected: {Format(expected)}{Environment.NewLine}Actual:   {Format(actual)}");
    }

    public static void NotEqual<T>(T unexpected, T actual)
    {
        if (AreEqual(unexpected, actual))
            throw new AssertionException($"Values should differ but both are: {Format(actual)}");
    }

    public static void Null(object? value)
    {
        if (value is not null) throw new AssertionException($"Expected: null, Actual: {Format(value)}");
    }

    public static void NotNull([System.Diagnostics.CodeAnalysis.NotNull] object? value)
    {
        if (value is null) throw new AssertionException("Expected: not null, Actual: null");
    }

    public static void Same(object? expected, object? actual)
    {
        if (!ReferenceEquals(expected, actual)) throw new AssertionException("Expected the same instance.");
    }

    public static void NotSame(object? unexpected, object? actual)
    {
        if (ReferenceEquals(unexpected, actual)) throw new AssertionException("Expected different instances.");
    }

    /// <summary>Asserts that <paramref name="action"/> throws exactly <typeparamref name="TException"/>.</summary>
    public static TException Throws<TException>(Action action) where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(action);
        try { action(); }
        catch (Exception ex) { return Check<TException>(ex); }
        throw new AssertionException($"Expected {typeof(TException).Name} but nothing was thrown.");
    }

    public static async Task<TException> ThrowsAsync<TException>(Func<Task> action) where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(action);
        try { await action().ConfigureAwait(false); }
        catch (Exception ex) { return Check<TException>(ex); }
        throw new AssertionException($"Expected {typeof(TException).Name} but nothing was thrown.");
    }

    public static void Contains(string expectedSubstring, string? actual)
    {
        if (actual is null || !actual.Contains(expectedSubstring, StringComparison.Ordinal))
            throw new AssertionException($"Substring not found.{Environment.NewLine}Substring: {Format(expectedSubstring)}{Environment.NewLine}String:    {Format(actual)}");
    }

    public static void DoesNotContain(string unexpectedSubstring, string? actual)
    {
        if (actual is not null && actual.Contains(unexpectedSubstring, StringComparison.Ordinal))
            throw new AssertionException($"Substring should not be present.{Environment.NewLine}Substring: {Format(unexpectedSubstring)}{Environment.NewLine}String:    {Format(actual)}");
    }

    public static void Contains<T>(T expected, IEnumerable<T> collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        foreach (T item in collection)
            if (AreEqual(expected, item)) return;
        throw new AssertionException($"Item not found: {Format(expected)}");
    }

    public static void DoesNotContain<T>(T unexpected, IEnumerable<T> collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        foreach (T item in collection)
            if (AreEqual(unexpected, item)) throw new AssertionException($"Item should not be present: {Format(unexpected)}");
    }

    public static void Empty(IEnumerable collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        if (collection.GetEnumerator().MoveNext()) throw new AssertionException("Expected an empty collection.");
    }

    public static void NotEmpty(IEnumerable collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        if (!collection.GetEnumerator().MoveNext()) throw new AssertionException("Expected a non-empty collection.");
    }

    public static T Single<T>(IEnumerable<T> collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        T[] items = collection.ToArray();
        if (items.Length != 1) throw new AssertionException($"Expected exactly one element, found {items.Length}.");
        return items[0];
    }

    public static void InRange<T>(T actual, T low, T high) where T : IComparable<T>
    {
        if (actual.CompareTo(low) < 0 || actual.CompareTo(high) > 0)
            throw new AssertionException($"Value {Format(actual)} not in range [{Format(low)}, {Format(high)}].");
    }

    public static void All<T>(IEnumerable<T> collection, Action<T> check)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(check);
        int index = 0;
        foreach (T item in collection)
        {
            try { check(item); }
            catch (AssertionException ex) { throw new AssertionException($"Element at index {index} failed: {ex.Message}"); }
            index++;
        }
    }

    private static TException Check<TException>(Exception ex) where TException : Exception
    {
        if (ex.GetType() == typeof(TException)) return (TException)ex;
        if (ex is AssertionException) throw ex;
        throw new AssertionException($"Expected {typeof(TException).Name} but got {ex.GetType().Name}: {ex.Message}");
    }

    private static bool AreEqual<T>(T expected, T actual)
    {
        if (expected is null || actual is null) return expected is null && actual is null;
        if (expected is string || actual is string) return Equals(expected, actual);
        if (expected is IEnumerable left && actual is IEnumerable right) return SequenceEqual(left, right);
        return EqualityComparer<T>.Default.Equals(expected, actual);
    }

    private static bool SequenceEqual(IEnumerable left, IEnumerable right)
    {
        IEnumerator l = left.GetEnumerator();
        IEnumerator r = right.GetEnumerator();
        while (true)
        {
            bool hasL = l.MoveNext();
            bool hasR = r.MoveNext();
            if (hasL != hasR) return false;
            if (!hasL) return true;
            if (!AreEqual<object?>(l.Current, r.Current)) return false;
        }
    }

    internal static string Format(object? value) => value switch
    {
        null => "null",
        string text => "\"" + text + "\"",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable sequence => "[" + string.Join(", ", sequence.Cast<object?>().Select(Format)) + "]",
        _ => value.ToString() ?? "(null string)",
    };
}
