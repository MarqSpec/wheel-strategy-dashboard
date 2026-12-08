using System.Text.Json;
using System.Text.Json.Serialization;

namespace MarqSpec.WheelStrategyDashboard.Api;

/// <summary>
/// Every timestamp the API writes is ISO 8601 in UTC, ending in <c>Z</c> (<c>2026-12-08T15:15:00Z</c>), on every
/// route and for every nullable timestamp; reading still takes any offset.
/// </summary>
public static class UtcTimestamps
{
    /// <summary>
    /// Adds <see cref="UtcDateTimeOffsetConverter"/> to the HTTP JSON options once. The routes' source-generated
    /// contexts honour a converter on the options, so it reaches every route's contracts.
    /// </summary>
    public static IServiceCollection AddUtcTimestamps(this IServiceCollection services) =>
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new UtcDateTimeOffsetConverter()));
}

/// <summary>
/// Writes a <see cref="DateTimeOffset"/> converted to UTC, ending in <c>Z</c>: the fraction of a second only when it
/// is not zero, trailing zeros trimmed, up to seven digits. Reads any ISO 8601 offset unchanged.
/// </summary>
public sealed class UtcDateTimeOffsetConverter : JsonConverter<DateTimeOffset>
{
    /// <inheritdoc />
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetDateTimeOffset();

    /// <inheritdoc />
    /// <remarks>
    /// A UTC <see cref="DateTime"/> is written by the framework's own ISO 8601 writer, which ends it in <c>Z</c> and
    /// trims the fraction as the default <see cref="DateTimeOffset"/> writing did.
    /// </remarks>
    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.UtcDateTime);
}
