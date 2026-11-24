using Ams.Messaging.Application;
using Ams.SharedKernel.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Messaging.Tests;

public sealed class EmailRendererTests
{
    private static readonly TemplateStore Store = new();

    private static EmailRenderer NewRenderer() => new(
        Store,
        Options.Create(new AppOptions { PublicBaseUrl = "https://ams.example.test/" }),
        new FakeTimeProvider(new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero)));

    public static TheoryData<string> AllTemplates()
    {
        var data = new TheoryData<string>();
        foreach (var id in Store.TemplateIds())
        {
            data.Add(id);
        }

        return data;
    }

    [Fact]
    public void Templates_are_embedded_for_identity_and_contact()
    {
        var ids = Store.TemplateIds();
        Assert.Contains("identity/confirm-email", ids);
        Assert.Contains("contact/board", ids);
        Assert.DoesNotContain(ids, id => id.StartsWith('_') || id.Contains("/_", StringComparison.Ordinal));
    }

    /// <summary>Covers every template under <c>Templates/**</c>, membership ones included: each needs <c>.txt</c> and <c>.sample.json</c>.</summary>
    [Theory]
    [MemberData(nameof(AllTemplates))]
    public async Task Every_template_renders_with_its_sample_model(string id)
    {
        Assert.True(Store.Exists(id), $"{id}: missing .txt twin");
        var sample = Store.Sample(id);
        Assert.False(sample is null, $"{id}: missing {id}.sample.json");

        var rendered = await NewRenderer().RenderAsync(id, "Asunto de prueba", ModelJson.Deserialize(sample!));

        Assert.False(string.IsNullOrWhiteSpace(rendered.Text));
        Assert.Contains("<html", rendered.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Este correo se ha enviado desde la web de la AMS", rendered.Html, StringComparison.Ordinal);
        Assert.Contains("https://ams.example.test", rendered.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("{{", rendered.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("{{", rendered.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Common_variables_are_available_and_the_year_is_Madrid_time()
    {
        // 2026-12-31 23:30 UTC is already 2027 in Madrid.
        var rendered = await NewRenderer().RenderAsync(
            "identity/new-email-already-used", "Hola {{ base_url }} {{ year }}", new Dictionary<string, object?>());

        Assert.Equal("Hola https://ams.example.test 2027", rendered.Subject);
        Assert.Contains("2027", rendered.Html, StringComparison.Ordinal);
        Assert.EndsWith("https://ams.example.test\nEste correo se ha enviado desde la web de la AMS.\n", rendered.Text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Html_escapes_model_values_but_the_text_twin_keeps_them_raw()
    {
        var model = new Dictionary<string, object?> { ["name"] = "<b>Ana</b> & Co", ["link"] = "https://x.test/?a=1&b=2" };

        var rendered = await NewRenderer().RenderAsync("identity/reset-password", "Asunto", model);

        Assert.DoesNotContain("<b>Ana</b>", rendered.Html, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;Ana&lt;/b&gt; &amp; Co", rendered.Html, StringComparison.Ordinal);
        Assert.Contains("https://x.test/?a=1&amp;b=2", rendered.Html, StringComparison.Ordinal);
        Assert.Contains("Hola <b>Ana</b> & Co,", rendered.Text, StringComparison.Ordinal);
        Assert.Contains("https://x.test/?a=1&b=2", rendered.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Multiline_values_keep_their_line_breaks_in_html_and_text()
    {
        var model = new Dictionary<string, object?>
        {
            ["name"] = "Ana",
            ["subject"] = "Socios",
            ["message"] = "linea 1\nlinea <2>",
        };

        var rendered = await NewRenderer().RenderAsync("contact/copy", "x", model);

        Assert.Contains("linea 1<br", rendered.Html, StringComparison.Ordinal);
        Assert.Contains("linea &lt;2&gt;", rendered.Html, StringComparison.Ordinal);
        Assert.Contains("linea 1\nlinea <2>", rendered.Text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_subject_is_rendered_and_forced_onto_one_line()
    {
        var model = new Dictionary<string, object?> { ["name"] = "Ana", ["subject"] = "Socios\r\nBcc: x@y.test", ["message"] = "m", ["email"] = "a@b.test" };

        var rendered = await NewRenderer().RenderAsync("contact/board", "[Contacto web] {{ subject }}", model);

        Assert.Equal("[Contacto web] Socios Bcc: x@y.test", rendered.Subject);
    }

    [Fact]
    public async Task A_missing_template_fails()
    {
        await Assert.ThrowsAsync<TemplateNotFoundException>(() =>
            NewRenderer().RenderAsync("nope/missing", "s", new Dictionary<string, object?>()));
    }

    [Fact]
    public async Task A_missing_variable_fails_without_leaking_values()
    {
        var model = new Dictionary<string, object?> { ["name"] = "Secreto Persona" };

        var ex = await Assert.ThrowsAsync<TemplateRenderException>(() => NewRenderer().RenderAsync("identity/reset-password", "s", model));

        Assert.DoesNotContain("Secreto", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_models_round_trip_to_plain_values()
    {
        var model = ModelJson.Deserialize(ModelJson.Serialize(new Dictionary<string, object?>
        {
            ["a"] = "x",
            ["n"] = 3,
            ["d"] = 1.5m,
            ["b"] = true,
            ["z"] = null,
            ["list"] = new List<string> { "p", "q" },
            ["obj"] = new Dictionary<string, object?> { ["k"] = "v" },
        }));

        Assert.Equal("x", model["a"]);
        Assert.Equal(3L, (long)model["n"]!);
        Assert.Equal(1.5m, (decimal)model["d"]!);
        Assert.Equal(true, model["b"]);
        Assert.Null(model["z"]);
        Assert.Equal(2, ((List<object?>)model["list"]!).Count);
        Assert.Equal("v", ((Dictionary<string, object?>)model["obj"]!)["k"]);
    }
}
