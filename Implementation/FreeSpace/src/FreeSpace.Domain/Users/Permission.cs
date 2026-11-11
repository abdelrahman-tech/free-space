using System.Text.RegularExpressions;
using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Users;

/// <summary>A fine-grained capability that can be granted to many users (aggregation, 0..* to 0..*).</summary>
public sealed partial class Permission : IEquatable<Permission>
{
    private const int MaximumCodeLength = 50;
    private const int MaximumDescriptionLength = 255;

    public Permission(string code, string? description = null)
    {
        Code = Guard.Matches(
            Guard.RequiredText(code, nameof(code), MaximumCodeLength),
            CodePattern(), nameof(code), "must be upper-case letters, digits or underscores and start with a letter");
        Description = Guard.OptionalText(description, nameof(description), MaximumDescriptionLength);
    }

    /// <summary>Unique, case-sensitive identifier such as <c>CHECK_IN</c>.</summary>
    public string Code { get; }

    public string? Description { get; }

    /// <summary>Two permissions are equal when their codes are equal (the description is informational).</summary>
    public bool Equals(Permission? other) => other is not null && string.Equals(Code, other.Code, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as Permission);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Code);

    public override string ToString() => Code;

    [GeneratedRegex("^[A-Z][A-Z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
