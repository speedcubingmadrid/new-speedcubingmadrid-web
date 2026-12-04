using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Ams.Pdf;

/// <param name="Title">Large title of the first page.</param>
/// <param name="Subtitle">Line under the title (organisation name).</param>
/// <param name="Labels">Display text per JSON property name; unknown names are shown as lower-case words.</param>
/// <param name="YesText">Text for <c>true</c>.</param>
/// <param name="NoText">Text for <c>false</c>.</param>
/// <param name="PageText">Footer words: "Page {n} of {m}" as (before-number, between).</param>
public sealed record StructuredPdfOptions(
    string Title,
    string Subtitle,
    IReadOnlyDictionary<string, string> Labels,
    string YesText = "Sí",
    string NoText = "No",
    (string Page, string Of) PageText = default);

/// <summary>Renders a JSON document as a readable PDF (sections, label/value rows, numbered items). Pure: no I/O.</summary>
public interface IStructuredPdfRenderer
{
    /// <param name="root">A JSON object: each top-level property becomes a section.</param>
    byte[] Render(JsonElement root, StructuredPdfOptions options);
}

/// <summary>
/// QuestPDF implementation (Community licence: free for non-profit organisations). Dates ("yyyy-MM-dd", ISO instants) are shown in
/// the Europe/Madrid time zone as <c>dd/MM/yyyy[ HH:mm]</c>.
/// </summary>
internal sealed class QuestPdfStructuredRenderer : IStructuredPdfRenderer
{
    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");

    public byte[] Render(JsonElement root, StructuredPdfOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("The root of the document must be a JSON object.", nameof(root));
        }

        QuestPDF.Settings.License = LicenseType.Community;
        var (pageWord, ofWord) = options.PageText == default ? ("Página", "de") : options.PageText;

        return Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(40);
            page.DefaultTextStyle(x => x.FontSize(9));
            page.Header().Column(header =>
            {
                header.Item().Text(options.Title).FontSize(20).SemiBold();
                header.Item().Text(options.Subtitle).FontSize(10).FontColor(Colors.Grey.Darken2);
                header.Item().PaddingBottom(8).LineHorizontal(0.5f).LineColor(Colors.Grey.Medium);
            });
            page.Content().Column(column =>
            {
                column.Spacing(2);
                foreach (var property in root.EnumerateObject())
                {
                    Write(column, options, property.Name, property.Value, 0);
                }
            });
            page.Footer().AlignCenter().Text(text =>
            {
                text.DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Darken1));
                text.Span(pageWord + " ");
                text.CurrentPageNumber();
                text.Span(" " + ofWord + " ");
                text.TotalPages();
            });
        })).GeneratePdf();
    }

    private static void Write(ColumnDescriptor column, StructuredPdfOptions options, string key, JsonElement value, int depth)
    {
        var label = Label(options, key);
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                Heading(column, label, depth);
                foreach (var property in value.EnumerateObject())
                {
                    Write(column, options, property.Name, property.Value, depth + 1);
                }

                break;
            case JsonValueKind.Array:
                Heading(column, label, depth);
                if (value.GetArrayLength() == 0)
                {
                    Row(column, "—", string.Empty, depth + 1);
                    break;
                }

                var index = 1;
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object)
                    {
                        column.Item().PaddingLeft((depth + 1) * 12f).PaddingTop(3).Text($"{index}.").SemiBold();
                        foreach (var property in item.EnumerateObject())
                        {
                            Write(column, options, property.Name, property.Value, depth + 2);
                        }
                    }
                    else
                    {
                        Row(column, $"{index}.", Format(options, item), depth + 1);
                    }

                    index++;
                }

                break;
            default:
                Row(column, label, Format(options, value), depth);
                break;
        }
    }

    private static void Heading(ColumnDescriptor column, string label, int depth)
    {
        var item = column.Item().PaddingLeft(depth * 12f).PaddingTop(depth == 0 ? 12 : 5);
        if (depth == 0)
        {
            item.Text(label).FontSize(13).SemiBold();
        }
        else
        {
            item.Text(label).FontSize(10).SemiBold();
        }
    }

    private static void Row(ColumnDescriptor column, string label, string value, int depth) =>
        column.Item().PaddingLeft(depth * 12f).Row(row =>
        {
            row.RelativeItem(2).Text(label).FontColor(Colors.Grey.Darken2);
            row.RelativeItem(3).Text(value);
        });

    internal static string Label(StructuredPdfOptions options, string key)
    {
        if (options.Labels.TryGetValue(key, out var label))
        {
            return label;
        }

        var builder = new StringBuilder(key.Length + 4);
        foreach (var c in key)
        {
            if (char.IsUpper(c) && builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }

    internal static string Format(StructuredPdfOptions options, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return "—";
            case JsonValueKind.True:
                return options.YesText;
            case JsonValueKind.False:
                return options.NoText;
            case JsonValueKind.Number:
                return value.GetRawText();
            default:
                var text = value.GetString() ?? string.Empty;
                if (text.Length == 10 && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    return date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
                }

                if (text.Length >= 19 && text[10] == 'T' && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment))
                {
                    return TimeZoneInfo.ConvertTime(moment, Madrid).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
                }

                return text.Length == 0 ? "—" : text;
        }
    }
}

public static class PdfServiceCollectionExtensions
{
    /// <summary>Registers <see cref="IStructuredPdfRenderer"/> (stateless, thread-safe).</summary>
    public static IServiceCollection AddPdf(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IStructuredPdfRenderer, QuestPdfStructuredRenderer>();
        return services;
    }
}
