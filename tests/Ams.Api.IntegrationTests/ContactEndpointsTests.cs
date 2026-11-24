using System.Net;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Messaging.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ams.Api.IntegrationTests;

/// <summary>M1.9: <c>POST /api/contact</c>.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class ContactEndpointsTests(ApiFixture fixture) : IDisposable
{
    private const string Board = "junta-test@example.test";

    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }
    }

    private (ApiClient Client, CapturingEmailTransport Mail) NewHost(int perHour = 100_000)
    {
        var mail = new CapturingEmailTransport();
        var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Contact:To", Board);
            builder.UseSetting("Contact:RateLimitPerHour", perHour.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.ConfigureServices(services =>
            {
                services.RemoveOutboxDispatcher();
                services.RemoveAll<IEmailTransport>();
                services.AddSingleton<IEmailTransport>(mail);
            });
        });
        var client = new ApiClient(factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false,
            AllowAutoRedirect = false,
        }));
        _disposables.Add(client);
        _disposables.Add(factory);
        return (client, mail);
    }

    private static string Sender() => $"c{Guid.NewGuid():N}@example.test";

    private static async Task<object> Valid(ApiClient client, string? email = null, string message = "Hola, quiero saber cómo hacerme socio.") => new
    {
        name = "Ana García",
        email = email ?? Sender(),
        subject = "Socios",
        message,
        acceptPolicy = true,
        altcha = await client.SolveAltchaAsync(),
    };

    private static async Task<string> ErrorCode(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var json = await ApiClient.JsonAsync(response);
        return json.GetProperty("errors").GetProperty(field)[0].GetString()!;
    }

    [Fact]
    public async Task A_valid_message_goes_to_the_board_with_reply_to_and_a_copy_to_the_sender()
    {
        var (client, mail) = NewHost();
        var sender = Sender();

        // Anonymous: no CSRF token, no cookies.
        var response = await client.SendAsync(HttpMethod.Post, "/api/contact", await Valid(client, sender, "Hola, quiero saber cómo hacerme socio."), csrf: false);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("sent", (await ApiClient.JsonAsync(response)).GetProperty("status").GetString());

        var toBoard = Assert.Single(mail.To(Board));
        Assert.Equal(sender, toBoard.ReplyTo);
        Assert.Equal("[Contacto web] Socios", toBoard.Subject);
        Assert.Contains("Hola, quiero saber", toBoard.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Hola, quiero saber cómo hacerme socio.", toBoard.TextBody, StringComparison.Ordinal);
        Assert.Contains("Ana García", toBoard.TextBody, StringComparison.Ordinal);
        Assert.Contains(sender, toBoard.TextBody, StringComparison.Ordinal);

        var copy = Assert.Single(mail.To(sender));
        Assert.Null(copy.ReplyTo);
        Assert.Contains("Hola, quiero saber cómo hacerme socio.", copy.TextBody, StringComparison.Ordinal);
        Assert.Contains("Ana García", copy.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain(Board, copy.To);
    }

    [Fact]
    public async Task Line_breaks_in_the_name_cannot_inject_lines()
    {
        var (client, mail) = NewHost();
        var sender = Sender();
        var body = new { name = "Ana\r\nBcc: x@example.test", email = sender, subject = "General", message = "Mensaje de prueba largo.", acceptPolicy = true, altcha = await client.SolveAltchaAsync() };

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/contact", body, csrf: false)).StatusCode);

        var text = Assert.Single(mail.To(Board)).TextBody;
        Assert.Contains("Nombre: Ana  Bcc: x@example.test", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\nBcc:", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validation_returns_codes_per_field_and_sends_nothing()
    {
        var (client, mail) = NewHost();
        var response = await client.PostAsync("/api/contact", new
        {
            name = " ",
            email = "no-es-un-correo",
            subject = "Spam",
            message = "corto",
            acceptPolicy = false,
            altcha = "ignored",
        }, csrf: false);

        Assert.Equal("name_required", await ErrorCode(response, "name"));
        var errors = (await ApiClient.JsonAsync(response)).GetProperty("errors");
        Assert.Equal("email_invalid", errors.GetProperty("email")[0].GetString());
        Assert.Equal("subject_invalid", errors.GetProperty("subject")[0].GetString());
        Assert.Equal("message_too_short", errors.GetProperty("message")[0].GetString());
        Assert.Equal("accept_policy_required", errors.GetProperty("acceptPolicy")[0].GetString());
        Assert.False(errors.TryGetProperty("altcha", out _)); // not verified (and not burned) while the fields are wrong
        Assert.Equal(0, await mail.SettledCountAsync(Board));
    }

    [Theory]
    [InlineData(9, "message_too_short")]
    [InlineData(5001, "message_too_long")]
    public async Task Message_length_limits(int length, string code)
    {
        var (client, _) = NewHost();
        var body = new { name = "Ana", email = Sender(), subject = "Otro", message = new string('a', length), acceptPolicy = true, altcha = "x" };
        Assert.Equal(code, await ErrorCode(await client.PostAsync("/api/contact", body, csrf: false), "message"));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(5000)]
    public async Task Message_length_limits_are_inclusive(int length)
    {
        var (client, mail) = NewHost();
        var sender = Sender();
        var body = new { name = "Ana", email = sender, subject = "Otro", message = new string('a', length), acceptPolicy = true, altcha = await client.SolveAltchaAsync() };
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/contact", body, csrf: false)).StatusCode);
        Assert.Single(mail.To(sender));
    }

    [Fact]
    public async Task Altcha_is_required_and_each_solution_works_once()
    {
        var (client, mail) = NewHost();
        var sender = Sender();

        var missing = new { name = "Ana", email = sender, subject = "Liga", message = "Mensaje de prueba largo.", acceptPolicy = true };
        Assert.Equal("altcha_invalid", await ErrorCode(await client.PostAsync("/api/contact", missing, csrf: false), "altcha"));

        var garbage = new { name = "Ana", email = sender, subject = "Liga", message = "Mensaje de prueba largo.", acceptPolicy = true, altcha = "e30=" };
        Assert.Equal("altcha_invalid", await ErrorCode(await client.PostAsync("/api/contact", garbage, csrf: false), "altcha"));
        Assert.Equal(0, await mail.SettledCountAsync(sender));

        var solved = await client.SolveAltchaAsync();
        var body = new { name = "Ana", email = sender, subject = "Liga", message = "Mensaje de prueba largo.", acceptPolicy = true, altcha = solved };
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/contact", body, csrf: false)).StatusCode);
        Assert.Equal("altcha_invalid", await ErrorCode(await client.PostAsync("/api/contact", body, csrf: false), "altcha"));
        Assert.Single(mail.To(sender));
    }

    [Fact]
    public async Task Requests_are_rate_limited_per_ip()
    {
        var (client, mail) = NewHost(perHour: 2);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/contact", await Valid(client), csrf: false)).StatusCode);
        }

        var limited = await client.PostAsync("/api/contact", await Valid(client), csrf: false);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("rate_limited", (await ApiClient.JsonAsync(limited)).GetProperty("code").GetString());
        Assert.NotNull(limited.Headers.RetryAfter);
        Assert.Equal(2, mail.To(Board).Count);
    }

    [Fact]
    public async Task Default_rate_limit_is_five_per_hour()
    {
        var (client, _) = NewHost(perHour: 5);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/contact", await Valid(client), csrf: false)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsync("/api/contact", await Valid(client), csrf: false)).StatusCode);
    }

    [Fact]
    public async Task Nothing_is_stored_in_the_database()
    {
        var (client, _) = NewHost();
        var marker = "marcador-" + Guid.NewGuid().ToString("N");
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/contact", await Valid(client, message: "Mensaje con " + marker), csrf: false)).StatusCode);

        await using var connection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT count(*) FROM audit.audit_log WHERE data::text LIKE @m OR action LIKE '%contact%'", connection);
        command.Parameters.AddWithValue("m", "%" + marker + "%");
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
    }
}
