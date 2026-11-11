using System.Globalization;
using System.Text.RegularExpressions;

namespace FreeSpace.Domain.Common;

/// <summary>Reusable argument checks that throw <see cref="DomainValidationException"/>.</summary>
public static class Guard
{
    /// <summary>
    /// Requires visible text of at most <paramref name="maximumLength"/> characters (after trimming) without control characters;
    /// returns it trimmed. Text made only of whitespace or invisible format characters (zero-width space, BOM, ...) counts as blank.
    /// </summary>
    public static string RequiredText(string? value, string parameterName, int maximumLength)
    {
        if (IsBlank(value))
            throw new DomainValidationException(parameterName, $"{parameterName} is required.");
        return ValidateTrimmed(value!.Trim(), parameterName, maximumLength);
    }

    /// <summary>Allows missing/blank text (returned as null); otherwise applies the same rules as <see cref="RequiredText"/>.</summary>
    public static string? OptionalText(string? value, string parameterName, int maximumLength)
        => IsBlank(value) ? null : ValidateTrimmed(value!.Trim(), parameterName, maximumLength);

    public static Guid NotEmpty(Guid value, string parameterName)
    {
        if (value == Guid.Empty)
            throw new DomainValidationException(parameterName, $"{parameterName} must not be an empty identifier.");
        return value;
    }

    /// <summary>Requires <paramref name="minimum"/> &lt;= value &lt;= <paramref name="maximum"/> (inclusive).</summary>
    public static int InRange(int value, int minimum, int maximum, string parameterName)
    {
        if (value < minimum || value > maximum)
            throw new DomainValidationException(parameterName, $"{parameterName} must be between {minimum} and {maximum}.");
        return value;
    }

    public static T NotNull<T>(T? value, string parameterName) where T : class
        => value ?? throw new DomainValidationException(parameterName, $"{parameterName} is required.");

    /// <summary>
    /// Requires the whole value to match <paramref name="pattern"/>. Unlike <see cref="Regex.IsMatch(string)"/> this rejects a
    /// trailing newline that a <c>$</c> anchor would otherwise let through.
    /// </summary>
    public static string Matches(string value, Regex pattern, string parameterName, string expectation)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(pattern);
        Match match = pattern.Match(value);
        if (!match.Success || match.Index != 0 || match.Length != value.Length)
            throw new DomainValidationException(parameterName, $"{parameterName} {expectation}.");
        return value;
    }

    private static bool IsBlank(string? value)
        => value is null || value.All(character => char.IsWhiteSpace(character)
                                                   || CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.Format);

    private static string ValidateTrimmed(string trimmed, string parameterName, int maximumLength)
    {
        if (trimmed.Any(char.IsControl))
            throw new DomainValidationException(parameterName, $"{parameterName} must not contain control characters.");
        if (trimmed.Length > maximumLength)
            throw new DomainValidationException(parameterName, $"{parameterName} must be at most {maximumLength} characters.");
        return trimmed;
    }
}
