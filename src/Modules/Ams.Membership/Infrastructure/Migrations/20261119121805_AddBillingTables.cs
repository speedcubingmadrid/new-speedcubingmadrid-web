using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Membership.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBillingTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "checkout_reminder24h_sent_at",
                schema: "membership",
                table: "members",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "checkout_reminder7d_sent_at",
                schema: "membership",
                table: "members",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "checkout_session_id",
                schema: "membership",
                table: "members",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "checkout_started_at",
                schema: "membership",
                table: "members",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "historical_since_reason",
                schema: "membership",
                table: "members",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "stripe_customer_id",
                schema: "membership",
                table: "members",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "membership_periods",
                schema: "membership",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    cause = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    payment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    end_cause = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    end_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    renewal_reminder_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_membership_periods", x => x.id);
                    table.CheckConstraint("ck_membership_periods_cause", "cause IN ('join', 'renewal', 'manual', 'migrated')");
                    table.CheckConstraint("ck_membership_periods_end_cause", "end_cause IS NULL OR end_cause IN ('expired', 'cancelled', 'terminated')");
                    table.CheckConstraint("ck_membership_periods_range", "ends_at > starts_at");
                });

            migrationBuilder.CreateTable(
                name: "payments",
                schema: "membership",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    paid_by_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    stripe_invoice_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    stripe_charge_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    stripe_payment_intent_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    stripe_balance_transaction_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    receipt_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    receipt_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    amount_gross = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    stripe_fee = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    amount_net = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    tax_rate = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                    tax_amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    refunded_amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    payer_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    payer_nif = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    paid_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    recorded_by_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payments", x => x.id);
                    table.CheckConstraint("ck_payments_amounts", "amount_gross >= 0 AND stripe_fee >= 0 AND tax_amount >= 0 AND refunded_amount >= 0 AND refunded_amount <= amount_gross");
                    table.CheckConstraint("ck_payments_kind", "kind IN ('membership', 'donation')");
                    table.CheckConstraint("ck_payments_source", "source IN ('stripe', 'manual')");
                    table.CheckConstraint("ck_payments_status", "status IN ('paid', 'partially_refunded', 'refunded', 'failed')");
                    table.CheckConstraint("ck_payments_stripe_ids", "source <> 'stripe' OR stripe_invoice_id IS NOT NULL OR kind = 'donation'");
                });

            migrationBuilder.CreateTable(
                name: "stripe_events",
                schema: "membership",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stripe_events", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "subscriptions",
                schema: "membership",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stripe_customer_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    stripe_subscription_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    cancel_at_period_end = table.Column<bool>(type: "boolean", nullable: false),
                    current_period_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_payment_failed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subscriptions", x => x.id);
                    table.CheckConstraint("ck_subscriptions_status", "status IN ('incomplete', 'incomplete_expired', 'trialing', 'active', 'past_due', 'canceled', 'unpaid', 'paused')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_members_stripe_customer_id",
                schema: "membership",
                table: "members",
                column: "stripe_customer_id",
                unique: true,
                filter: "stripe_customer_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_membership_periods_account_id_ends_at",
                schema: "membership",
                table: "membership_periods",
                columns: new[] { "account_id", "ends_at" });

            migrationBuilder.CreateIndex(
                name: "ix_membership_periods_account_id_starts_at",
                schema: "membership",
                table: "membership_periods",
                columns: new[] { "account_id", "starts_at" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_membership_periods_open_ends_at",
                schema: "membership",
                table: "membership_periods",
                column: "ends_at",
                filter: "closed_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_payments_account_id_paid_at",
                schema: "membership",
                table: "payments",
                columns: new[] { "account_id", "paid_at" });

            migrationBuilder.CreateIndex(
                name: "ix_payments_stripe_charge_id",
                schema: "membership",
                table: "payments",
                column: "stripe_charge_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_payments_stripe_invoice_id",
                schema: "membership",
                table: "payments",
                column: "stripe_invoice_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_stripe_events_unprocessed",
                schema: "membership",
                table: "stripe_events",
                column: "received_at",
                filter: "processed_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_subscriptions_account_id",
                schema: "membership",
                table: "subscriptions",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_subscriptions_stripe_customer_id",
                schema: "membership",
                table: "subscriptions",
                column: "stripe_customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_subscriptions_stripe_subscription_id",
                schema: "membership",
                table: "subscriptions",
                column: "stripe_subscription_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "membership_periods",
                schema: "membership");

            migrationBuilder.DropTable(
                name: "payments",
                schema: "membership");

            migrationBuilder.DropTable(
                name: "stripe_events",
                schema: "membership");

            migrationBuilder.DropTable(
                name: "subscriptions",
                schema: "membership");

            migrationBuilder.DropIndex(
                name: "ix_members_stripe_customer_id",
                schema: "membership",
                table: "members");

            migrationBuilder.DropColumn(
                name: "checkout_reminder24h_sent_at",
                schema: "membership",
                table: "members");

            migrationBuilder.DropColumn(
                name: "checkout_reminder7d_sent_at",
                schema: "membership",
                table: "members");

            migrationBuilder.DropColumn(
                name: "checkout_session_id",
                schema: "membership",
                table: "members");

            migrationBuilder.DropColumn(
                name: "checkout_started_at",
                schema: "membership",
                table: "members");

            migrationBuilder.DropColumn(
                name: "historical_since_reason",
                schema: "membership",
                table: "members");

            migrationBuilder.DropColumn(
                name: "stripe_customer_id",
                schema: "membership",
                table: "members");
        }
    }
}
