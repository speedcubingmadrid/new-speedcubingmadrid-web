using System.Globalization;
using System.Text;
using System.Text.Json;
using Ams.SharedKernel.Auditing;

namespace Ams.Audit.Alerts;

/// <summary>An audit row reduced to what the digest may show. The client IP, user agent and free text never get here.</summary>
internal sealed record AlertRow(long Id, DateTimeOffset At, string Action, string Entity, string? EntityId, string? ActorEmail, JsonElement? Data);

/// <summary>Pure builder of the board digest (Spanish). Only whitelisted facts are printed: no reasons, no IPs, no personal data.</summary>
internal static class SecurityDigest
{
    /// <summary>Actions the job reads (the SQL filter); <see cref="SecurityAuditActions.LoginFailed"/> is counted, not listed.</summary>
    public static readonly string[] WatchedActions =
    [
        SecurityAuditActions.LoginFailed,
        SecurityAuditActions.LockedOut,
        SecurityAuditActions.AdminLogin,
        SecurityAuditActions.RolesChanged,
        SecurityAuditActions.SensitiveView,
        SecurityAuditActions.MembersExported,
        SecurityAuditActions.WebhookRejected,
    ];

    /// <summary>Returns <c>null</c> when nothing in <paramref name="rows"/> needs the board's attention.</summary>
    public static (string Subject, string Body)? Build(IReadOnlyList<AlertRow> rows, SecurityAlertOptions options)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(options);

        var sections = new List<string>();

        var failed = rows.Count(r => r.Action == SecurityAuditActions.LoginFailed);
        if (failed >= options.FailedLoginThreshold)
        {
            sections.Add(Section("Pico de intentos de acceso fallidos", [$"{failed} intentos fallidos desde el último aviso."], 0, options));
        }

        var lockouts = rows.Count(r => r.Action == SecurityAuditActions.LockedOut);
        if (lockouts > 0)
        {
            sections.Add(Section("Cuentas bloqueadas por intentos fallidos", [$"{lockouts} bloqueo(s)."], 0, options));
        }

        var rejected = rows.Where(r => r.Action == SecurityAuditActions.WebhookRejected).ToList();
        if (rejected.Count > 0)
        {
            var providers = string.Join(", ", rejected.Select(r => Clean(r.EntityId)).Distinct(StringComparer.Ordinal));
            sections.Add(Section("Webhooks rechazados", [$"{rejected.Count} rechazo(s) ({providers}). Revisa la firma y el secreto del webhook."], 0, options));
        }

        AddList(sections, "Accesos al panel de administración", rows, SecurityAuditActions.AdminLogin, AdminLoginLine, options);
        AddList(sections, "Cambios de roles", rows, SecurityAuditActions.RolesChanged, RolesLine, options);
        AddList(sections, "Consultas de datos sensibles", rows, SecurityAuditActions.SensitiveView, SensitiveViewLine, options);
        AddList(
            sections,
            "Exportaciones con columnas sensibles",
            rows.Where(r => r.Action != SecurityAuditActions.MembersExported || Bool(r.Data, "includeSensitive")).ToList(),
            SecurityAuditActions.MembersExported,
            ExportLine,
            options);

        if (sections.Count == 0)
        {
            return null;
        }

        var body = new StringBuilder()
            .AppendLine("Resumen de seguridad de la web de AMS (horas en UTC).")
            .AppendLine()
            .AppendLine(string.Join(Environment.NewLine + Environment.NewLine, sections))
            .AppendLine()
            .AppendLine("Este aviso no incluye datos personales ni motivos; consulta el historial de auditoría del panel para el detalle.")
            .AppendLine("Si algo no te suena, sigue el plan de respuesta a incidentes (docs/technical/incident-response.md).")
            .ToString();
        return ("Resumen de seguridad", body);
    }

    private static void AddList(
        List<string> sections, string title, IReadOnlyList<AlertRow> rows, string action, Func<AlertRow, string> line, SecurityAlertOptions options)
    {
        var matching = rows.Where(r => r.Action == action).ToList();
        if (matching.Count == 0)
        {
            return;
        }

        sections.Add(Section(title, matching.Take(options.MaxLinesPerCategory).Select(line).ToList(), matching.Count, options));
    }

    private static string Section(string title, IReadOnlyList<string> lines, int total, SecurityAlertOptions options)
    {
        var builder = new StringBuilder().Append("== ").Append(title).AppendLine(" ==");
        foreach (var line in lines)
        {
            builder.Append("- ").AppendLine(line);
        }

        if (total > options.MaxLinesPerCategory)
        {
            builder.Append(CultureInfo.InvariantCulture, $"- ... y {total - options.MaxLinesPerCategory} más.").AppendLine();
        }

        return builder.ToString().TrimEnd();
    }

    private static string AdminLoginLine(AlertRow r) =>
        $"{Time(r)} {Actor(r)} entró en el panel" + (Bool(r.Data, "firstLogin") ? " (primer acceso)." : ".");

    private static string RolesLine(AlertRow r)
    {
        var added = Strings(r.Data, "added");
        var removed = Strings(r.Data, "removed");
        var change = string.Join(' ', added.Select(x => "+" + x).Concat(removed.Select(x => "-" + x)));
        return $"{Time(r)} {Actor(r)} cambió los roles de la cuenta {Clean(r.EntityId)}: {(change.Length == 0 ? "sin detalle" : change)}.";
    }

    // The reason is free text typed by the admin and may name people: it is deliberately not printed.
    private static string SensitiveViewLine(AlertRow r) =>
        $"{Time(r)} {Actor(r)} consultó datos sensibles ({Clean(r.Entity)} {Clean(r.EntityId)}).";

    private static string ExportLine(AlertRow r) =>
        $"{Time(r)} {Actor(r)} exportó {Number(r.Data, "rows")} filas con columnas sensibles.";

    private static string Time(AlertRow r) => r.At.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Actor(AlertRow r) => Clean(r.ActorEmail ?? "(sistema)");

    /// <summary>Keeps only characters that cannot break the plain-text layout; values are short ids and e-mails.</summary>
    private static string Clean(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "-";
        }

        var cleaned = new string(value.Where(c => char.IsLetterOrDigit(c) || c is '@' or '.' or '-' or '_' or '+' or '(' or ')').Take(80).ToArray());
        return cleaned.Length == 0 ? "-" : cleaned;
    }

    private static bool Bool(JsonElement? data, string name) =>
        data is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string Number(JsonElement? data, string name) =>
        data is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt64().ToString(CultureInfo.InvariantCulture)
            : "?";

    private static List<string> Strings(JsonElement? data, string name) =>
        data is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => Clean(e.GetString())).ToList()
            : [];
}
