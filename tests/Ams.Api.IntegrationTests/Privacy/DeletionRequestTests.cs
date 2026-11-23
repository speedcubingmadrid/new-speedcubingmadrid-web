using System.Net;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Membership.Infrastructure;
using Ams.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Ams.Api.IntegrationTests.Privacy;

/// <summary>M5: <c>POST|GET /api/me/deletion-request</c> and the board's <c>/api/admin/deletion-requests</c>.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class DeletionRequestTests(ApiFixture fixture)
{
    private PrivacyHost Host => PrivacyHost.Default(fixture);

    private static string Letters() => new([.. Guid.NewGuid().ToString("N")[..6].Select(c => (char)(c is >= (char)48 and <= (char)57 ? c + 49 : c))]);

    private static async Task<string> Code(HttpResponseMessage response) => (await ApiClient.JsonAsync(response)).GetProperty("code").GetString()!;

    [Fact]
    public async Task A_request_is_recorded_audited_and_mailed_to_the_board_and_the_member()
    {
        var (client, id, email) = await Host.SignedInUserAsync("Ana", "Borrar" + Letters());
        using (client)
        {
            var response = await client.PostAsync("/api/me/deletion-request", new { reason = "Ya no participo en la asociación SECRETO-MOTIVO" });

            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var body = await ApiClient.JsonAsync(response);
            Assert.Equal("open", body.GetProperty("status").GetString());
            var requestId = body.GetProperty("id").GetGuid();

            var row = await Host.WithMembership(db => db.DeletionRequests.AsNoTracking().SingleAsync(r => r.Id == requestId));
            Assert.Equal(id, row.AccountId);
            Assert.Equal(DeletionRequestValues.StatusOpen, row.Status);
            Assert.Equal("Ya no participo en la asociación SECRETO-MOTIVO", row.Reason);

            Assert.Contains("deletion_request.created", await Host.AuditActionsAsync(requestId.ToString()));
            var audit = await Host.LastAuditDataAsync("deletion_request.created", requestId.ToString());
            Assert.DoesNotContain("SECRETO-MOTIVO", audit, StringComparison.Ordinal);

            var boardMail = Assert.Single(Host.Mails.All, m => m.DeduplicationKey == $"deletion-request-board:{requestId}");
            Assert.Equal("membership/deletion-request-board", boardMail.Template);
            Assert.Equal([PrivacyHost.BoardEmail], boardMail.To);
            Assert.DoesNotContain("SECRETO-MOTIVO", string.Join(' ', boardMail.Model.Values.Select(v => v?.ToString())), StringComparison.Ordinal);

            var memberMail = Assert.Single(Host.Mails.All, m => m.DeduplicationKey == $"deletion-request-received:{requestId}");
            Assert.Equal("membership/deletion-request-received", memberMail.Template);
            Assert.Equal([email], memberMail.To);
            Assert.Equal(id, memberMail.AccountId);
        }
    }

    [Fact]
    public async Task The_reason_is_encrypted_at_rest()
    {
        var (client, _, _) = await Host.SignedInUserAsync();
        using (client)
        {
            var response = await client.PostAsync("/api/me/deletion-request", new { reason = "TEXTO-EN-CLARO-DEL-MOTIVO" });
            var requestId = (await ApiClient.JsonAsync(response)).GetProperty("id").GetGuid();

            var raw = await Host.WithMembership(db => db.Database
                .SqlQuery<string>($"SELECT reason AS \"Value\" FROM membership.deletion_requests WHERE id = {requestId}")
                .SingleAsync());

            Assert.DoesNotContain("TEXTO-EN-CLARO", raw, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_second_open_request_is_refused_and_the_status_endpoint_reports_the_open_one()
    {
        var (client, _, _) = await Host.SignedInUserAsync();
        using (client)
        {
            Assert.Equal("none", (await ApiClient.JsonAsync(await client.GetAsync("/api/me/deletion-request"))).GetProperty("status").GetString());

            var first = await client.PostAsync("/api/me/deletion-request", new { });
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            var second = await client.PostAsync("/api/me/deletion-request", new { });

            Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
            Assert.Equal("already_requested", await Code(second));
            var status = await ApiClient.JsonAsync(await client.GetAsync("/api/me/deletion-request"));
            Assert.Equal("open", status.GetProperty("status").GetString());
            Assert.Equal((await ApiClient.JsonAsync(first)).GetProperty("id").GetGuid(), status.GetProperty("id").GetGuid());
        }
    }

    [Fact]
    public async Task The_request_needs_a_session_and_a_reasonable_reason()
    {
        using (var anonymous = Host.NewClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(HttpMethod.Post, "/api/me/deletion-request", new { }, csrf: false)).StatusCode);
        }

        var (client, _, _) = await Host.SignedInUserAsync();
        using (client)
        {
            var tooLong = await client.PostAsync("/api/me/deletion-request", new { reason = new string('x', 301) });
            Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        }
    }

    [Fact]
    public async Task Only_the_board_reads_and_resolves_requests_and_reading_a_reason_is_logged()
    {
        var (client, _, _) = await Host.SignedInUserAsync("Ana", "Junta" + Letters());
        using (client)
        {
            var created = await client.PostAsync("/api/me/deletion-request", new { reason = "Quiero irme" });
            var requestId = (await ApiClient.JsonAsync(created)).GetProperty("id").GetGuid();

            using (var anonymous = Host.NewClient())
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/deletion-requests")).StatusCode);
            }

            using (var member = client)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/admin/deletion-requests")).StatusCode);
            }
        }

        using var editor = await Host.AdminAsync(AdminAuth.RoleContentEditor);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync("/api/admin/deletion-requests")).StatusCode);

        using var board = await Host.AdminAsync();
        var list = await ApiClient.JsonAsync(await board.GetAsync("/api/admin/deletion-requests?status=open"));
        var item = list.EnumerateArray().First(i => i.GetProperty("hasReason").GetBoolean() && i.GetProperty("lastName").GetString()!.StartsWith("Junta", StringComparison.Ordinal));
        var itemId = item.GetProperty("id").GetGuid();
        Assert.False(item.TryGetProperty("reason", out _), "the list must not carry the reason");

        var detail = await ApiClient.JsonAsync(await board.GetAsync($"/api/admin/deletion-requests/{itemId}"));
        Assert.Equal("Quiero irme", detail.GetProperty("reason").GetString());
        Assert.Contains("sensitive.view", await Host.AuditActionsAsync(itemId.ToString()));

        Assert.Equal("outcome_invalid", await Code(await board.PostAsync($"/api/admin/deletion-requests/{itemId}/resolve", new { outcome = "erased" })));
        var resolved = await board.PostAsync($"/api/admin/deletion-requests/{itemId}/resolve", new { outcome = "rejected", note = "Sigue siendo socio" });
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        Assert.Equal("not_open", await Code(await board.PostAsync($"/api/admin/deletion-requests/{itemId}/resolve", new { outcome = "handled" })));
        Assert.Equal(HttpStatusCode.NotFound, (await board.PostAsync($"/api/admin/deletion-requests/{Guid.NewGuid()}/resolve", new { outcome = "handled" })).StatusCode);

        var row = await Host.WithMembership(db => db.DeletionRequests.AsNoTracking().SingleAsync(r => r.Id == itemId));
        Assert.Equal(DeletionRequestValues.StatusHandled, row.Status);
        Assert.Equal(DeletionRequestValues.OutcomeRejected, row.Outcome);
        Assert.Equal("junta@example.test", row.HandledByEmail);
        Assert.Contains("deletion_request.resolved", await Host.AuditActionsAsync(itemId.ToString()));

        var open = await ApiClient.JsonAsync(await board.GetAsync("/api/admin/deletion-requests?status=open"));
        Assert.DoesNotContain(open.EnumerateArray(), i => i.GetProperty("id").GetGuid() == itemId);
        Assert.Equal(HttpStatusCode.BadRequest, (await board.GetAsync("/api/admin/deletion-requests?status=weird")).StatusCode);
    }
}
