using MarqSpec.WheelStrategyDashboard.Providers.Alpaca;

namespace MarqSpec.WheelStrategyDashboard.UnitTests.Providers.Alpaca;

// CONVENTIONS.md §5, §6, §11: misconfiguration fails at startup, HTTPS only, and no value is echoed.
public class AlpacaOptionsValidatorTests
{
    private static readonly string SyntheticKeyId = SyntheticKeys.AlpacaKeyId("KEYID0001");
    private static readonly string SyntheticSecret = SyntheticKeys.AlpacaSecret("never-real-0001");

    private static readonly AlpacaOptionsValidator Validator = new();

    [Fact]
    public void Validate_ShouldSucceed_WhenNoKeyIsConfigured()
    {
        Validator.Validate(null, new AlpacaOptions()).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validate_ShouldSucceed_WhenTheKeyAndSecretAreBothConfigured()
    {
        Validator.Validate(null, new AlpacaOptions { KeyId = SyntheticKeyId, SecretKey = SyntheticSecret })
            .Succeeded.Should().BeTrue();
    }

    public static TheoryData<string, string> OnlyOneOfTheKeyAndSecret => new()
    {
        { SyntheticKeyId, "" },
        { "", SyntheticSecret },
        { SyntheticKeyId, "   " },
    };

    [Theory]
    [MemberData(nameof(OnlyOneOfTheKeyAndSecret))]
    public void Validate_ShouldFail_WhenOnlyOneOfTheKeyAndSecretIsConfigured(string keyId, string secret)
    {
        var result = Validator.Validate(null, new AlpacaOptions { KeyId = keyId, SecretKey = secret });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("Alpaca__KeyId").And.Contain("Alpaca__SecretKey");
    }

    [Fact]
    public void Validate_ShouldNotEchoTheKeyOrSecret_WhenItFails()
    {
        var result = Validator.Validate(null, new AlpacaOptions
        {
            KeyId = SyntheticKeyId,
            SecretKey = SyntheticSecret,
            DataBaseUrl = new Uri("http://data.example.test"),
            StockFeed = "nonsense",
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().NotContain(SyntheticKeyId).And.NotContain(SyntheticSecret);
    }

    [Theory]
    [InlineData("http://data.alpaca.markets")]
    [InlineData("ftp://data.alpaca.markets")]
    public void Validate_ShouldFail_WhenTheDataUrlIsNotHttps(string url)
    {
        Validator.Validate(null, new AlpacaOptions { DataBaseUrl = new Uri(url) }).Failed.Should().BeTrue();
    }

    [Fact]
    public void Validate_ShouldFail_WhenTheTradingUrlIsNotHttps()
    {
        Validator.Validate(null, new AlpacaOptions { TradingBaseUrl = new Uri("http://paper-api.alpaca.markets") })
            .Failed.Should().BeTrue();
    }

    [Fact]
    public void Validate_ShouldFail_WhenAUrlIsRelative()
    {
        Validator.Validate(null, new AlpacaOptions { DataBaseUrl = new Uri("/v2", UriKind.Relative) })
            .Failed.Should().BeTrue();
    }

    [Theory]
    [InlineData("iex", "indicative")]
    [InlineData("sip", "opra")]
    [InlineData("delayed_sip", "indicative")]
    public void Validate_ShouldSucceed_WhenTheFeedsAreAlpacas(string stockFeed, string optionFeed)
    {
        Validator.Validate(null, new AlpacaOptions { StockFeed = stockFeed, OptionFeed = optionFeed })
            .Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData("IEX", "indicative")]
    [InlineData("otc", "indicative")]
    [InlineData("iex", "opra ")]
    [InlineData("iex", "")]
    public void Validate_ShouldFail_WhenAFeedIsNotOneAlpacaServes(string stockFeed, string optionFeed)
    {
        Validator.Validate(null, new AlpacaOptions { StockFeed = stockFeed, OptionFeed = optionFeed })
            .Failed.Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(121)]
    public void Validate_ShouldFail_WhenTheAttemptTimeoutIsOutOfRange(int seconds)
    {
        Validator.Validate(null, new AlpacaOptions { AttemptTimeout = TimeSpan.FromSeconds(seconds) })
            .Failed.Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(31)]
    public void Validate_ShouldFail_WhenTheRetryDelayIsOutOfRange(int seconds)
    {
        Validator.Validate(null, new AlpacaOptions { RetryDelay = TimeSpan.FromSeconds(seconds) })
            .Failed.Should().BeTrue();
    }
}

public class AlpacaOptionsTests
{
    [Fact]
    public void ToString_ShouldRedactTheKeyAndSecret_WhenBothAreConfigured()
    {
        var keyId = SyntheticKeys.AlpacaKeyId("KEYID0002");
        var secret = SyntheticKeys.AlpacaSecret("0002");
        var options = new AlpacaOptions { KeyId = keyId, SecretKey = secret };

        options.ToString().Should().NotContain(keyId).And.NotContain(secret);
    }

    [Theory]
    [InlineData("PKSYNTHETIC", "secret", true)]
    [InlineData("PKSYNTHETIC", "", false)]
    [InlineData("", "", false)]
    [InlineData(" ", " ", false)]
    public void HasCredentials_ShouldBeTrueOnlyWithBoth_WhenTheKeyAndSecretAreRead(string keyId, string secret, bool expected)
    {
        new AlpacaOptions { KeyId = keyId, SecretKey = secret }.HasCredentials.Should().Be(expected);
    }

    [Fact]
    public void Defaults_ShouldPointAtThePaperTradingHostAndTheFreeFeeds_WhenNothingIsConfigured()
    {
        var options = new AlpacaOptions();

        options.Should().BeEquivalentTo(new
        {
            DataBaseUrl = new Uri("https://data.alpaca.markets"),
            TradingBaseUrl = new Uri("https://paper-api.alpaca.markets"),
            StockFeed = "iex",
            OptionFeed = "indicative",
        });
    }
}
