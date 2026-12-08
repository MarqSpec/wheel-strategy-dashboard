using System.Text.Json;
using System.Text.Json.Serialization;

namespace MarqSpec.WheelStrategyDashboard.Core.Scanning;

/// <summary>A filter document read: the filter, or every field it was refused on with why.</summary>
/// <param name="Filter">The filter; null when the document was refused.</param>
/// <param name="Errors">The refusals, keyed by the document's camelCase field (<c>entry.minDelta</c>), or <c>body</c>.</param>
public sealed record ScanFilterParse(ScanFilter? Filter, IReadOnlyDictionary<string, string[]> Errors);

// reference: REQUIREMENTS.md FR-6 (D-7);
/// <summary>
/// Reads and writes the <see cref="ScanFilter"/> document. It refuses whatever <see cref="Schema"/> refuses: an
/// unknown or repeated field, a missing required one, a value of the wrong type or out of range, and any version
/// but <see cref="ScanFilter.CurrentVersion"/>. The dashboard validates against the same schema (FR-6).
/// </summary>
public static class ScanFilterDocument
{
    private const string Body = "body";
    private const string LoneSurrogate = "The body holds a lone surrogate (\\uD800 to \\uDFFF with no pair), which is not text.";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowDuplicateProperties = false,
    };

    private static readonly string[] Required = ["version", "cash"];
    private static readonly HashSet<string> RootFields = [.. Fields<ScanFilter>()];
    private static readonly HashSet<string> EntryFields = [.. Fields<EntryOverrides>()];

    private static readonly Lazy<string> LoadedSchema = new(() =>
    {
        using var stream = typeof(ScanFilterDocument).Assembly.GetManifestResourceStream(SchemaResource)
            ?? throw new InvalidOperationException("The ScanFilter schema is not embedded in the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <summary>The manifest name of the embedded schema.</summary>
    public const string SchemaResource = "MarqSpec.WheelStrategyDashboard.Core.Scanning.scan-filter.v1.schema.json";

    /// <summary>The document's JSON Schema (draft 2020-12), as checked in beside this file.</summary>
    public static string Schema => LoadedSchema.Value;

    /// <summary>
    /// Reads a document, refusing it on every field that breaks the schema, and under <c>body</c> when it is not JSON
    /// or holds a lone surrogate, which is not text. One leading byte-order mark is ignored (D-25). It never throws on
    /// its input.
    /// </summary>
    public static ScanFilterParse Parse(string? json)
    {
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        // One leading byte-order mark is not part of the document (RFC 8259 §8.1 lets a reader ignore it), so a
        // filter read from a file saved with one reads the same here as over HTTP. A second one is not ignored (D-25).
        if (json is not null && json.StartsWith('\uFEFF'))
        {
            json = json[1..];
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            return Refused(Body, "The body must be a ScanFilter JSON document.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return Refused(Body, "The body is not valid JSON.");
        }
        catch (ArgumentException)
        {
            // A lone surrogate in the text itself cannot be transcoded to UTF-8.
            return Refused(Body, LoneSurrogate);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Refused(Body, "The body must be a JSON object.");
            }

            try
            {
                CheckShape(document.RootElement, RootFields, prefix: "", errors);
                foreach (var name in Required.Where(n => !document.RootElement.TryGetProperty(n, out _)))
                {
                    Add(errors, name, "This field is required.");
                }

                if (document.RootElement.TryGetProperty("entry", out var entry) && entry.ValueKind == JsonValueKind.Object)
                {
                    CheckShape(entry, EntryFields, prefix: "entry.", errors);
                }
            }
            catch (InvalidOperationException)
            {
                // A field name escaping a lone surrogate (\uD800) parses, but it is not text, so it cannot be read
                // to name the field. 
                return Refused(Body, LoneSurrogate);
            }
        }

        if (errors.Count > 0)
        {
            return Done(null, errors);
        }

        ScanFilter filter;
        try
        {
            filter = JsonSerializer.Deserialize<ScanFilter>(json, Options)
                ?? throw new JsonException("The document is null.");
        }
        catch (JsonException ex)
        {
            return Refused(Field(ex.Path), "This value is not of the type the schema gives it.");
        }

        CheckValues(filter, errors);
        return errors.Count > 0 ? Done(null, errors) : Done(filter, errors);
    }

    /// <summary>The document as JSON, camelCase, leaving out every field that is null.</summary>
    public static string Serialize(ScanFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return JsonSerializer.Serialize(filter, Options);
    }

    private static void CheckShape(JsonElement element, HashSet<string> allowed, string prefix,
        Dictionary<string, List<string>> errors)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name))
            {
                Add(errors, prefix + property.Name, "This field is not part of a ScanFilter document.");
            }
            else if (!seen.Add(property.Name))
            {
                Add(errors, prefix + property.Name, "This field appears more than once.");
            }
        }
    }

    private static void CheckValues(ScanFilter filter, Dictionary<string, List<string>> errors)
    {
        if (filter.Version != ScanFilter.CurrentVersion)
        {
            Add(errors, "version", $"Only version {ScanFilter.CurrentVersion} is read.");
        }

        if (filter.Cash <= 0m)
        {
            Add(errors, "cash", "The cash must be more than 0.");
        }

        if (filter.MinSharePrice < 0m)
        {
            Add(errors, "minSharePrice", "The minimum share price cannot be negative.");
        }

        if (filter.MaxSharePrice <= 0m)
        {
            Add(errors, "maxSharePrice", "The maximum share price must be more than 0.");
        }
        else if (filter.MinSharePrice > filter.MaxSharePrice)
        {
            Add(errors, "maxSharePrice", "The maximum share price cannot be below the minimum.");
        }

        if (filter.RuleSetId <= 0)
        {
            Add(errors, "ruleSetId", "A rule set id is 1 or more.");
        }

        if (filter.Entry is { } entry)
        {
            CheckEntry(entry, errors);
        }
    }

    private static void CheckEntry(EntryOverrides entry, Dictionary<string, List<string>> errors)
    {
        if (entry.MinDaysToExpiry < 0)
        {
            Add(errors, "entry.minDaysToExpiry", "The minimum days to expiry cannot be negative.");
        }

        if (entry.MaxDaysToExpiry < 0)
        {
            Add(errors, "entry.maxDaysToExpiry", "The maximum days to expiry cannot be negative.");
        }
        else if (entry.MinDaysToExpiry > entry.MaxDaysToExpiry)
        {
            Add(errors, "entry.maxDaysToExpiry", "The maximum days to expiry cannot be below the minimum.");
        }

        if (entry.MinDelta is { } minDelta && (minDelta <= 0m || minDelta > 1m))
        {
            Add(errors, "entry.minDelta", "A delta lies above 0 and at most 1.");
        }

        if (entry.MaxDelta is { } maxDelta && (maxDelta <= 0m || maxDelta > 1m))
        {
            Add(errors, "entry.maxDelta", "A delta lies above 0 and at most 1.");
        }
        else if (entry.MinDelta > entry.MaxDelta)
        {
            Add(errors, "entry.maxDelta", "The maximum delta cannot be below the minimum.");
        }

        if (entry.MinOpenInterest < 0)
        {
            Add(errors, "entry.minOpenInterest", "The minimum open interest cannot be negative.");
        }

        if (entry.MaxSpreadPercent < 0m)
        {
            Add(errors, "entry.maxSpreadPercent", "The maximum spread cannot be negative.");
        }
    }

    // "$.entry.minDelta" → "entry.minDelta"; the root itself is the body.
    private static string Field(string? path) =>
        path is null || path == "$" ? Body : path.StartsWith("$.", StringComparison.Ordinal) ? path[2..] : Body;

    private static IEnumerable<string> Fields<T>() =>
        typeof(T).GetProperties().Where(p => p.CanWrite).Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name));

    private static void Add(Dictionary<string, List<string>> errors, string field, string message)
    {
        if (!errors.TryGetValue(field, out var messages))
        {
            errors[field] = messages = [];
        }

        messages.Add(message);
    }

    private static ScanFilterParse Refused(string field, string message) =>
        new(null, new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });

    private static ScanFilterParse Done(ScanFilter? filter, Dictionary<string, List<string>> errors) =>
        new(filter, errors.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal));
}
