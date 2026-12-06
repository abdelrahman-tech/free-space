using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FreeSpace.Web.Api;

/// <summary>One JSON dialect for the whole API: camelCase names, string enums (integers are rejected), "HH:mm" times.</summary>
public static class ApiJson
{
    public static void Configure(JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
        options.NumberHandling = JsonNumberHandling.Strict;
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new MinutePrecisionTimeOnlyConverter());
    }

    public static JsonSerializerOptions CreateOptions()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
        Configure(options);
        return options;
    }
}

/// <summary>Reads "HH:mm" or "HH:mm:ss"; writes "HH:mm" when the seconds are zero (timetables are in whole minutes).</summary>
public sealed class MinutePrecisionTimeOnlyConverter : JsonConverter<TimeOnly>
{
    private static readonly string[] AcceptedFormats = ["HH':'mm", "HH':'mm':'ss"];

    public override TimeOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException("A time must be a string such as \"08:30\".");
        string? text = reader.GetString();
        if (text is null || !TimeOnly.TryParseExact(text, AcceptedFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly value))
            throw new JsonException("A time must look like \"08:30\" or \"08:30:00\".");
        return value;
    }

    public override void Write(Utf8JsonWriter writer, TimeOnly value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString(value.Second == 0 && value.Millisecond == 0 ? "HH':'mm" : "HH':'mm':'ss", CultureInfo.InvariantCulture));
}
