using MarqSpec.WheelStrategyDashboard.Providers;
using MarqSpec.WheelStrategyDashboard.Providers.Alpaca;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Providers.Alpaca;

// CONVENTIONS.md §5: the credential is attached in a handler, never at a call site, and never sent
// when there is none.
public class AlpacaAuthHandlerTests
{
    private static (HttpMessageInvoker Invoker, HttpMessageHandler Inner, List<HttpRequestMessage> Sent) Create(AlpacaOptions options)
    {
        var sent = new List<HttpRequestMessage>();
        var inner = A.Fake<HttpMessageHandler>();
        A.CallTo(inner).Where(call => call.Method.Name == "SendAsync")
            .WithReturnType<Task<HttpResponseMessage>>()
            .Invokes(call => sent.Add(call.GetArgument<HttpRequestMessage>(0)!))
            .Returns(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        var handler = new AlpacaAuthHandler(Options.Create(options)) { InnerHandler = inner };
        return (new HttpMessageInvoker(handler), inner, sent);
    }

    [Fact]
    public async Task SendAsync_ShouldAttachTheKeyAndSecret_WhenBothAreConfigured()
    {
        var (invoker, _, sent) = Create(new AlpacaOptions
        {
            KeyId = SyntheticKeys.AlpacaKeyId("0004"),
            SecretKey = SyntheticKeys.AlpacaSecret("0004"),
        });

        await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://data.example.test/x"), CancellationToken.None);

        var request = sent.Should().ContainSingle().Subject;
        request.Headers.GetValues(AlpacaAuthHandler.KeyIdHeader).Should().Equal(SyntheticKeys.AlpacaKeyId("0004"));
        request.Headers.GetValues(AlpacaAuthHandler.SecretKeyHeader).Should().Equal(SyntheticKeys.AlpacaSecret("0004"));
    }

    [Fact]
    public async Task SendAsync_ShouldReplaceAnyCredentialAlreadyOnTheRequest_WhenOneIsSet()
    {
        var (invoker, _, sent) = Create(new AlpacaOptions
        {
            KeyId = SyntheticKeys.AlpacaKeyId("0005"),
            SecretKey = SyntheticKeys.AlpacaSecret("0005"),
        });
        var request = new HttpRequestMessage(HttpMethod.Get, "https://data.example.test/x");
        request.Headers.TryAddWithoutValidation(AlpacaAuthHandler.KeyIdHeader, "someone-elses");

        await invoker.SendAsync(request, CancellationToken.None);

        sent.Single().Headers.GetValues(AlpacaAuthHandler.KeyIdHeader).Should().Equal(SyntheticKeys.AlpacaKeyId("0005"));
    }

    [Fact]
    public async Task SendAsync_ShouldRefuseToSendWithAnAuthenticationError_WhenNoKeyIsConfigured()
    {
        var (invoker, inner, _) = Create(new AlpacaOptions());

        var act = () => invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://data.example.test/x"),
            CancellationToken.None);

        (await act.Should().ThrowAsync<MarketDataException>()).Which.Kind.Should().Be(MarketDataErrorKind.Authentication);
        A.CallTo(inner).Where(call => call.Method.Name == "SendAsync").MustNotHaveHappened();
    }
}
