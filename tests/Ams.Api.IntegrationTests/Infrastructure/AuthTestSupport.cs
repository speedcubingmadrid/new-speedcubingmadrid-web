using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ams.Messaging.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ams.Api.IntegrationTests.Infrastructure;

/// <summary>Test <see cref="IEmailTransport"/>: keeps every message in memory so tests can read links and subjects.</summary>
public sealed class CapturingEmailTransport : IEmailTransport
{
    private readonly List<EmailMessage> _sent = [];

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        lock (_sent)
        {
            _sent.Add(message);
        }

        return Task.CompletedTask;
    }

    public IReadOnlyList<EmailMessage> To(string address)
    {
        lock (_sent)
        {
            return _sent.Where(m => m.To.Contains(address)).ToArray();
        }
    }

    /// <summary>Waits (mails are sent by a background queue) until at least <paramref name="count"/> mails reached the address.</summary>
    public async Task<IReadOnlyList<EmailMessage>> WaitAsync(string address, int count = 1)
    {
        for (var i = 0; i < 100; i++)
        {
            var mails = To(address);
            if (mails.Count >= count)
            {
                return mails;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Expected {count} e-mail(s) but found {To(address).Count}.");
    }

    /// <summary>
    /// Waits until exactly one mail to the address matches <paramref name="match"/> and returns it. Use this instead of
    /// <see cref="WaitAsync"/> plus a filter: other mails (confirmation, new-device alert) can arrive first and satisfy a
    /// count before the expected one is delivered.
    /// </summary>
    public async Task<EmailMessage> WaitForAsync(string address, Func<EmailMessage, bool> match)
    {
        for (var i = 0; i < 100; i++)
        {
            var mails = To(address).Where(match).ToArray();
            if (mails.Length > 0)
            {
                return Assert.Single(mails);
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"No matching e-mail; the address has {To(address).Count} other(s).");
    }

    /// <summary>Gives the background queue time to (not) deliver; returns how many mails the address has afterwards.</summary>
    public async Task<int> SettledCountAsync(string address)
    {
        await Task.Delay(400);
        return To(address).Count;
    }

    public static string TokenFrom(EmailMessage message)
    {
        var match = Regex.Match(message.TextBody, @"token=([^\s&]+)");
        Assert.True(match.Success, "No token link in the e-mail");
        return Uri.UnescapeDataString(match.Groups[1].Value);
    }
}

/// <summary>A host derived from the shared fixture with a capturing mail transport and relaxed (configurable) rate limits.</summary>
public sealed class AuthHost : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory;

    public AuthHost(ApiFixture fixture, int authIpPerMinute = 100_000, int forgotPerHour = 100_000)
    {
        Mail = new CapturingEmailTransport();
        _factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Identity:RateLimits:AuthIpPerMinute", authIpPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.UseSetting("Identity:RateLimits:AuthAccountPerMinute", "100000");
            builder.UseSetting("Identity:RateLimits:ForgotPerHour", forgotPerHour.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.ConfigureServices(services =>
            {
                services.RemoveOutboxDispatcher();
                services.RemoveAll<IEmailTransport>();
                services.AddSingleton<IEmailTransport>(Mail);
            });
        });
    }

    private static readonly Lock SharedGate = new();
    private static AuthHost? _shared;

    /// <summary>One long-lived host for all test classes: every extra host runs its own outbox processor and competes for messages.</summary>
    public static AuthHost Shared(ApiFixture fixture)
    {
        lock (SharedGate)
        {
            return _shared ??= new AuthHost(fixture);
        }
    }

    public CapturingEmailTransport Mail { get; }

    public IServiceProvider Services => _factory.Services;

    public static string NewEmail() => $"u{Guid.NewGuid():N}@example.test";

    public const string Password = "correct horse battery staple";

    public ApiClient NewClient() => new(_factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = false,
        AllowAutoRedirect = false,
    }));

    /// <summary>Registers (through the API) and confirms a fresh account; returns its login e-mail.</summary>
    public async Task<string> RegisteredEmailAsync(string firstName = "Ana", string lastName = "García")
    {
        var email = NewEmail();
        using var client = NewClient();
        var response = await client.PostAsync("/api/auth/register", new { firstName, lastName, email, password = Password, altcha = await client.SolveAltchaAsync() });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return email;
    }

    public void Dispose() => _factory.Dispose();
}

/// <summary>HTTP client with a manual cookie jar (the test server is https but <c>CookieContainer</c> would also be fine; this keeps flags inspectable).</summary>
public sealed class ApiClient(HttpClient http) : IDisposable
{
    private readonly Dictionary<string, string> _cookies = [];
    private string? _csrf;

    public IReadOnlyList<string> LastSetCookies { get; private set; } = [];

    public IReadOnlyDictionary<string, string> Cookies => _cookies;

    public string? CsrfToken => _csrf;

    public void SetCsrfToken(string token) => _csrf = token;

    /// <summary>Copies the cookies (and CSRF token) of another client, e.g. to replay a captured session.</summary>
    public ApiClient CloneWithCookies(ApiClient other)
    {
        foreach (var (k, v) in _cookies)
        {
            other._cookies[k] = v;
        }

        other._csrf = _csrf;
        return other;
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null, bool csrf = true, string? csrfOverride = null, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (content is not null)
        {
            request.Content = content;
        }
        else if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (_cookies.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}")));
        }

        var token = csrfOverride ?? (csrf ? _csrf : null);
        if (token is not null)
        {
            request.Headers.Add("X-CSRF-TOKEN", token);
        }

        var response = await http.SendAsync(request);
        LastSetCookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? [.. values] : [];
        foreach (var header in LastSetCookies)
        {
            var pair = header.Split(';', 2)[0];
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            var name = pair[..eq];
            var value = pair[(eq + 1)..];
            if (value.Length == 0 || header.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
            {
                _cookies.Remove(name);
            }
            else
            {
                _cookies[name] = value;
            }
        }

        return response;
    }

    public Task<HttpResponseMessage> GetAsync(string url) => SendAsync(HttpMethod.Get, url);

    public Task<HttpResponseMessage> PostAsync(string url, object? body = null, bool csrf = true) => SendAsync(HttpMethod.Post, url, body ?? new { }, csrf);

    public Task<HttpResponseMessage> PutAsync(string url, object body, bool csrf = true) => SendAsync(HttpMethod.Put, url, body, csrf);

    public Task<HttpResponseMessage> DeleteAsync(string url, bool csrf = true) => SendAsync(HttpMethod.Delete, url, null, csrf);

    /// <summary>Fetches the antiforgery token for the current cookies (call again after signing in).</summary>
    public async Task RefreshCsrfAsync()
    {
        var response = await SendAsync(HttpMethod.Get, "/api/auth/csrf", csrf: false);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        _csrf = doc.RootElement.GetProperty("token").GetString();
    }

    public async Task<string> SolveAltchaAsync()
    {
        var response = await SendAsync(HttpMethod.Get, "/api/altcha/challenge", csrf: false);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var salt = root.GetProperty("salt").GetString()!;
        var challenge = root.GetProperty("challenge").GetString()!;
        for (var number = 0; number <= root.GetProperty("maxnumber").GetInt32(); number++)
        {
            if (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(salt + number))) == challenge)
            {
                var json = JsonSerializer.Serialize(new
                {
                    algorithm = root.GetProperty("algorithm").GetString(),
                    challenge,
                    number,
                    salt,
                    signature = root.GetProperty("signature").GetString(),
                });
                return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
            }
        }

        throw new InvalidOperationException("ALTCHA challenge has no solution");
    }

    public async Task<HttpResponseMessage> LoginAsync(string email, string password, bool rememberMe = false, string? altcha = null, string? returnUrl = null)
    {
        var response = await PostAsync("/api/auth/login", new { email, password, rememberMe, altcha, returnUrl });
        if (response.IsSuccessStatusCode)
        {
            // Keep the login response's Set-Cookie headers visible to tests: the CSRF refresh would overwrite them.
            var loginCookies = LastSetCookies;
            await RefreshCsrfAsync();
            LastSetCookies = loginCookies;
        }

        return response;
    }

    public async Task SignInAsync(string email, string password = AuthHost.Password, bool rememberMe = false)
    {
        var response = await LoginAsync(email, password, rememberMe);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    public void Dispose() => http.Dispose();
}
