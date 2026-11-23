using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ams.Identity.Tests;

public class IdentityOptionsTests
{
    private sealed class FixedHandler(string body) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private static ServiceProvider Build(Dictionary<string, string?>? settings = null, FixedHandler? handler = null)
    {
        var values = new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "Host=localhost;Database=unused" };
        foreach (var pair in settings ?? [])
        {
            values[pair.Key] = pair.Value;
        }

        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddSingleton<IConfiguration>(config);
        services.AddModuleDbContext<IdentityDbContext>(IdentityDbContext.Schema);
        services.AddIdentityCredentials(config);
        if (handler is not null)
        {
            services.AddHttpClient<HibpPasswordValidator>().ConfigurePrimaryHttpMessageHandler(() => handler);
        }

        return services.BuildServiceProvider();
    }

    private static async Task<IdentityResult> ValidateAll(IServiceProvider sp, string password)
    {
        await using var scope = sp.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationCredential>>();
        var errors = new List<IdentityError>();
        foreach (var validator in manager.PasswordValidators)
        {
            var result = await validator.ValidateAsync(manager, new ApplicationCredential(), password);
            errors.AddRange(result.Errors);
        }

        return errors.Count == 0 ? IdentityResult.Success : IdentityResult.Failed([.. errors]);
    }

    [Fact]
    public void Identity_options_follow_the_security_policy()
    {
        using var sp = Build();
        var o = sp.GetRequiredService<IOptions<IdentityOptions>>().Value;

        Assert.Equal(12, o.Password.RequiredLength);
        Assert.False(o.Password.RequireDigit);
        Assert.False(o.Password.RequireLowercase);
        Assert.False(o.Password.RequireUppercase);
        Assert.False(o.Password.RequireNonAlphanumeric);
        Assert.Equal(5, o.Lockout.MaxFailedAccessAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), o.Lockout.DefaultLockoutTimeSpan);
        Assert.True(o.Lockout.AllowedForNewUsers);
        Assert.False(o.SignIn.RequireConfirmedEmail);
    }

    [Fact]
    public void Password_hasher_uses_210000_pbkdf2_iterations()
    {
        using var sp = Build();
        Assert.Equal(210_000, sp.GetRequiredService<IOptions<PasswordHasherOptions>>().Value.IterationCount);

        var hash = sp.GetRequiredService<IPasswordHasher<ApplicationCredential>>().HashPassword(new ApplicationCredential(), "correct horse battery");
        var bytes = Convert.FromBase64String(hash);

        Assert.Equal(0x01, bytes[0]); // format marker V3
        var iterations = (bytes[5] << 24) | (bytes[6] << 16) | (bytes[7] << 8) | bytes[8];
        Assert.Equal(210_000, iterations);
    }

    [Theory]
    [InlineData("short-pass1", false)] // 11 chars
    [InlineData("exactly12char", true)]
    [InlineData("alllowercaseletters", true)] // no composition rules
    public async Task Minimum_length_is_12_without_composition_rules(string password, bool valid)
    {
        using var sp = Build(new() { ["Identity:Hibp:Enabled"] = "false" });
        var result = await ValidateAll(sp, password);

        Assert.Equal(valid, result.Succeeded);
        if (!valid)
        {
            Assert.Contains(result.Errors, e => e.Code == "PasswordTooShort");
        }
    }

    [Fact]
    public async Task Maximum_length_is_128()
    {
        using var sp = Build(new() { ["Identity:Hibp:Enabled"] = "false" });

        Assert.True((await ValidateAll(sp, new string('a', 128))).Succeeded);
        var tooLong = await ValidateAll(sp, new string('a', 129));
        Assert.Contains(tooLong.Errors, e => e.Code == "PasswordTooLong");
    }

    [Fact]
    public void Hibp_is_enabled_by_default_and_configurable()
    {
        using var defaults = Build();
        var d = defaults.GetRequiredService<IOptions<HibpOptions>>().Value;
        Assert.True(d.Enabled);
        Assert.Equal("https://api.pwnedpasswords.com", d.BaseUrl);
        Assert.Equal(TimeSpan.FromSeconds(2), d.Timeout);

        using var custom = Build(new() { ["Identity:Hibp:Enabled"] = "false", ["Identity:Hibp:BaseUrl"] = "http://localhost:9999" });
        var c = custom.GetRequiredService<IOptions<HibpOptions>>().Value;
        Assert.False(c.Enabled);
        Assert.Equal("http://localhost:9999", c.BaseUrl);
    }

    [Fact]
    public async Task Hibp_validator_is_part_of_the_password_pipeline()
    {
        // SHA-1("password") suffix: the stub says it is breached.
        var handler = new FixedHandler("1E4C9B93F3F0682250B6CF8331B7EE68FD8:100");
        using var sp = Build(handler: handler);

        var result = await ValidateAll(sp, "password");

        Assert.Equal(1, handler.Calls);
        Assert.Contains(result.Errors, e => e.Code == HibpPasswordValidator.ErrorCode);
    }
}
