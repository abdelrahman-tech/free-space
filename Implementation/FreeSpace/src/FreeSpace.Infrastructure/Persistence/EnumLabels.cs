using System.Text;

namespace FreeSpace.Infrastructure.Persistence;

/// <summary>
/// Maps C# enum members to the labels of the PostgreSQL enum types (<c>LectureHall</c> ⇄ <c>LECTURE_HALL</c>).
/// Reading an unknown label throws instead of defaulting, because it means the database and the code have drifted apart.
/// </summary>
internal static class EnumLabels
{
    public static string ToLabel<TEnum>(TEnum value) where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value), value, $"{value} is not a defined {typeof(TEnum).Name} member.");
        return ToScreamingSnakeCase(value.ToString());
    }

    public static TEnum Parse<TEnum>(string label) where TEnum : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(label);
        foreach (TEnum candidate in Enum.GetValues<TEnum>())
        {
            if (string.Equals(ToScreamingSnakeCase(candidate.ToString()), label, StringComparison.Ordinal)) return candidate;
        }
        throw new InvalidDataException($"The database holds '{label}', which is not a known {typeof(TEnum).Name} label.");
    }

    public static string ToScreamingSnakeCase(string pascalCase)
    {
        StringBuilder builder = new(pascalCase.Length + 4);
        for (int index = 0; index < pascalCase.Length; index++)
        {
            char current = pascalCase[index];
            if (index > 0 && char.IsUpper(current) && (char.IsLower(pascalCase[index - 1]) || (index + 1 < pascalCase.Length && char.IsLower(pascalCase[index + 1]) && char.IsUpper(pascalCase[index - 1]))))
                builder.Append('_');
            builder.Append(char.ToUpperInvariant(current));
        }
        return builder.ToString();
    }
}
