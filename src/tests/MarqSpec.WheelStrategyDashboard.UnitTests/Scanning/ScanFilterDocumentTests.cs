using System.Text.Json;
using System.Text.Json.Nodes;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Scanning;

// reference: REQUIREMENTS.md FR-2, FR-6 (D-7, one versioned, schema-validated filter document);
public class ScanFilterDocumentTests
{
    private static ScanFilterParse Parse(string json) => ScanFilterDocument.Parse(json);

    [Fact]
    public void Parse_ShouldReadEveryField_WhenTheDocumentIsComplete()
    {
        var parsed = Parse("""
            {"version":1,"cash":25000,"minSharePrice":10,"maxSharePrice":250,"ruleSetId":3,
             "entry":{"minDaysToExpiry":21,"maxDaysToExpiry":40,"minDelta":0.15,"maxDelta":0.25,"minOpenInterest":50,"maxSpreadPercent":8}}
            """);

        parsed.Errors.Should().BeEmpty();
        parsed.Filter.Should().BeEquivalentTo(new ScanFilter
        {
            Version = 1,
            Cash = 25000m,
            MinSharePrice = 10m,
            MaxSharePrice = 250m,
            RuleSetId = 3,
            Entry = new EntryOverrides
            {
                MinDaysToExpiry = 21,
                MaxDaysToExpiry = 40,
                MinDelta = 0.15m,
                MaxDelta = 0.25m,
                MinOpenInterest = 50,
                MaxSpreadPercent = 8m,
            },
        });
    }

    [Fact]
    public void Parse_ShouldAcceptOnlyTheRequiredFields_WhenTheRestAreLeftOut()
    {
        var parsed = Parse("""{"version":1,"cash":5000}""");

        parsed.Errors.Should().BeEmpty();
        parsed.Filter!.Cash.Should().Be(5000m);
        parsed.Filter.Entry.Should().BeNull();
    }

    [Theory]
    [InlineData("""{"cash":5000}""", "version")]
    [InlineData("""{"version":1}""", "cash")]
    [InlineData("""{"version":2,"cash":5000}""", "version")]
    [InlineData("""{"version":1,"cash":0}""", "cash")]
    [InlineData("""{"version":1,"cash":-1}""", "cash")]
    [InlineData("""{"version":1,"cash":"5000"}""", "cash")]
    [InlineData("""{"version":1,"cash":5000,"minSharePrice":-1}""", "minSharePrice")]
    [InlineData("""{"version":1,"cash":5000,"maxSharePrice":0}""", "maxSharePrice")]
    [InlineData("""{"version":1,"cash":5000,"minSharePrice":50,"maxSharePrice":40}""", "maxSharePrice")]
    [InlineData("""{"version":1,"cash":5000,"ruleSetId":0}""", "ruleSetId")]
    [InlineData("""{"version":1,"cash":5000,"sort":"delta"}""", "sort")]
    [InlineData("""{"version":1,"cash":5000,"entry":{"minDelta":0}}""", "entry.minDelta")]
    [InlineData("""{"version":1,"cash":5000,"entry":{"maxDelta":1.5}}""", "entry.maxDelta")]
    [InlineData("""{"version":1,"cash":5000,"entry":{"minDaysToExpiry":40,"maxDaysToExpiry":30}}""", "entry.maxDaysToExpiry")]
    [InlineData("""{"version":1,"cash":5000,"entry":{"maxSpreadPercent":-1}}""", "entry.maxSpreadPercent")]
    [InlineData("""{"version":1,"cash":5000,"entry":{"maxDte":30}}""", "entry.maxDte")]
    [InlineData("""{"version":1,"cash":5000,"entry":{"minOpenInterest":-5}}""", "entry.minOpenInterest")]
    [InlineData("""{"version":1,"cash":5000,"entry":{"minDaysToExpiry":-1}}""", "entry.minDaysToExpiry")]
    [InlineData("""[1,2]""", "body")]
    [InlineData("""{"version":1,""", "body")]
    [InlineData("", "body")]
    public void Parse_ShouldRefuseTheDocumentOnItsField_WhenAFieldIsInvalid(string json, string field)
    {
        var parsed = Parse(json);

        parsed.Filter.Should().BeNull();
        parsed.Errors.Should().ContainKey(field);
        parsed.Errors[field].Should().NotBeEmpty();
    }

    // A field name may escape a lone surrogate, which parses as JSON but is not text: the document is refused under
    // `body`, never thrown out of Parse as a 500. A lone surrogate in a value lands on its field's type check.
    [Theory]
    [InlineData("""{"\uD800":1,"version":1,"cash":5000}""")]
    [InlineData("""{"version":1,"cash":5000,"\uDC00":1}""")]
    [InlineData("""{"version":1,"cash":5000,"entry":{"\uDBFF":1}}""")]
    [InlineData("""{"version":1,"cash":5000,"x\uD800y":1}""")]
    [InlineData("""{"version":1,"cash":5000,"\uDE00\uD83D":1}""")]
    public void Parse_ShouldRefuseTheBody_WhenAFieldNameEscapesALoneSurrogate(string json)
    {
        var parsed = Parse(json);

        parsed.Filter.Should().BeNull();
        parsed.Errors.Should().ContainSingle().Which.Key.Should().Be("body");
        parsed.Errors["body"].Should().Equal("The body holds a lone surrogate (\\uD800 to \\uDFFF with no pair), which is not text.");
    }

    [Fact]
    public void Parse_ShouldRefuseTheBody_WhenTheTextItselfHoldsALoneSurrogate()
    {
        var parsed = Parse("{\"version\":1,\"cash\":5000,\"x\":\"\uD800\"}");

        parsed.Filter.Should().BeNull();
        parsed.Errors.Should().ContainSingle().Which.Key.Should().Be("body");
    }

    [Fact]
    public void Parse_ShouldNameTheField_WhenAPairedSurrogateNamesAnUnknownOne_OrAValueHoldsALoneOne()
    {
        Parse("""{"version":1,"cash":5000,"\uD83D\uDE00":1}""").Errors.Should().ContainKey("\U0001F600");
        Parse("""{"version":1,"cash":"\uD800"}""").Errors.Should().ContainKey("cash");
    }

    // One leading byte-order mark is ignored, as the HTTP route does, so the document reads the same either way; any
    // other U+FEFF is not part of a JSON document (D-25). 
    [Fact]
    public void Parse_ShouldIgnoreOneLeadingByteOrderMark_AndReadTheDocumentAsWithoutIt()
    {
        var plain = Parse("""{"version":1,"cash":5000,"maxSharePrice":80}""");

        var marked = Parse("\uFEFF" + """{"version":1,"cash":5000,"maxSharePrice":80}""");

        marked.Errors.Should().BeEmpty();
        marked.Filter.Should().Be(plain.Filter).And.NotBeNull();
    }

    [Theory]
    [InlineData("\uFEFF\uFEFF{\"version\":1,\"cash\":5000}", "The body is not valid JSON.")]
    [InlineData(" \uFEFF{\"version\":1,\"cash\":5000}", "The body is not valid JSON.")]
    [InlineData("{\"version\":1,\"cash\":5000}\uFEFF", "The body is not valid JSON.")]
    [InlineData("\uFEFF", "The body must be a ScanFilter JSON document.")]
    [InlineData("\uFEFF  ", "The body must be a ScanFilter JSON document.")]
    public void Parse_ShouldRefuseTheBody_WhenAByteOrderMarkIsAnywhereButFirstOrIsAllThereIs(string json, string message)
    {
        var parsed = Parse(json);

        parsed.Filter.Should().BeNull();
        parsed.Errors.Should().ContainSingle().Which.Key.Should().Be("body");
        parsed.Errors["body"].Should().Equal(message);
    }

    [Fact]
    public void Parse_ShouldRefuseAnOverrideThatContradictsTheRuleSet_OnlyWhenTheRulesAreMerged()
    {
        // A minimum DTE of 50 is valid alone; against the default maximum of 45 it is not.
        var parsed = Parse("""{"version":1,"cash":5000,"entry":{"minDaysToExpiry":50}}""");
        parsed.Errors.Should().BeEmpty();

        var errors = parsed.Filter!.Entry!.Validate(RuleSet.Default.Entry);

        errors.Should().ContainSingle().Which.Should().Contain("minimum days to expiry");
    }

    [Fact]
    public void Overrides_ShouldReplaceOnlyTheRulesTheyName_WhenAppliedToARuleSet()
    {
        var overrides = new EntryOverrides { MaxDelta = 0.35m, MinOpenInterest = 0 };

        var merged = overrides.ApplyTo(RuleSet.Default.Entry);

        merged.Should().Be(RuleSet.Default.Entry with { MaxDelta = 0.35m, MinOpenInterest = 0 });
    }

    [Fact]
    public void Serialize_ShouldWriteTheDocumentBackAsItsCamelCaseFields_WithoutTheNullOnes()
    {
        var json = ScanFilterDocument.Serialize(new ScanFilter { Version = 1, Cash = 5000m, MaxSharePrice = 80m });

        JsonNode.Parse(json)!.ToJsonString().Should().Be("""{"version":1,"cash":5000,"maxSharePrice":80}""");
        Parse(json).Filter.Should().Be(new ScanFilter { Version = 1, Cash = 5000m, MaxSharePrice = 80m });
    }

    // The tab and the API share one schema (FR-6): the checked-in JSON Schema names exactly the fields the API reads,
    // marks the same ones required, and refuses any other.
    [Fact]
    public void Schema_ShouldNameExactlyTheFieldsTheApiReads()
    {
        using var schema = JsonDocument.Parse(ScanFilterDocument.Schema);
        var root = schema.RootElement;

        // A URN, so the shipped schema names no repository.
        root.GetProperty("$id").GetString().Should().Be("urn:wheel-strategy-dashboard:scan-filter:v1");
        root.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        Names(root.GetProperty("properties")).Should().BeEquivalentTo(
            "version", "cash", "minSharePrice", "maxSharePrice", "ruleSetId", "entry");
        root.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo("version", "cash");
        root.GetProperty("properties").GetProperty("version").GetProperty("const").GetInt32().Should().Be(ScanFilter.CurrentVersion);

        var entry = root.GetProperty("properties").GetProperty("entry");
        entry.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        Names(entry.GetProperty("properties")).Should().BeEquivalentTo(
            "minDaysToExpiry", "maxDaysToExpiry", "minDelta", "maxDelta", "minOpenInterest", "maxSpreadPercent");
    }

    [Fact]
    public void Schema_ShouldDescribeEveryPropertyOfTheRecords()
    {
        using var schema = JsonDocument.Parse(ScanFilterDocument.Schema);
        var properties = schema.RootElement.GetProperty("properties");

        Names(properties).Should().BeEquivalentTo(CamelCaseProperties<ScanFilter>());
        Names(properties.GetProperty("entry").GetProperty("properties")).Should().BeEquivalentTo(CamelCaseProperties<EntryOverrides>());
    }

    // The API's checks are written by hand, so this holds them to the schema's own numbers (FR-6): for every
    // numeric field, each bound the schema states is accepted or refused exactly as the schema says, a field the
    // schema bounds on neither side takes a large value, and an integer field refuses a fraction. Editing a range
    // in the schema or in ScanFilterDocument alone fails here.
    [Fact]
    public void Schema_ShouldBoundEveryNumericFieldExactlyAsTheApiDoes()
    {
        using var schema = JsonDocument.Parse(ScanFilterDocument.Schema);
        var properties = schema.RootElement.GetProperty("properties");
        var fields = properties.EnumerateObject()
            .Where(p => p.Name is not "version" and not "entry")
            .Select(p => (Path: p.Name, Rule: p.Value))
            .Concat(properties.GetProperty("entry").GetProperty("properties").EnumerateObject()
                .Select(p => (Path: "entry." + p.Name, Rule: p.Value)))
            .ToList();
        fields.Should().HaveCount(10);

        var mismatches = new List<string>();
        foreach (var (path, rule) in fields)
        {
            var integer = Types(rule).Contains("integer");
            var step = integer ? 1m : 0.01m;

            if (rule.TryGetProperty("minimum", out var minimum))
            {
                Expect(path, minimum.GetDecimal(), accepted: true);
                Expect(path, minimum.GetDecimal() - step, accepted: false);
            }

            if (rule.TryGetProperty("exclusiveMinimum", out var exclusive))
            {
                Expect(path, exclusive.GetDecimal(), accepted: false);
                Expect(path, exclusive.GetDecimal() + step, accepted: true);
            }

            if (rule.TryGetProperty("maximum", out var maximum))
            {
                Expect(path, maximum.GetDecimal(), accepted: true);
                Expect(path, maximum.GetDecimal() + step, accepted: false);
            }
            else
            {
                Expect(path, 1_000_000m, accepted: true);
            }

            if (integer)
            {
                Expect(path, 1.5m, accepted: false);
            }
        }

        mismatches.Should().BeEmpty();

        void Expect(string path, decimal value, bool accepted)
        {
            var parsed = Parse(WithField(path, value));
            var refusedHere = parsed.Errors.ContainsKey(path);
            if (accepted ? parsed.Filter is null : !refusedHere)
            {
                mismatches.Add($"{path} = {value}: the schema {(accepted ? "accepts" : "refuses")} it, the API "
                    + (accepted ? $"refused it ({string.Join("; ", parsed.Errors.Select(e => e.Key))})" : "did not refuse it there"));
            }
        }
    }

    // A document with one numeric field set and everything else at a value the schema accepts.
    private static string WithField(string path, decimal value)
    {
        var document = new JsonObject { ["version"] = 1, ["cash"] = 10000 };
        var number = JsonValue.Create(value);
        if (path.StartsWith("entry.", StringComparison.Ordinal))
        {
            document["entry"] = new JsonObject { [path["entry.".Length..]] = number };
        }
        else
        {
            document[path] = number;
        }

        return document.ToJsonString();
    }

    private static string?[] Types(JsonElement rule) =>
        rule.GetProperty("type").ValueKind == JsonValueKind.Array
            ? [.. rule.GetProperty("type").EnumerateArray().Select(t => t.GetString())]
            : [rule.GetProperty("type").GetString()];

    private static IEnumerable<string> Names(JsonElement properties) => properties.EnumerateObject().Select(p => p.Name);

    private static IEnumerable<string> CamelCaseProperties<T>() =>
        typeof(T).GetProperties().Where(p => p.CanWrite).Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name));
}
