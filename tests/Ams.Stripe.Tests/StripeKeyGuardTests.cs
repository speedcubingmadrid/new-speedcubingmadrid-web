using Ams.SharedKernel.Configuration;

namespace Ams.Stripe.Tests;

public class StripeKeyGuardTests
{
    [Theory]
    [InlineData(AppMode.Staging, "sk_test_abc")]
    [InlineData(AppMode.Staging, "rk_test_abc")]
    [InlineData(AppMode.Staging, null)]
    [InlineData(AppMode.Staging, "")]
    [InlineData(AppMode.Production, "sk_live_abc")]
    [InlineData(AppMode.Production, "rk_live_abc")]
    public void Allowed_combinations_pass(AppMode mode, string? key) => Assert.Null(StripeKeyGuard.Check(key, mode));

    [Theory]
    [InlineData(AppMode.Staging, "sk_live_abc")]
    [InlineData(AppMode.Staging, "rk_live_abc")]
    public void Live_key_outside_production_is_refused(AppMode mode, string key) => Assert.NotNull(StripeKeyGuard.Check(key, mode));

    [Fact]
    public void Live_key_outside_production_aborts_startup_validation()
    {
        var services = new ServiceCollection();
        services.AddStripeGateway(Config(("Stripe:SecretKey", "sk_live_abc")));
        using var provider = services.BuildServiceProvider();
        var ex = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<StripeOptions>>().Value);
        Assert.Contains("live key", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Live_key_in_production_is_accepted()
    {
        var services = new ServiceCollection();
        services.AddStripeGateway(Config(("Stripe:SecretKey", "sk_live_abc"), ("App:Mode", "Production")));
        using var provider = services.BuildServiceProvider();
        Assert.Equal("sk_live_abc", provider.GetRequiredService<IOptions<StripeOptions>>().Value.SecretKey);
    }

    [Fact]
    public void Missing_key_is_tolerated_at_startup_and_defaults_apply()
    {
        var services = new ServiceCollection();
        services.AddStripeGateway(Config());
        using var provider = services.BuildServiceProvider();
        var o = provider.GetRequiredService<IOptions<StripeOptions>>().Value;
        Assert.Null(o.SecretKey);
        Assert.Equal("membership_yearly", o.PriceLookupKey);
        Assert.IsAssignableFrom<IStripeGateway>(provider.GetRequiredService<IStripeGateway>());
    }

    [Fact]
    public async Task Real_gateway_without_key_throws_not_configured()
    {
        var services = new ServiceCollection();
        services.AddStripeGateway(Config());
        using var provider = services.BuildServiceProvider();
        var gateway = provider.GetRequiredService<IStripeGateway>();
        await Assert.ThrowsAsync<StripeNotConfiguredException>(() => gateway.GetSubscriptionAsync("sub_x", CancellationToken.None));
        Assert.Throws<StripeNotConfiguredException>(() => gateway.ConstructWebhookEvent("{}", "t=1,v1=x"));
    }

    [Fact]
    public void Invalid_portal_url_is_refused()
    {
        var services = new ServiceCollection();
        services.AddStripeGateway(Config(("Stripe:PortalReturnUrl", "not a url")));
        using var provider = services.BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<StripeOptions>>().Value);
    }

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();
}
