using System.Collections;
using System.Globalization;
using System.Net;
using Ams.SharedKernel.Configuration;
using Microsoft.Extensions.Options;
using Mjml.Net;
using Scriban;
using Scriban.Runtime;

namespace Ams.Messaging.Application;

internal sealed record RenderedEmail(string Subject, string Html, string Text);

/// <summary>
/// Renders a template id with a model: Scriban for the variables, MJML for the HTML. The <c>.mjml</c> file is the inner
/// body, wrapped by <c>_layout.mjml</c>; the <c>.txt</c> file is wrapped by <c>_layout.txt</c>. In the HTML pass every
/// string of the model is HTML-escaped before Scriban sees it, so templates are safe by default; the subject and the
/// text pass use the raw values. Always available: <c>base_url</c>, <c>year</c>. A missing variable is an error.
/// </summary>
internal sealed class EmailRenderer(TemplateStore store, IOptions<AppOptions> app, TimeProvider time)
{
    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");

    private readonly MjmlRenderer _mjml = new();

    public async Task<RenderedEmail> RenderAsync(string template, string subject, IReadOnlyDictionary<string, object?> model, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (!store.Exists(template))
        {
            throw new TemplateNotFoundException(template);
        }

        var raw = WithCommonVariables(model);
        var escaped = (Dictionary<string, object?>)Escape(raw)!;

        var subjectText = RenderScriban(template + " (subject)", subject, raw);
        var singleLineSubject = string.Join(' ', subjectText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        var text = RenderScriban(template + ".txt", store.Get(template, ".txt"), raw);
        var textBody = RenderScriban("_layout.txt", store.Get("_layout", ".txt"), With(raw, "body", text.Trim()));

        var body = RenderScriban(template + ".mjml", store.Get(template, ".mjml"), escaped);
        var mjmlDocument = RenderScriban("_layout.mjml", store.Get("_layout", ".mjml"), With(escaped, "body", body));
        var html = await RenderMjmlAsync(template, mjmlDocument, cancellationToken);

        return new RenderedEmail(singleLineSubject, html, textBody.Trim() + Environment.NewLine);
    }

    private Dictionary<string, object?> WithCommonVariables(IReadOnlyDictionary<string, object?> model) =>
        new(model, StringComparer.Ordinal)
        {
            ["base_url"] = app.Value.PublicBaseUrl.TrimEnd('/'),
            ["year"] = TimeZoneInfo.ConvertTime(time.GetUtcNow(), Madrid).Year.ToString(CultureInfo.InvariantCulture),
        };

    private static Dictionary<string, object?> With(Dictionary<string, object?> values, string key, object? value) =>
        new(values, StringComparer.Ordinal) { [key] = value };

    private async Task<string> RenderMjmlAsync(string template, string mjml, CancellationToken cancellationToken)
    {
        var result = await _mjml.RenderAsync(mjml, new MjmlOptions { Beautify = false }, cancellationToken);
        if (result.Errors.Count > 0)
        {
            // Error texts name MJML elements/attributes, not model values (those are text content).
            throw new TemplateRenderException(template, $"{result.Errors.Count} MJML error(s): {string.Join("; ", result.Errors.Select(e => e.Error))}");
        }

        return result.Html;
    }

    private static string RenderScriban(string name, string source, IReadOnlyDictionary<string, object?> variables)
    {
        var parsed = Template.Parse(source, name);
        if (parsed.HasErrors)
        {
            throw new TemplateRenderException(name, string.Join("; ", parsed.Messages));
        }

        var script = new ScriptObject();
        foreach (var (key, value) in variables)
        {
            script[key] = ToScript(value);
        }

        var context = new TemplateContext { StrictVariables = true, LoopLimit = 1000 };
        context.PushGlobal(script);
        try
        {
            return parsed.Render(context);
        }
        catch (Scriban.Syntax.ScriptRuntimeException ex)
        {
            // Scriban messages can quote expressions, never the values of the model.
            throw new TemplateRenderException(name, ex.OriginalMessage);
        }
    }

    private static object? ToScript(object? value) => value switch
    {
        null => null,
        string => value,
        IReadOnlyDictionary<string, object?> dictionary => ToScriptObject(dictionary),
        IEnumerable list => new ScriptArray(list.Cast<object?>().Select(ToScript)),
        _ => value,
    };

    private static ScriptObject ToScriptObject(IEnumerable<KeyValuePair<string, object?>> dictionary)
    {
        var script = new ScriptObject();
        foreach (var (key, value) in dictionary)
        {
            script[key] = ToScript(value);
        }

        return script;
    }

    private static object? Escape(object? value) => value switch
    {
        null => null,
        string s => WebUtility.HtmlEncode(s),
        IReadOnlyDictionary<string, object?> dictionary => dictionary.ToDictionary(kv => kv.Key, kv => Escape(kv.Value), StringComparer.Ordinal),
        IEnumerable list => list.Cast<object?>().Select(Escape).ToList(),
        _ => value,
    };
}
