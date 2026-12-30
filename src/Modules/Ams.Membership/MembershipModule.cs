using Ams.Membership.Application;
using Ams.Membership.Contracts;
using Ams.Membership.Endpoints;
using Ams.Membership.Infrastructure;
using Ams.Membership.Registration;
using Ams.SharedKernel.Persistence;
using Ams.Stripe;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Membership;

/// <summary>Composition entry points of the Membership module; the only public types besides <c>Contracts</c>.</summary>
public static class MembershipModule
{
    public static IServiceCollection AddMembershipModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleDbContext<MembershipDbContext>(MembershipDbContext.Schema);
        services.AddStripeGateway(configuration);
        services.AddScoped<IMembershipApi, MembershipService>();
        services.AddScoped<RegistrationOrchestrator>();
        services.AddScoped<Billing.StripeWebhookProcessor>();
        services.Configure<Notifications.MembershipMailOptions>(configuration.GetSection(Notifications.MembershipMailOptions.SectionName));
        services.AddScoped<Notifications.MembershipMailer>();
        services.AddScoped<Billing.GuardianPayerCheck>();
        services.AddScoped<Billing.MembershipExpiryService>();
        services.AddScoped<Billing.MembershipReminderService>();
        services.AddScoped<Billing.MembersGroupSync>();
        Ams.Google.GoogleServiceCollectionExtensions.AddGoogleIntegration(services, configuration);
        services.AddScoped<IMembershipJobs, Billing.MembershipJobsRunner>();
        Join.JoinEndpoints.AddMembershipJoin(services, configuration);
        Admin.AdminMemberEndpoints.AddMembershipAdmin(services);
        services.Configure<Admin.ReportOptions>(configuration.GetSection(Admin.ReportOptions.SectionName));
        PublicList.PublicMembersEndpoint.AddPublicMembers(services);
        SelfService.SelfServiceEndpoints.AddSelfService(services);
        Documents.MemberDocumentEndpoints.AddMemberDocuments(services, configuration);
        Privacy.PrivacyEndpoints.AddPrivacy(services, configuration);
        return services;
    }

    public static IEndpointRouteBuilder MapMembershipEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        RegistrationEndpoints.Map(endpoints);
        Billing.StripeWebhookEndpoint.Map(endpoints);
        Simulator.StripeSimulatorEndpoints.Map(endpoints);
        Join.JoinEndpoints.MapJoin(endpoints);
        Status.StatusEndpoints.MapStatus(endpoints);
        SelfService.SelfServiceEndpoints.Map(endpoints);
        Documents.MemberDocumentEndpoints.Map(endpoints);
        Admin.AdminMemberEndpoints.Map(endpoints);
        PublicList.PublicMembersEndpoint.Map(endpoints);
        Privacy.PrivacyEndpoints.Map(endpoints);
        return MembershipEndpoints.Map(endpoints);
    }
}
