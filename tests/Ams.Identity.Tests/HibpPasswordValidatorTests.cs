using Ams.Identity.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Identity.Tests;

public class HibpPasswordValidatorTests
{
    // SHA-1("password") = 5BAA61E4C9B93F3F0682250B6CF8331B7EE68FD8
    private const string Prefix = "5BAA6";
    private const string Suffix = "1E4C9B93F3F0682250B6CF8331B7EE68FD8";

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return await respond(request, cancellationToken);
        }
    }

    private sealed class CapturingLogger : ILogger<HibpPasswordValidator>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception) + exception));
    }

    private static HttpResponseMessage Ok(string body) => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) };

    private static (HibpPasswordValidator Validator, StubHandler Handler, CapturingLogger Logger) Create(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond,
        Action<HibpOptions>? configure = null)
    {
        var handler = new StubHandler(respond);
        var settings = new HibpOptions { BaseUrl = "https://hibp.test", Timeout = TimeSpan.FromSeconds(2) };
        configure?.Invoke(settings);
        var logger = new CapturingLogger();
        return (new HibpPasswordValidator(new HttpClient(handler), Options.Create(settings), logger), handler, logger);
    }

    private static Task<Microsoft.AspNetCore.Identity.IdentityResult> Validate(HibpPasswordValidator validator, string? password) =>
        validator.ValidateAsync(null!, new ApplicationCredential(), password);

    [Fact]
    public async Task Breached_password_is_rejected_and_only_the_prefix_is_sent()
    {
        var (validator, handler, _) = Create((_, _) => Task.FromResult(Ok($"0018A45C4D1DEF81644B54AB7F969B88D65:3\r\n{Suffix}:9545824\r\nFFFFF0000000000000000000000000000AA:0")));

        var result = await Validate(validator, "password");

        Assert.False(result.Succeeded);
        Assert.Equal(HibpPasswordValidator.ErrorCode, Assert.Single(result.Errors).Code);
        var request = Assert.Single(handler.Requests);
        Assert.Equal($"https://hibp.test/range/{Prefix}", request.RequestUri!.ToString());
        Assert.Equal("true", Assert.Single(request.Headers.GetValues("Add-Padding")));
        Assert.DoesNotContain(Suffix, request.RequestUri.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Password_not_in_the_range_is_accepted()
    {
        var (validator, _, _) = Create((_, _) => Task.FromResult(Ok("0018A45C4D1DEF81644B54AB7F969B88D65:3\r\n011053FD0102E94D6AE2F8B83D76FAF94F6:1")));

        Assert.True((await Validate(validator, "password")).Succeeded);
    }

    [Fact]
    public async Task Padding_lines_with_count_zero_are_not_a_match()
    {
        var (validator, _, _) = Create((_, _) => Task.FromResult(Ok($"{Suffix}:0\r\n0018A45C4D1DEF81644B54AB7F969B88D65:3")));

        Assert.True((await Validate(validator, "password")).Succeeded);
    }

    [Fact]
    public async Task Match_is_case_insensitive()
    {
        var (validator, _, _) = Create((_, _) => Task.FromResult(Ok($"{Suffix.ToLowerInvariant()}:12")));

        Assert.False((await Validate(validator, "password")).Succeeded);
    }

    [Fact]
    public async Task Timeout_fails_open_and_logs_a_warning_without_password_data()
    {
        var (validator, _, logger) = Create(
            async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return Ok(string.Empty);
            },
            o => o.Timeout = TimeSpan.FromMilliseconds(100));

        var result = await Validate(validator, "password");

        Assert.True(result.Succeeded);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.DoesNotContain("password", entry.Message.Replace("password check", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Prefix, entry.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Server_error_and_network_failure_fail_open()
    {
        var (serverError, _, _) = Create((_, _) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)));
        var (network, _, _) = Create((_, _) => throw new HttpRequestException("boom"));

        Assert.True((await Validate(serverError, "password")).Succeeded);
        Assert.True((await Validate(network, "password")).Succeeded);
    }

    [Fact]
    public async Task Disabled_never_calls_the_api()
    {
        var (validator, handler, _) = Create((_, _) => Task.FromResult(Ok($"{Suffix}:1")), o => o.Enabled = false);

        Assert.True((await Validate(validator, "password")).Succeeded);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Empty_password_is_left_to_the_other_validators()
    {
        var (validator, handler, _) = Create((_, _) => Task.FromResult(Ok(string.Empty)));

        Assert.True((await Validate(validator, null)).Succeeded);
        Assert.Empty(handler.Requests);
    }
}
