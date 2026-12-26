using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;

namespace Ams.Wca;

public static class WcaServiceCollectionExtensions
{
    /// <summary>Name of the typed <see cref="HttpClient"/> (lets tests swap the primary handler).</summary>
    public const string HttpClientName = "Ams.Wca";

    public static IServiceCollection AddWcaClient(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<WcaOptions>()
            .Bind(configuration.GetSection(WcaOptions.SectionName))
            .Validate(o => Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out _), "Wca:BaseUrl must be an absolute URL.")
            .ValidateOnStart();

        services.TryAddSingleton<MadridDetector>();
        services.TryAddSingleton(sp => new WcaRateLimiter(sp.GetRequiredService<IOptions<WcaOptions>>().Value.MinRequestInterval));
        services.TryAddTransient<RateLimitingHandler>();

        var builder = services.AddHttpClient<IWcaClient, WcaClient>(HttpClientName, (sp, http) =>
        {
            var o = sp.GetRequiredService<IOptions<WcaOptions>>().Value;
            http.BaseAddress = new Uri(o.BaseUrl.EndsWith('/') ? o.BaseUrl : o.BaseUrl + "/");
            http.DefaultRequestHeaders.UserAgent.ParseAdd(o.UserAgent);
            http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            http.Timeout = Timeout.InfiniteTimeSpan; // the resilience pipeline owns timeouts
        });

        // Order matters: resilience first (outer), rate limiter inside, so every retry also respects 1 req/s.
        builder.AddStandardResilienceHandler().Configure((resilience, sp) =>
        {
            var o = sp.GetRequiredService<IOptions<WcaOptions>>().Value;
            var time = sp.GetService<TimeProvider>() ?? TimeProvider.System;

            resilience.TotalRequestTimeout.Timeout = o.TotalTimeout;
            resilience.AttemptTimeout.Timeout = o.AttemptTimeout;
            resilience.Retry.MaxRetryAttempts = o.EffectiveRetryDelays.Length;
            resilience.Retry.BackoffType = DelayBackoffType.Constant;
            resilience.Retry.UseJitter = false;
            resilience.Retry.ShouldHandle = args => ValueTask.FromResult(
                args.Outcome.Exception is HttpRequestException
                || args.Outcome.Result is { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout or >= HttpStatusCode.InternalServerError });
            resilience.Retry.DelayGenerator = args => new ValueTask<TimeSpan?>(
                WcaRetryDelay.Compute(o, args.AttemptNumber, args.Outcome.Result?.Headers.RetryAfter, time.GetUtcNow()));
            resilience.CircuitBreaker.SamplingDuration = o.AttemptTimeout * 2;
        });
        builder.AddHttpMessageHandler<RateLimitingHandler>();

        return services;
    }

    /// <summary>
    /// The WCA sign-in client (<c>Wca:OAuth</c>). With <c>Simulator=true</c> the fake is registered as a singleton (local development);
    /// the host must refuse the simulator in Production.
    /// </summary>
    public static IServiceCollection AddWcaOAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<WcaOAuthOptions>()
            .Bind(configuration.GetSection(WcaOAuthOptions.SectionName))
            .Validate(o => Uri.TryCreate(o.AuthorizeUrl, UriKind.Absolute, out _) && Uri.TryCreate(o.TokenUrl, UriKind.Absolute, out _) && Uri.TryCreate(o.MeUrl, UriKind.Absolute, out _), "Wca:OAuth URLs must be absolute.")
            .Validate(o => o.Simulator || string.IsNullOrWhiteSpace(o.ClientId) || !string.IsNullOrWhiteSpace(o.ClientSecret), "Wca:OAuth:ClientSecret is required with a ClientId.")
            .ValidateOnStart();

        if (configuration.GetValue<bool>(WcaOAuthOptions.SectionName + ":Simulator"))
        {
            services.TryAddSingleton<Testing.FakeWcaOAuthClient>();
            services.TryAddSingleton<IWcaOAuthClient>(sp => sp.GetRequiredService<Testing.FakeWcaOAuthClient>());
            return services;
        }

        services.AddHttpClient<IWcaOAuthClient, WcaOAuthClient>(HttpClientName + ".OAuth", (sp, http) =>
        {
            var o = sp.GetRequiredService<IOptions<WcaOptions>>().Value;
            http.DefaultRequestHeaders.UserAgent.ParseAdd(o.UserAgent);
            http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            http.Timeout = TimeSpan.FromSeconds(15);
        });
        return services;
    }
}
