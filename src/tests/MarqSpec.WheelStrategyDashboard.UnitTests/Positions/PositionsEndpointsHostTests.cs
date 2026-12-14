using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FakeItEasy;
using FluentAssertions;
using MarqSpec.WheelStrategyDashboard.Api.Auth;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Positions;

// Host-booting (CONVENTIONS.md §8.1): routes, permissions, binding and the problem mapping exist only in
// the composition. The service is faked and the host runs in Production, so nothing touches a database or a
// provider.
public sealed class PositionsEndpointsHostTests : IDisposable
{
    private static readonly string ReaderKey = SyntheticKeys.Of("positions-reader", "abcd");
    private static readonly string WriterKey = SyntheticKeys.Of("positions-writer", "abcd");
    private static readonly string ScannerKey = SyntheticKeys.Of("scanner-reader", "abcdef");

    private static readonly DateTimeOffset Filled = new(2026, 3, 2, 15, 0, 0, TimeSpan.Zero);

    private readonly IWheelCycles _cycles = A.Fake<IWheelCycles>();
    private readonly WebApplicationFactory<Program> _factory;

    public PositionsEndpointsHostTests()
    {
        var settings = new Dictionary<string, string?>
        {
            ["ApiKeys:Keys:0:Name"] = "reader",
            ["ApiKeys:Keys:0:Key"] = ReaderKey,
            ["ApiKeys:Keys:0:Permissions:0"] = "positions:read",
            ["ApiKeys:Keys:1:Name"] = "writer",
            ["ApiKeys:Keys:1:Key"] = WriterKey,
            ["ApiKeys:Keys:1:Permissions:0"] = "positions:read",
            ["ApiKeys:Keys:1:Permissions:1"] = "positions:write",
            ["ApiKeys:Keys:2:Name"] = "scanner",
            ["ApiKeys:Keys:2:Key"] = ScannerKey,
            ["ApiKeys:Keys:2:Permissions:0"] = "scanner:read",
        };
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            foreach (var (name, value) in settings)
            {
                b.UseSetting(name, value);
            }

            b.ConfigureTestServices(services => services.AddScoped(_ => _cycles));
        });
    }

    public void Dispose() => _factory.Dispose();

    private static CycleView View() => new(
        3, "SYN", CycleState.Open, Filled, null, new RuleSetView(1, 1, 1, "Default", RuleSet.Default, Filled, null), null, 210m, 0, null, 107.9m, 110m,
        new OpenOptionView(OptionRight.Put, 110m, new DateOnly(2026, 3, 20), 1, 2.10m, 18),
        CyclePrices.None,
        [new CutoffView(CutoffKind.ProfitTake, true, 1.05m, null, null, null)],
        [new LegView(9, LegKind.SellCashSecuredPut, Filled, OptionRight.Put, 110m, new DateOnly(2026, 3, 20), 1, 2.10m, 0m, 0m, 210m, null)],
        null);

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

    // No key, a key without positions:read, and one with it.
    public static TheoryData<string?, HttpStatusCode> PositionsReadOrNoKey => new()
    {
        { null, HttpStatusCode.Unauthorized },
        { ScannerKey, HttpStatusCode.Forbidden },
        { ReaderKey, HttpStatusCode.OK },
    };

    // A key without positions:read, and one with it.
    public static TheoryData<string, HttpStatusCode> PositionsRead => new()
    {
        { ScannerKey, HttpStatusCode.Forbidden },
        { ReaderKey, HttpStatusCode.OK },
    };

    [Theory]
    [MemberData(nameof(PositionsReadOrNoKey))]
    public async Task ListCycles_ShouldNeedPositionsRead_WhenCalled(string? key, HttpStatusCode expected)
    {
        A.CallTo(() => _cycles.ListAsync(A<CycleFilter>._, A<int>._, A<long?>._, A<CancellationToken>._))
            .Returns(new CyclePage([View()], null));

        using var response = await SendAsync(HttpMethod.Get, "/api/positions/cycles", key);

        response.StatusCode.Should().Be(expected);
    }

    [Fact]
    public async Task ListCycles_ShouldWriteEnumsInCamelCaseAndPassTheDefaults_WhenNoParametersAreGiven()
    {
        A.CallTo(() => _cycles.ListAsync(CycleFilter.All, 50, null, A<CancellationToken>._)).Returns(new CyclePage([View()], 3));

        using var response = await SendAsync(HttpMethod.Get, "/api/positions/cycles", ReaderKey);

        var text = await response.Content.ReadAsStringAsync();
        text.Should().Contain("\"state\":\"open\"").And.Contain("\"kind\":\"sellCashSecuredPut\"")
            .And.Contain("\"kind\":\"profitTake\"").And.Contain("\"nextCursor\":3");
    }

    [Fact]
    public async Task ListCycles_ShouldWriteTimestampsInUtcEndingInZ_WhenAValueHasAnotherOffset()
    {
        var closed = new DateTimeOffset(2026, 3, 20, 16, 0, 0, TimeSpan.FromHours(-4));
        A.CallTo(() => _cycles.ListAsync(A<CycleFilter>._, A<int>._, A<long?>._, A<CancellationToken>._))
            .Returns(new CyclePage([View() with { ClosedAt = closed }, View()], null));

        using var response = await SendAsync(HttpMethod.Get, "/api/positions/cycles", ReaderKey);

        var text = await response.Content.ReadAsStringAsync();
        text.Should().Contain("\"openedAt\":\"2026-03-02T15:00:00Z\"").And.Contain("\"filledAt\":\"2026-03-02T15:00:00Z\"")
            .And.Contain("\"closedAt\":\"2026-03-20T20:00:00Z\"").And.Contain("\"closedAt\":null")
            .And.Contain("\"expiry\":\"2026-03-20\"").And.NotContain("+00:00").And.NotContain("-04:00");
    }

    [Fact]
    public async Task ListCycles_ShouldRefuseTheState_WhenItIsNotOpenClosedOrVoid()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/positions/cycles?state=everything", ReaderKey);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).GetProperty("state")[0].GetString().Should().Be("The state must be open, closed or void.");
    }

    [Fact]
    public async Task OpenCycle_ShouldNeedPositionsWrite_WhenTheKeyOnlyReads()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/positions/cycles", ReaderKey, new { underlying = "SYN" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task OpenCycle_ShouldPassTheParsedLegAndReturn201_WhenTheRequestIsWellFormed()
    {
        A.CallTo(() => _cycles.OpenAsync(A<OpenCycleRequest>._, A<CancellationToken>._)).Returns(View());

        using var response = await SendAsync(HttpMethod.Post, "/api/positions/cycles", WriterKey, new
        {
            underlying = " syn ",
            scanCandidateId = 40,
            leg = new { kind = "sellCashSecuredPut", filledAt = Filled, strike = 110m, expiry = "2026-03-20", contracts = 1, premiumPerShare = 2.10m },
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location!.ToString().Should().Be("/api/positions/cycles/3");
        A.CallTo(() => _cycles.OpenAsync(
                new OpenCycleRequest("SYN", null, 40, new LegInput(LegKind.SellCashSecuredPut, Filled, 0m, 1, 110m, new DateOnly(2026, 3, 20), 2.10m)),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task OpenCycle_ShouldNameEveryFieldTheWireRefuses_WhenTheTickerKindAndFillTimeAreBad()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/positions/cycles", WriterKey, new { underlying = "1BAD", leg = new { kind = "sellStraddle" } });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errors = await ErrorsAsync(response);
        errors.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("underlying", "kind", "filledAt");
        A.CallTo(_cycles).MustNotHaveHappened();
    }

    [Fact]
    public async Task RecordLeg_ShouldReturnTheTransitionRefusalAs400_WhenTheServiceRefusesTheLeg()
    {
        A.CallTo(() => _cycles.RecordLegAsync(3, A<LegInput>._, A<CancellationToken>._))
            .Throws(PositionsException.Validation("kind", "A covered call covers more shares than the cycle holds."));

        using var response = await SendAsync(HttpMethod.Post, "/api/positions/cycles/3/legs", WriterKey, new
        {
            kind = "sellCoveredCall",
            filledAt = Filled,
            strike = 115m,
            expiry = "2026-04-17",
            contracts = 1,
            premiumPerShare = 1.8m,
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorsAsync(response)).GetProperty("kind")[0].GetString()
            .Should().Be("A covered call covers more shares than the cycle holds.");
    }

    [Fact]
    public async Task EditLeg_ShouldReturn404_WhenTheServiceFindsNoSuchLeg()
    {
        A.CallTo(() => _cycles.EditLegAsync(3, 99, A<LegInput>._, A<CancellationToken>._))
            .Throws(PositionsException.NotFound("the cycle has no leg with that id."));

        using var response = await SendAsync(HttpMethod.Put, "/api/positions/cycles/3/legs/99", WriterKey, new { kind = "expire", filledAt = Filled });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().Contain("NotFound: the cycle has no leg with that id.");
    }

    [Fact]
    public async Task LinkScanCandidate_ShouldPassNull_WhenTheBodyUnlinks()
    {
        A.CallTo(() => _cycles.LinkScanCandidateAsync(3, null, A<CancellationToken>._)).Returns(View());

        using var response = await SendAsync(HttpMethod.Put, "/api/positions/cycles/3/scan-candidate", WriterKey, new { scanCandidateId = (long?)null });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("POST", "/api/positions/cycles/3/legs")]
    [InlineData("PUT", "/api/positions/cycles/3/legs/9")]
    [InlineData("PUT", "/api/positions/cycles/3/scan-candidate")]
    [InlineData("POST", "/api/positions/cycles/3/legs/9/void")]
    [InlineData("POST", "/api/positions/cycles/3/legs/9/restore")]
    [InlineData("POST", "/api/positions/cycles/3/void")]
    [InlineData("POST", "/api/positions/cycles/3/restore")]
    public async Task WriteRoutes_ShouldNeedPositionsWrite_WhenTheKeyOnlyReads(string method, string path)
    {
        using var response = await SendAsync(new HttpMethod(method), path, ReaderKey, new { kind = "expire", filledAt = Filled });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        A.CallTo(_cycles).MustNotHaveHappened();
    }

    [Fact]
    public async Task RecordLeg_ShouldPassTheSalePrice_WhenTheLegSellsTheShares()
    {
        A.CallTo(() => _cycles.RecordLegAsync(3, A<LegInput>._, A<CancellationToken>._)).Returns(View());

        using var response = await SendAsync(HttpMethod.Post, "/api/positions/cycles/3/legs", WriterKey, new
        {
            kind = "sharesSold",
            filledAt = Filled,
            fees = 1.3m,
            salePricePerShare = 108.4m,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        A.CallTo(() => _cycles.RecordLegAsync(
                3,
                A<LegInput>.That.Matches(leg => leg.Kind == LegKind.SharesSold && leg.SalePricePerShare == 108.4m && leg.Fees == 1.3m),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    // The binder ignores one leading byte-order mark too, as the scanner and backtest routes do (D-25).
    [Fact]
    public async Task RecordLeg_ShouldIgnoreOneLeadingByteOrderMark_WhenTheBodyStartsWithOne()
    {
        A.CallTo(() => _cycles.RecordLegAsync(3, A<LegInput>._, A<CancellationToken>._)).Returns(View());
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/positions/cycles/3/legs")
        {
            Content = new StringContent("\uFEFF{\"kind\":\"expire\",\"filledAt\":\"2026-03-02T15:00:00Z\"}",
                System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(ApiKeyAuthenticationHandler.HeaderName, WriterKey);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        A.CallTo(() => _cycles.RecordLegAsync(3, A<LegInput>.That.Matches(leg => leg.Kind == LegKind.Expire), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Theory]
    [InlineData("{\"kind\":\"expire\",\"filledAt\":", "body")]
    [InlineData("{\"kind\":\"expire\",\"filledAt\":\"notadate\"}", "filledAt")]
    [InlineData("{\"kind\":\"sellCoveredCall\",\"filledAt\":\"2026-03-02T15:00:00Z\",\"contracts\":\"two\"}", "contracts")]
    public async Task RecordLeg_ShouldAnswerAValidationProblemOnTheField_WhenTheBodyCannotBeRead(string body, string field)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/positions/cycles/3/legs")
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(ApiKeyAuthenticationHandler.HeaderName, WriterKey);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await ErrorsAsync(response)).GetProperty(field)[0].GetString().Should().NotBeNullOrWhiteSpace();
        A.CallTo(_cycles).MustNotHaveHappened();
    }

    [Theory]
    [InlineData("/api/positions/cycles/3/legs", null)]
    [InlineData("/api/positions/cycles/3/legs", "text/plain")]
    [InlineData("/api/positions/cycles/3/void", "text/plain")]
    [InlineData("/api/positions/cycles/3/legs/9/void", "application/x-www-form-urlencoded")]
    public async Task Write_ShouldAnswerAProblem_WhenTheBodyIsNotSentAsJson(string path, string? contentType)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent("{\"kind\":\"expire\",\"filledAt\":\"2026-03-02T15:00:00Z\"}"),
        };
        request.Content.Headers.ContentType = contentType is null ? null : new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        request.Headers.Add(ApiKeyAuthenticationHandler.HeaderName, WriterKey);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("status").GetInt32().Should().Be(415);
        json.RootElement.GetProperty("detail").GetString().Should().Contain("application/json");
        A.CallTo(_cycles).MustNotHaveHappened();
    }

    [Fact]
    public async Task VoidLeg_ShouldPassTheReason_WhenOneIsGiven()
    {
        A.CallTo(() => _cycles.VoidLegAsync(3, 9, "Wrong cycle", A<CancellationToken>._)).Returns(View());

        using var response = await SendAsync(HttpMethod.Post, "/api/positions/cycles/3/legs/9/void", WriterKey, new { reason = "Wrong cycle" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        A.CallTo(() => _cycles.VoidLegAsync(3, 9, "Wrong cycle", A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task VoidCycle_ShouldTakeNoBody_WhenNoReasonIsGiven()
    {
        A.CallTo(() => _cycles.VoidCycleAsync(3, null, A<CancellationToken>._)).Returns(View());

        using var response = await SendAsync(HttpMethod.Post, "/api/positions/cycles/3/void", WriterKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        A.CallTo(() => _cycles.VoidCycleAsync(3, null, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task ListCycles_ShouldPassTheVoidFilter_WhenTheStateIsVoid()
    {
        A.CallTo(() => _cycles.ListAsync(CycleFilter.Void, 50, null, A<CancellationToken>._)).Returns(new CyclePage([], null));

        using var response = await SendAsync(HttpMethod.Get, "/api/positions/cycles?state=void", ReaderKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        A.CallTo(() => _cycles.ListAsync(CycleFilter.Void, 50, null, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Theory]
    [MemberData(nameof(PositionsRead))]
    public async Task ListLegRevisions_ShouldNeedPositionsRead_WhenCalled(string key, HttpStatusCode expected)
    {
        A.CallTo(() => _cycles.ListLegRevisionsAsync(3, 9, A<CancellationToken>._)).Returns(
        [
            new LegRevisionView(
                1, Core.Data.LegChange.Edited, Filled, null, LegKind.SellCashSecuredPut, Filled, OptionRight.Put, 110m,
                new DateOnly(2026, 3, 20), 1, 2.10m, 0m, 0.65m),
        ]);

        using var response = await SendAsync(HttpMethod.Get, "/api/positions/cycles/3/legs/9/revisions", key);

        response.StatusCode.Should().Be(expected);
        if (expected == HttpStatusCode.OK)
        {
            (await response.Content.ReadAsStringAsync()).Should().Contain("\"change\":\"edited\"");
        }
    }
    [Theory]
    [MemberData(nameof(PositionsRead))]
    public async Task ListCycleRevisions_ShouldNeedPositionsRead_WhenCalled(string key, HttpStatusCode expected)
    {
        A.CallTo(() => _cycles.ListCycleRevisionsAsync(3, A<CancellationToken>._)).Returns(
            [new CycleRevisionView(1, Core.Data.CycleChange.Voided, Filled, "Entered twice")]);

        using var response = await SendAsync(HttpMethod.Get, "/api/positions/cycles/3/revisions", key);

        response.StatusCode.Should().Be(expected);
        if (expected == HttpStatusCode.OK)
        {
            (await response.Content.ReadAsStringAsync()).Should().Contain("\"change\":\"voided\"").And.Contain("Entered twice");
        }
    }
}
