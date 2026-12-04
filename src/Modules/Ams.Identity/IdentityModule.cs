using Ams.Identity.Admin;
using Ams.Identity.Auth;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Identity;

/// <summary>Composition entry points of the Identity module; the only public types besides <c>Contracts</c>.</summary>
public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleDbContext<IdentityDbContext>(IdentityDbContext.Schema);
        services.AddScoped<UsernameAllocator>();
        services.AddIdentityCredentials(configuration);

        services.AddIdentityAuth(configuration);
        services.AddScoped<Contracts.IIdentityPrivacyApi, Privacy.IdentityPrivacyService>();
        return services;
    }

    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        AdminEndpoints.Map(endpoints);
        return AuthEndpoints.Map(endpoints);
    }

    /// <summary>Adds authentication, rate limiting and the CSRF check to the pipeline. Call after forwarded headers and before endpoints.</summary>
    public static IApplicationBuilder UseIdentity(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseIdentityAuth();
    }

    /// <summary>ASP.NET Identity Core over the credentials table: hashing, lockout, password policy, HIBP (M2.1/M2.3).</summary>
    internal static IServiceCollection AddIdentityCredentials(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PasswordHasherOptions>(o => o.IterationCount = 210_000);

        services.AddOptions<HibpOptions>()
            .Bind(configuration.GetSection(HibpOptions.SectionName))
            .Validate(o => Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out _), "Identity:Hibp:BaseUrl must be an absolute URL.")
            .Validate(o => o.Timeout > TimeSpan.Zero, "Identity:Hibp:Timeout must be positive.")
            .ValidateOnStart();

        services
            .AddIdentityCore<ApplicationCredential>(options =>
            {
                options.Password.RequiredLength = 12;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequiredUniqueChars = 1;

                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);

                options.SignIn.RequireConfirmedEmail = false;
                // The login e-mail is the user name, so uniqueness is enforced by the user-name validator and the
                // unique index; the e-mail lookup of RequireUniqueEmail would query an aliased (unmapped) property.
                options.User.RequireUniqueEmail = false;
                options.User.AllowedUserNameCharacters = string.Empty;
            })
            .AddEntityFrameworkStores<IdentityDbContext>();

        services.AddTransient<IPasswordValidator<ApplicationCredential>, PasswordMaxLengthValidator>();
        services.AddHttpClient<HibpPasswordValidator>();
        services.AddTransient<IPasswordValidator<ApplicationCredential>>(sp => sp.GetRequiredService<HibpPasswordValidator>());
        return services;
    }
}
