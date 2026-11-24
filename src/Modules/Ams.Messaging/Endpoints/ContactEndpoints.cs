using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ams.Messaging.Endpoints;

/// <summary>Section <c>Contact</c> (env <c>Contact__To</c>, <c>Contact__RateLimitPerHour</c>).</summary>
internal sealed class ContactOptions
{
    public const string SectionName = "Contact";

    /// <summary>Where contact messages go: the board's notifications group.</summary>
    public string To { get; set; } = "notificaciones-web@speedcubingmadrid.org";

    /// <summary>Submissions per client IP per hour.</summary>
    public int RateLimitPerHour { get; set; } = 5;
}

internal sealed record ContactBody(
    string Name = "",
    string Email = "",
    string Subject = "",
    string Message = "",
    bool AcceptPolicy = false,
    string? Altcha = null);

internal sealed record ContactResponse(string Status);

/// <summary>
/// <c>POST /api/contact</c> (M1.9): anonymous, ALTCHA, 5 per hour per IP. The message is queued (<see cref="IEmailService"/>)
/// for the board with the sender as Reply-To, plus a copy to the sender. The queue keeps the mails encrypted in
/// <c>messaging.email_log</c>; once sent, the row keeps no subject or model. The message text is never logged.
/// </summary>
internal static partial class ContactEndpoints
{
    public const string RateLimitPolicy = "contact";
    public const int MessageMinLength = 10;
    public const int MessageMaxLength = 5000;
    public const int NameMaxLength = 100;
    public const int EmailMaxLength = 254;

    public static readonly IReadOnlyList<string> Subjects = ["General", "Socios", "Liga", "Competiciones", "Otro"];

    [GeneratedRegex(@"^[^@\s]+@[^@\s.]+(\.[^@\s.]+)+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex EmailPattern();

    public static IServiceCollection AddContact(this IServiceCollection services)
    {
        services.AddOptions<ContactOptions>().BindConfiguration(ContactOptions.SectionName);
        services.AddRateLimiter(options => options.AddPolicy(RateLimitPolicy, http =>
            RateLimitPartition.GetFixedWindowLimiter(
                "contact:" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(1, http.RequestServices.GetRequiredService<IOptions<ContactOptions>>().Value.RateLimitPerHour),
                    Window = TimeSpan.FromHours(1),
                    QueueLimit = 0,
                })));
        return services;
    }

    public static IEndpointRouteBuilder MapContact(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/contact", Send).RequireRateLimiting(RateLimitPolicy);
        return endpoints;
    }

    private static async Task<IResult> Send(
        ContactBody? body,
        IAltchaService altcha,
        IEmailService emails,
        IOptions<ContactOptions> options,
        HttpContext http,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var errors = Validate(body);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // Checked after the fields so a typo does not burn the one-use ALTCHA solution.
        if (!altcha.Verify(body!.Altcha))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["altcha"] = ["altcha_invalid"] });
        }

        var name = Clean(body.Name);
        var email = body.Email.Trim().ToLowerInvariant();
        var message = body.Message.Trim().Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        await emails.EnqueueAsync(
            new TemplatedEmail(
                "contact/board",
                [options.Value.To],
                "[Contacto web] {{ subject }}",
                new Dictionary<string, object?> { ["name"] = name, ["email"] = email, ["subject"] = body.Subject, ["message"] = message },
                Category: "contact",
                ReplyTo: email),
            ct);
        await emails.EnqueueAsync(
            new TemplatedEmail(
                "contact/copy",
                [email],
                "Hemos recibido tu mensaje - Asociación Madrileña de Speedcubing",
                new Dictionary<string, object?> { ["name"] = name, ["subject"] = body.Subject, ["message"] = message },
                Category: "contact"),
            ct);

        return TypedResults.Json(new ContactResponse("sent"), statusCode: StatusCodes.Status202Accepted);
    }

    private static Dictionary<string, string[]> Validate(ContactBody? body)
    {
        var errors = new Dictionary<string, string[]>();
        if (body is null)
        {
            errors["body"] = ["body_required"];
            return errors;
        }

        var name = Clean(body.Name);
        if (name.Length == 0)
        {
            errors["name"] = ["name_required"];
        }
        else if (name.Length > NameMaxLength)
        {
            errors["name"] = ["name_too_long"];
        }

        var email = (body.Email ?? string.Empty).Trim();
        if (email.Length == 0)
        {
            errors["email"] = ["email_required"];
        }
        else if (email.Length > EmailMaxLength || email.IndexOf('@', StringComparison.Ordinal) > 64 || !EmailPattern().IsMatch(email))
        {
            errors["email"] = ["email_invalid"];
        }

        if (!Subjects.Contains(body.Subject, StringComparer.Ordinal))
        {
            errors["subject"] = ["subject_invalid"];
        }

        var message = (body.Message ?? string.Empty).Trim();
        if (message.Length < MessageMinLength)
        {
            errors["message"] = ["message_too_short"];
        }
        else if (message.Length > MessageMaxLength)
        {
            errors["message"] = ["message_too_long"];
        }

        if (!body.AcceptPolicy)
        {
            errors["acceptPolicy"] = ["accept_policy_required"];
        }

        return errors;
    }

    /// <summary>Single-line value: control characters (line breaks included) become spaces, so it cannot inject header-like lines.</summary>
    private static string Clean(string? value) =>
        string.Concat((value ?? string.Empty).Select(c => char.IsControl(c) ? ' ' : c)).Trim();
}
