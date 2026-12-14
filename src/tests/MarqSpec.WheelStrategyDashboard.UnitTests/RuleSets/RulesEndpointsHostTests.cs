using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FakeItEasy;
using FluentAssertions;
using MarqSpec.WheelStrategyDashboard.Api.Auth;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.RuleSets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.RuleSets;

// reference: REQUIREMENTS.md FR-26, §2 (rules:write); D-30;
// Host-booting (CONVENTIONS.md §8.1): the routes, their permissions, the body's required fields and the
// problem mapping exist only in the composition. The service is faked and the host runs in Production.
public sealed class RulesEndpointsHostTests : IDisposable
{
    private static readonly string ReaderKey = SyntheticKeys.Of("rules-reader", "abcdefgh");
    private static readonly string PositionsWriterKey = SyntheticKeys.Of("rules-poswriter", "abcd");
    private static readonly string RulesWriterKey = SyntheticKeys.Of("rules-writer", "abcdefgh");
    private static readonly string ScannerKey = SyntheticKeys.Of("rules-scanner", "abcdefg");
    private static readonly string OwnerKey = SyntheticKeys.Of("rules-owner", "abcdefghi");

    private static readonly DateTimeOffset Saved = new(2026, 12, 6, 15, 0, 0, TimeSpan.Zero);

    private readonly IRuleSets _sets = A.Fake<IRuleSets>();
    private readonly WebApplicationFactory<Program> _factory;

    public RulesEndpointsHostTests()
    {
        var settings = new Dictionary<string, string?>
        {
            ["ApiKeys:Keys:0:Name"] = "reader",
            ["ApiKeys:Keys:0:Key"] = ReaderKey,
            ["ApiKeys:Keys:0:Permissions:0"] = "positions:read",
            ["ApiKeys:Keys:1:Name"] = "positions-writer",
            ["ApiKeys:Keys:1:Key"] = PositionsWriterKey,
            ["ApiKeys:Keys:1:Permissions:0"] = "positions:read",
            ["ApiKeys:Keys:1:Permissions:1"] = "positions:write",
            ["ApiKeys:Keys:2:Name"] = "rules-writer",
            ["ApiKeys:Keys:2:Key"] = RulesWriterKey,
            ["ApiKeys:Keys:2:Permissions:0"] = "rules:write",
            ["ApiKeys:Keys:3:Name"] = "scanner",
            ["ApiKeys:Keys:3:Key"] = ScannerKey,
            ["ApiKeys:Keys:3:Permissions:0"] = "scanner:read",
            ["ApiKeys:Keys:4:Name"] = "owner",
            ["ApiKeys:Keys:4:Key"] = OwnerKey,
            ["ApiKeys:Keys:4:Group"] = "Owner",
        };
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            foreach (var (name, value) in settings)
            {
                b.UseSetting(name, value);
            }

            b.ConfigureTestServices(services => services.AddScoped(_ => _sets));
        });
    }

    public void Dispose() => _factory.Dispose();

    private static RuleSetView View(long id = 7, int version = 1) =>
        new(id, 3, version, "Conservative", RuleSet.Default, Saved, null);

    private static object Body(string? name = "Conservative", object? entry = null, object? cutoffs = null) => new
    {
        name,
        rules = new
        {
            entry = entry ?? new
            {
                minDaysToExpiry = 30,
                maxDaysToExpiry = 45,
                minDelta = 0.20m,
                maxDelta = 0.30m,
                minOpenInterest = 100,
                maxSpreadPercent = 10m,
            },
            cutoffs = cutoffs ?? new { profitTakePercent = 50m, rollAtDaysToExpiry = 21, rollWhenStrikeTested = true, stopLossMultiple = 2m },
        },
    };

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? key, object? body = null)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(method, path);
        if (key is not null)
        {
            request.Headers.Add(ApiKeyAuthenticationHandler.HeaderName, key);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ErrorsAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("errors").Clone();
    }

    // Keys without positions:read (one of them holds rules:write), and one with it.
    public static TheoryData<string, HttpStatusCode> PositionsRead => new()
    {
        { ScannerKey, HttpStatusCode.Forbidden },
        { RulesWriterKey, HttpStatusCode.Forbidden },
        { ReaderKey, HttpStatusCode.OK },
    };

    // The keys that hold rules:write.
    public static TheoryData<string> RulesWrite => new() { RulesWriterKey, OwnerKey };

    [Theory]
    [MemberData(nameof(PositionsRead))]
    public async Task ListRuleSets_ShouldNeedPositionsRead_WhenCalled(string key, HttpStatusCode expected)
    {
        A.CallTo(() => _sets.ListAsync(A<bool>._, A<CancellationToken>._)).Returns([View()]);

        using var response = await SendAsync(HttpMethod.Get, "/api/rules", key);

        response.StatusCode.Should().Be(expected);
    }

    [Theory]
    [InlineData("/api/rules", false)]
    [InlineData("/api/rules?archived=true", true)]
    public async Task ListRuleSets_ShouldLeaveArchivedOnesOut_UnlessTheyAreAskedFor(string path, bool includeArchived)
    {
        A.CallTo(() => _sets.ListAsync(includeArchived, A<CancellationToken>._)).Returns([View()]);

        using var response = await SendAsync(HttpMethod.Get, path, ReaderKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement[0].GetProperty("setId").GetInt64().Should().Be(3);
        json.RootElement[0].GetProperty("version").GetInt32().Should().Be(1);
        json.RootElement[0].GetProperty("rules").GetProperty("cutoffs").GetProperty("stopLossMultiple").GetDecimal().Should().Be(2m);
    }

    [Fact]
    public async Task ListRuleSetVersions_ShouldBeNotFound_WhenNoVersionHasTheId()
    {
        A.CallTo(() => _sets.ListVersionsAsync(99, A<CancellationToken>._)).Throws(RuleSetException.NotFound());

        using var response = await SendAsync(HttpMethod.Get, "/api/rules/99/versions", ReaderKey);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("POST", "/api/rules")]
    [InlineData("POST", "/api/rules/7/versions")]
    [InlineData("POST", "/api/rules/7/archive")]
    public async Task Writes_ShouldReturn403AndCallNothing_WhenTheKeyLacksRulesWrite(string method, string path)
    {
        using var response = await SendAsync(new HttpMethod(method), path, PositionsWriterKey, Body());

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Fake.GetCalls(_sets).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(RulesWrite))]
    public async Task CreateRuleSet_ShouldReturn201WithTheVersion_WhenTheKeyHoldsRulesWrite(string key)
    {
        A.CallTo(() => _sets.CreateAsync(A<RuleSetInput>._, A<CancellationToken>._)).Returns(View());

        using var response = await SendAsync(HttpMethod.Post, "/api/rules", key, Body());

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location!.OriginalString.Should().Be("/api/rules/7/versions");
        A.CallTo(() => _sets.CreateAsync(new RuleSetInput("Conservative", RuleSet.Default), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task CreateRuleSet_ShouldNameEachMissingRuleAndCallNothing_WhenTheBodyLeavesRulesOut()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/rules", RulesWriterKey, Body(
            entry: new { minDaysToExpiry = 30, maxDaysToExpiry = 45, maxDelta = 0.30m, minOpenInterest = 100, maxSpreadPercent = 10m },
            cutoffs: new { profitTakePercent = 50m, rollAtDaysToExpiry = 21, rollWhenStrikeTested = true }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errors = await ErrorsAsync(response);
        errors.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("rules.entry.minDelta", "rules.cutoffs.stopLossMultiple");
        Fake.GetCalls(_sets).Should().BeEmpty();
    }

    // Each rule left out alone, those whose 0 is valid among them (a roll at 0 days, no open interest), is named
    // on its own field and never saved as its type's default.
    [Theory]
    [InlineData("entry", "minDaysToExpiry")]
    [InlineData("entry", "maxDaysToExpiry")]
    [InlineData("entry", "minDelta")]
    [InlineData("entry", "maxDelta")]
    [InlineData("entry", "minOpenInterest")]
    [InlineData("entry", "maxSpreadPercent")]
    [InlineData("cutoffs", "profitTakePercent")]
    [InlineData("cutoffs", "rollAtDaysToExpiry")]
    [InlineData("cutoffs", "rollWhenStrikeTested")]
    [InlineData("cutoffs", "stopLossMultiple")]
    public async Task CreateRuleSet_ShouldNameTheOneMissingRuleAndCallNothing_WhenTheBodyLeavesItOut(string group, string rule)
    {
        var entry = new Dictionary<string, object>
        {
            ["minDaysToExpiry"] = 30,
            ["maxDaysToExpiry"] = 45,
            ["minDelta"] = 0.20m,
            ["maxDelta"] = 0.30m,
            ["minOpenInterest"] = 100,
            ["maxSpreadPercent"] = 10m,
        };
        var cutoffs = new Dictionary<string, object>
        {
            ["profitTakePercent"] = 50m,
            ["rollAtDaysToExpiry"] = 21,
            ["rollWhenStrikeTested"] = true,
            ["stopLossMultiple"] = 2m,
        };
        (group == "entry" ? entry : cutoffs).Remove(rule).Should().BeTrue();

        using var response = await SendAsync(HttpMethod.Post, "/api/rules", RulesWriterKey, Body(entry: entry, cutoffs: cutoffs));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errors = await ErrorsAsync(response);
        errors.EnumerateObject().Select(p => p.Name).Should().Equal($"rules.{group}.{rule}");
        errors.GetProperty($"rules.{group}.{rule}").EnumerateArray().Select(e => e.GetString()).Should().Equal("Enter a value.");
        Fake.GetCalls(_sets).Should().BeEmpty();
    }

    [Theory]
    [InlineData("rules.entry.maxDelta", 1.01, null)]
    [InlineData("rules.cutoffs.stopLossMultiple", null, 101.0)]
    public async Task CreateRuleSet_ShouldNameTheFieldOutOfBounds_WhenARuleBreaksItsBound(string field, double? maxDelta, double? stop)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/rules", RulesWriterKey, Body(
            entry: new
            {
                minDaysToExpiry = 30,
                maxDaysToExpiry = 45,
                minDelta = 0.20m,
                maxDelta = (decimal)(maxDelta ?? 0.30),
                minOpenInterest = 100,
                maxSpreadPercent = 10m,
            },
            cutoffs: new { profitTakePercent = 50m, rollAtDaysToExpiry = 21, rollWhenStrikeTested = true, stopLossMultiple = (decimal)(stop ?? 2) }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).EnumerateObject().Select(p => p.Name).Should().Equal(field);
    }

    [Fact]
    public async Task CreateRuleSet_ShouldNameTheName_WhenItIsBlank()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/rules", RulesWriterKey, Body(name: "  "));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).EnumerateObject().Select(p => p.Name).Should().Equal("name");
    }

    [Theory]
    [InlineData(8, HttpStatusCode.Created)]
    [InlineData(7, HttpStatusCode.OK)]
    public async Task EditRuleSet_ShouldSay201OnlyWhenAVersionWasSaved_WhenTheEditIsAccepted(long returnedId, HttpStatusCode expected)
    {
        A.CallTo(() => _sets.EditAsync(7, A<RuleSetInput>._, A<CancellationToken>._)).Returns(View(returnedId, returnedId == 7 ? 1 : 2));

        using var response = await SendAsync(HttpMethod.Post, "/api/rules/7/versions", RulesWriterKey, Body());

        response.StatusCode.Should().Be(expected);
    }

    [Theory]
    [InlineData("/api/rules/7/versions")]
    [InlineData("/api/rules/7/archive")]
    public async Task Writes_ShouldReturn409_WhenTheVersionIsNoLongerTheNewest(string path)
    {
        A.CallTo(() => _sets.EditAsync(7, A<RuleSetInput>._, A<CancellationToken>._)).Throws(RuleSetException.Conflict(RuleSetService.NotNewest));
        A.CallTo(() => _sets.ArchiveAsync(7, A<CancellationToken>._)).Throws(RuleSetException.Conflict(RuleSetService.NotNewest));

        using var response = await SendAsync(HttpMethod.Post, path, RulesWriterKey, Body());

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain(RuleSetService.NotNewest);
    }

    [Fact]
    public async Task ArchiveRuleSet_ShouldReturnTheArchivedVersion_WhenTheKeyHoldsRulesWrite()
    {
        A.CallTo(() => _sets.ArchiveAsync(7, A<CancellationToken>._)).Returns(View() with { ArchivedAt = Saved });

        using var response = await SendAsync(HttpMethod.Post, "/api/rules/7/archive", RulesWriterKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("\"archivedAt\":\"2026-12-06T15:00:00Z\"");
    }

    [Fact]
    public void Routes_ShouldHaveNoDelete_WhenTheRuleSetRoutesAreMapped()
    {
        using var client = _factory.CreateClient();
        var rules = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/rules", StringComparison.Ordinal) == true)
            .ToList();

        rules.Should().HaveCount(5);
        rules.SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Should().NotContain("DELETE");
    }

    [Fact]
    public async Task Delete_ShouldNotReachTheService_WhenAnOwnerKeyAsksToDeleteARuleSet()
    {
        using var response = await SendAsync(HttpMethod.Delete, "/api/rules/7", OwnerKey);

        response.IsSuccessStatusCode.Should().BeFalse();
        response.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
        Fake.GetCalls(_sets).Should().BeEmpty();
    }
}
