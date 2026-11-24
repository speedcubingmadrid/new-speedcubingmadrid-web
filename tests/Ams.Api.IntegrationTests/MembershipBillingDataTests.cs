using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Membership.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Ams.Api.IntegrationTests;

/// <summary>M3.2: the billing tables exist, are mapped, and their constraints hold in a real PostgreSQL.</summary>
[Collection(ApiTestGroup.Name)]
public class MembershipBillingDataTests(ApiFixture fixture)
{
    private const string PayerNif = "12345678Z";

    private AsyncServiceScope NewScope() => fixture.Factory.Services.CreateAsyncScope();

    private static string Unique() => Guid.NewGuid().ToString("N")[..12];

    private static MembershipPeriod Period(Guid account, DateTimeOffset start) => new()
    {
        Id = Guid.CreateVersion7(),
        AccountId = account,
        StartsAt = start,
        EndsAt = start.AddYears(1),
        Cause = BillingValues.CauseJoin,
        CreatedAt = start,
    };

    private static Payment NewPayment(Guid account, string? invoice = null, string? charge = null) => new()
    {
        Id = Guid.CreateVersion7(),
        AccountId = account,
        StripeInvoiceId = invoice ?? "in_" + Unique(),
        StripeChargeId = charge ?? "ch_" + Unique(),
        AmountGross = 10m,
        StripeFee = 0.25m,
        AmountNet = 9.75m,
        TaxAmount = 0m,
        PayerName = "Persona Prueba",
        PayerNif = PayerNif,
        PaidAt = DateTimeOffset.UtcNow,
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
    };

    private async Task<T?> RawScalar<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }

    private static PostgresException Pg(DbUpdateException ex) => Assert.IsType<PostgresException>(ex.InnerException);

    [Fact]
    public async Task Migration_is_recorded_and_creates_the_billing_tables()
    {
        Assert.Equal(1L, await RawScalar<long>("SELECT count(*) FROM membership.__ef_migrations_history WHERE migration_id LIKE '%AddBillingTables'"));
        foreach (var table in new[] { "membership_periods", "subscriptions", "payments", "stripe_events" })
        {
            Assert.Equal(1L, await RawScalar<long>(
                "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'membership' AND table_name = @t", ("t", table)));
        }

        foreach (var column in new[] { "historical_since_reason", "stripe_customer_id", "checkout_session_id", "checkout_started_at" })
        {
            Assert.Equal(1L, await RawScalar<long>(
                "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'membership' AND table_name = 'members' AND column_name = @c", ("c", column)));
        }
    }

    [Fact]
    public async Task Payment_round_trips_with_an_encrypted_payer_nif_and_exact_decimals()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        var payment = NewPayment(Guid.CreateVersion7());
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        var raw = await RawScalar<string>("SELECT payer_nif FROM membership.payments WHERE id = @id", ("id", payment.Id));
        Assert.NotNull(raw);
        Assert.DoesNotContain(PayerNif, raw, StringComparison.Ordinal);

        db.ChangeTracker.Clear();
        var loaded = await db.Payments.AsNoTracking().SingleAsync(p => p.Id == payment.Id);
        Assert.Equal(PayerNif, loaded.PayerNif);
        Assert.Equal((10m, 0.25m, 9.75m), (loaded.AmountGross, loaded.StripeFee, loaded.AmountNet));
        Assert.Equal("eur", loaded.Currency);
        Assert.Equal(BillingValues.PaymentPaid, loaded.Status);
    }

    [Fact]
    public async Task Stripe_invoice_and_charge_ids_are_unique_but_manual_payments_may_have_none()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        var account = Guid.CreateVersion7();
        var first = NewPayment(account);
        db.Payments.Add(first);
        await db.SaveChangesAsync();

        db.Payments.Add(NewPayment(account, invoice: first.StripeInvoiceId));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Pg(ex).SqlState);
        Assert.Equal("ix_payments_stripe_invoice_id", Pg(ex).ConstraintName);
        db.ChangeTracker.Clear();

        db.Payments.Add(NewPayment(account, charge: first.StripeChargeId));
        ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("ix_payments_stripe_charge_id", Pg(ex).ConstraintName);
        db.ChangeTracker.Clear();

        for (var i = 0; i < 2; i++)
        {
            var manual = NewPayment(account);
            manual.Source = BillingValues.SourceManual;
            manual.Method = "cash";
            manual.StripeInvoiceId = null;
            manual.StripeChargeId = null;
            db.Payments.Add(manual);
        }

        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Payment_checks_reject_inconsistent_rows()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();

        var overRefunded = NewPayment(Guid.CreateVersion7());
        overRefunded.RefundedAmount = 10.01m;
        db.Payments.Add(overRefunded);
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("ck_payments_amounts", Pg(ex).ConstraintName);
        db.ChangeTracker.Clear();

        var badStatus = NewPayment(Guid.CreateVersion7());
        badStatus.Status = "weird";
        db.Payments.Add(badStatus);
        ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("ck_payments_status", Pg(ex).ConstraintName);
        db.ChangeTracker.Clear();

        var stripeWithoutInvoice = NewPayment(Guid.CreateVersion7());
        stripeWithoutInvoice.StripeInvoiceId = null;
        db.Payments.Add(stripeWithoutInvoice);
        ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("ck_payments_stripe_ids", Pg(ex).ConstraintName);
    }

    [Fact]
    public async Task Subscription_stripe_id_is_unique_and_status_is_checked()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        var stripeId = "sub_" + Unique();
        Subscription New(string id, string status = "active") => new()
        {
            Id = Guid.CreateVersion7(),
            AccountId = Guid.CreateVersion7(),
            StripeCustomerId = "cus_" + Unique(),
            StripeSubscriptionId = id,
            Status = status,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };

        db.Subscriptions.Add(New(stripeId));
        await db.SaveChangesAsync();

        db.Subscriptions.Add(New(stripeId));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("ix_subscriptions_stripe_subscription_id", Pg(ex).ConstraintName);
        db.ChangeTracker.Clear();

        db.Subscriptions.Add(New("sub_" + Unique(), "bogus"));
        ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("ck_subscriptions_status", Pg(ex).ConstraintName);
    }

    [Fact]
    public async Task Stripe_event_id_is_the_primary_key_so_a_replay_cannot_be_inserted_twice()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        var id = "evt_" + Unique();
        StripeEvent New() => new() { Id = id, Type = "invoice.paid", Payload = "{\"id\":\"" + id + "\"}", ReceivedAt = DateTimeOffset.UtcNow };

        db.StripeEvents.Add(New());
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        db.StripeEvents.Add(New());
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Pg(ex).SqlState);
        Assert.Equal("pk_stripe_events", Pg(ex).ConstraintName);

        Assert.Equal("jsonb", await RawScalar<string>(
            "SELECT data_type FROM information_schema.columns WHERE table_schema = 'membership' AND table_name = 'stripe_events' AND column_name = 'payload'"));
    }

    [Fact]
    public async Task Periods_are_unique_per_account_start_and_must_have_a_positive_length()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        var account = Guid.CreateVersion7();
        var start = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

        db.Periods.Add(Period(account, start));
        await db.SaveChangesAsync();
        db.Periods.Add(Period(account, start.AddYears(1))); // contiguous renewal is fine
        await db.SaveChangesAsync();

        db.Periods.Add(Period(account, start));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("ix_membership_periods_account_id_starts_at", Pg(ex).ConstraintName);
        db.ChangeTracker.Clear();

        var backwards = Period(account, start.AddYears(5));
        backwards.EndsAt = backwards.StartsAt;
        db.Periods.Add(backwards);
        ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("ck_membership_periods_range", Pg(ex).ConstraintName);
        db.ChangeTracker.Clear();

        var badCause = Period(account, start.AddYears(6));
        badCause.Cause = "gift";
        db.Periods.Add(badCause);
        ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("ck_membership_periods_cause", Pg(ex).ConstraintName);
    }

    [Fact]
    public async Task Period_rows_are_protected_by_an_optimistic_concurrency_token()
    {
        Guid id;
        await using (var setup = NewScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<MembershipDbContext>();
            var period = Period(Guid.CreateVersion7(), new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero));
            db.Periods.Add(period);
            await db.SaveChangesAsync();
            id = period.Id;
        }

        await using var scopeA = NewScope();
        await using var scopeB = NewScope();
        var a = await scopeA.ServiceProvider.GetRequiredService<MembershipDbContext>().Periods.SingleAsync(p => p.Id == id);
        var dbB = scopeB.ServiceProvider.GetRequiredService<MembershipDbContext>();
        var b = await dbB.Periods.SingleAsync(p => p.Id == id);

        b.EndCause = BillingValues.EndExpired;
        b.ClosedAt = DateTimeOffset.UtcNow;
        await dbB.SaveChangesAsync();

        a.EndReason = "board";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => scopeA.ServiceProvider.GetRequiredService<MembershipDbContext>().SaveChangesAsync());
    }

    [Fact]
    public async Task Member_stripe_customer_is_unique_when_present_and_new_member_columns_round_trip()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        var customer = "cus_" + Unique();
        Member New(string? stripeCustomer) => new()
        {
            AccountId = Guid.CreateVersion7(),
            StripeCustomerId = stripeCustomer,
            HistoricalSince = new DateOnly(2019, 6, 1),
            HistoricalSinceReason = "Socio fundador, dato del libro de socios",
            Level = "fundador",
            Source = "migrated",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };

        db.Members.AddRange(New(null), New(null), New(customer));
        await db.SaveChangesAsync();
        db.Members.Add(New(customer));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Pg(ex).SqlState);
    }
}
