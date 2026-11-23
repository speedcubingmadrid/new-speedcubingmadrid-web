using Ams.Messaging.Contracts;
using Ams.SharedKernel.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Api.Hosting;

/// <summary>Bound from <c>Alerts</c>.</summary>
internal sealed class AlertsOptions
{
    public const string SectionName = "Alerts";

    /// <summary>Recipient of operational alerts (board alias). Empty = alerts are only logged.</summary>
    public string BoardEmail { get; set; } = string.Empty;

    public ErrorBurstOptions ServerErrors { get; set; } = new();

    public MemoryWatchdogOptions Memory { get; set; } = new();
}

/// <summary>Sends operational alert emails to the board. Never includes request bodies or personal data.</summary>
internal sealed partial class BoardAlertMailer(IEmailTransport transport, IOptions<AlertsOptions> options, ILogger<BoardAlertMailer> logger)
{
    public async Task SendAsync(string subject, string body, CancellationToken cancellationToken = default)
    {
        var to = options.Value.BoardEmail;
        if (string.IsNullOrWhiteSpace(to))
        {
            LogNotConfigured(subject);
            return;
        }

        try
        {
            await transport.SendAsync(new EmailMessage([to], $"[AMS alert] {subject}", body), cancellationToken);
        }
#pragma warning disable CA1031 // An alert must never take the host down.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(ex, subject);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Alert '{Subject}' not mailed: Alerts:BoardEmail is not configured")]
    private partial void LogNotConfigured(string subject);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not send alert '{Subject}'")]
    private partial void LogFailed(Exception ex, string subject);
}

/// <summary>Counts 5xx responses (see <see cref="ErrorBurstDetector"/>) and mails a throttled alert on a burst.</summary>
internal sealed class ServerErrorAlerter(ErrorBurstDetector detector, BoardAlertMailer mailer, IOptions<AlertsOptions> options)
{
    public void Record(string path)
    {
        if (!detector.Record())
        {
            return;
        }

        var o = options.Value.ServerErrors;
        var body = $"At least {o.Threshold} server errors (HTTP 5xx) in {o.Window.TotalSeconds:0} s. " +
                   $"Last path: {path}. Search the logs for level Error to find the correlation ids. " +
                   $"Next alert not before {o.Throttle.TotalMinutes:0} min.";
        _ = Task.Run(() => mailer.SendAsync("Burst of server errors", body));
    }
}

internal sealed class ServerErrorAlertMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, ServerErrorAlerter alerter)
    {
        await next(context);
        if (context.Response.StatusCode >= 500)
        {
            // Path only: no query string, no body.
            alerter.Record(context.Request.Path.Value ?? string.Empty);
        }
    }
}
