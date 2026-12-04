using System.Reflection;

namespace Ams.Messaging.Application;

/// <summary>
/// Read access to the embedded templates (<c>Templates/**</c>): <c>{id}.mjml</c> (inner body), <c>{id}.txt</c> (plain-text
/// twin), <c>{id}.sample.json</c> (sample model used by the render-every-template test) and the shared <c>_layout.*</c>.
/// </summary>
internal sealed class TemplateStore
{
    private const string Prefix = "Templates/";

    private readonly Dictionary<string, string> _files;

    public TemplateStore()
        : this(typeof(TemplateStore).Assembly)
    {
    }

    internal TemplateStore(Assembly assembly)
    {
        _files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            // The logical name keeps the OS directory separator of the build machine; normalise it.
            var name = resource.Replace('\\', '/');
            if (!name.StartsWith(Prefix, StringComparison.Ordinal))
            {
                continue;
            }

            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            _files[name[Prefix.Length..]] = reader.ReadToEnd();
        }
    }

    /// <summary>Ids of every sendable template (has an <c>.mjml</c>; <c>_</c>-prefixed files are layouts).</summary>
    public IReadOnlyList<string> TemplateIds() =>
        [.. _files.Keys
            .Where(k => k.EndsWith(".mjml", StringComparison.Ordinal) && !Path.GetFileName(k).StartsWith('_'))
            .Select(k => k[..^".mjml".Length])
            .Order(StringComparer.Ordinal)];

    public bool Exists(string id) => _files.ContainsKey(id + ".mjml") && _files.ContainsKey(id + ".txt");

    public string Get(string id, string extension) =>
        _files.TryGetValue(id + extension, out var content)
            ? content
            : throw new TemplateNotFoundException(id + extension);

    public string? Sample(string id) => _files.GetValueOrDefault(id + ".sample.json");
}

/// <summary>A template resource is missing (permanent failure; the message only names the template id).</summary>
internal sealed class TemplateNotFoundException(string name) : Exception($"E-mail template '{name}' was not found.");

/// <summary>The template or its model could not be rendered (permanent failure; never carries model values).</summary>
internal sealed class TemplateRenderException(string template, string detail) : Exception($"E-mail template '{template}' failed to render: {detail}");
