using Ams.SharedKernel.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Ams.Stripe;

public static class StripeServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IStripeGateway"/> (real implementation) and binds <see cref="StripeOptions"/>. A missing secret
    /// key is tolerated at startup (U-04 pending; calls then throw <see cref="StripeNotConfiguredException"/>), a live key
    /// outside <c>App:Mode=Production</c> aborts startup. Tests replace the gateway with <c>Testing.FakeStripeGateway</c>.
    /// </summary>
    public static IServiceCollection AddStripeGateway(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<StripeOptions>()
            .Bind(configuration.GetSection(StripeOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.PriceLookupKey), "Stripe:PriceLookupKey must not be empty.")
            .Validate(o => o.WebhookToleranceSeconds is > 0 and <= 3600, "Stripe:WebhookToleranceSeconds must be between 1 and 3600.")
            .Validate(
                o => string.IsNullOrWhiteSpace(o.PortalReturnUrl) || Uri.TryCreate(o.PortalReturnUrl, UriKind.Absolute, out _),
                "Stripe:PortalReturnUrl must be an absolute URL.")
            .Validate(
                o => StripeKeyGuard.Check(o.SecretKey, ReadMode(configuration)) is null,
                "Stripe:SecretKey is a live key but App:Mode is not Production; use a test key (sk_test_...).")
            .Validate(
                o => !o.Simulator || ReadMode(configuration) != AppMode.Production,
                "Stripe:Simulator must not be enabled when App:Mode is Production.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<StripeGateway>();
        // Dev simulator: one shared in-memory fake whose checkout and portal URLs point to the simulator pages of this API.
        services.TryAddSingleton(sp =>
        {
            var baseUrl = ReadPublicBaseUrl(configuration).TrimEnd('/');
            return new Testing.FakeStripeGateway(sp.GetRequiredService<TimeProvider>())
            {
                CheckoutBaseUrl = baseUrl + "/api/dev/stripe/checkout",
                PortalBaseUrl = baseUrl + "/api/dev/stripe/portal",
                IdNamespace = Guid.NewGuid().ToString("N")[..6] + "_",
            };
        });
        services.TryAddSingleton<IStripeGateway>(sp => sp.GetRequiredService<IOptions<StripeOptions>>().Value.Simulator
            ? sp.GetRequiredService<Testing.FakeStripeGateway>()
            : sp.GetRequiredService<StripeGateway>());
        return services;
    }

    private static string ReadPublicBaseUrl(IConfiguration configuration)
    {
        var options = new AppOptions();
        configuration.GetSection(AppOptions.SectionName).Bind(options);
        return options.PublicBaseUrl;
    }

    private static AppMode ReadMode(IConfiguration configuration)
    {
        var options = new AppOptions();
        configuration.GetSection(AppOptions.SectionName).Bind(options);
        return options.Mode;
    }
}
