using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ams.Google;

public static class GoogleServiceCollectionExtensions
{
    /// <summary>
    /// Binds <see cref="GoogleOptions"/> and registers the service account token source, <see cref="IGoogleDirectory"/> and <see cref="IGmailClient"/>.
    /// Safe to call from several modules. Missing settings are tolerated at startup: calls then throw <see cref="GoogleApiException"/>.
    /// </summary>
    public static IServiceCollection AddGoogleIntegration(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (services.Any(d => d.ServiceType == typeof(IGoogleDirectory)))
        {
            return services;
        }

        services.AddOptions<GoogleOptions>()
            .Bind(configuration.GetSection(GoogleOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.HostedDomain) && !o.HostedDomain.Contains('@', StringComparison.Ordinal), "Google:HostedDomain must be a domain name.")
            .Validate(o => o.BoardGroup.Contains('@', StringComparison.Ordinal) && o.ContentEditorGroup.Contains('@', StringComparison.Ordinal), "Google:BoardGroup and Google:ContentEditorGroup must be e-mail addresses.")
            .Validate(o => o.MembersGroupProduction.Contains('@', StringComparison.Ordinal) && o.MembersGroupStaging.Contains('@', StringComparison.Ordinal), "Google:MembersGroupProduction and Google:MembersGroupStaging must be e-mail addresses.")
            .Validate(o => !string.Equals(o.MembersGroupStaging.Trim(), GoogleOptions.ProductionMembersGroup, StringComparison.OrdinalIgnoreCase), "Google:MembersGroupStaging cannot be the production members' group.")
            .Validate(o => o.AdminSubject.Contains('@', StringComparison.Ordinal), "Google:AdminSubject must be an e-mail address.")
            .Validate(o => Uri.TryCreate(o.DirectoryBaseUrl, UriKind.Absolute, out _), "Google:DirectoryBaseUrl must be an absolute URL.")
            .Validate(o => Uri.TryCreate(o.GmailBaseUrl, UriKind.Absolute, out _), "Google:GmailBaseUrl must be an absolute URL.")
            .Validate(o => Uri.TryCreate(o.DriveBaseUrl, UriKind.Absolute, out _), "Google:DriveBaseUrl must be an absolute URL.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient(ServiceAccountTokenSource.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(10));
        services.TryAddSingleton<IGoogleAccessTokenSource, ServiceAccountTokenSource>();
        services.TryAddSingleton<IGoogleDirectory, GoogleDirectory>();
        services.TryAddSingleton<IGmailClient, GmailClient>();
        services.TryAddSingleton<IGoogleGroupMembers, GoogleGroupMembers>();
        services.AddHttpClient(GoogleDrive.DriveHttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60));
        services.TryAddSingleton<IGoogleDrive, GoogleDrive>();
        return services;
    }
}
