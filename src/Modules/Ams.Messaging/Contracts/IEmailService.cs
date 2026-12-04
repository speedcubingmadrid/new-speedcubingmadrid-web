namespace Ams.Messaging.Contracts;

/// <summary>
/// A templated e-mail to queue. <paramref name="Template"/> is a template id such as <c>membership/welcome</c>: Messaging
/// renders <c>Templates/{id}.mjml</c> (inside the AMS layout) and <c>Templates/{id}.txt</c> with Scriban, using
/// <paramref name="Model"/> (snake_case keys, values are strings, numbers, booleans or nested dictionaries/lists).
/// <paramref name="Subject"/> is Spanish text and is also rendered with the model.
/// </summary>
/// <param name="Template">Template id (path under <c>Templates/</c> without extension).</param>
/// <param name="To">Recipients (one mail with several addresses; use separate calls for separate copies).</param>
/// <param name="Subject">Subject, Scriban-rendered with the model.</param>
/// <param name="Model">Template variables. Never put tokens outside links.</param>
/// <param name="AccountId">Account the mail is about (for the log and later erasure), if any.</param>
/// <param name="Category">Short category for the log, e.g. <c>security</c>, <c>membership</c>, <c>contact</c>.</param>
/// <param name="ReplyTo">Optional Reply-To address.</param>
/// <param name="DeduplicationKey">
/// Optional idempotency key: a second enqueue with the same key is ignored (e.g. <c>renewal-notice:{periodId}</c>).
/// </param>
public sealed record TemplatedEmail(
    string Template,
    IReadOnlyList<string> To,
    string Subject,
    IReadOnlyDictionary<string, object?> Model,
    Guid? AccountId = null,
    string Category = "general",
    string? ReplyTo = null,
    string? DeduplicationKey = null);

/// <summary>
/// Persistent e-mail queue (M2.10): <see cref="EnqueueAsync"/> writes <c>messaging.email_log</c> and schedules a Hangfire
/// job that renders and sends through <see cref="IEmailTransport"/> with retries. Call it inside the caller's flow; the
/// row is committed by Messaging's own context (not part of the caller's transaction). Never logs addresses or bodies.
/// </summary>
public interface IEmailService
{
    /// <returns><c>false</c> when <see cref="TemplatedEmail.DeduplicationKey"/> was already used (nothing queued).</returns>
    Task<bool> EnqueueAsync(TemplatedEmail email, CancellationToken cancellationToken = default);
}
