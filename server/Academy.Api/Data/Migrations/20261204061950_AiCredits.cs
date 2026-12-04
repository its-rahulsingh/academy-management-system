using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Academy.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AiCredits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "teaching_ai_conversions");

            migrationBuilder.DropIndex(
                name: "ix_subscription_invoices_subscription_id_period_start",
                table: "subscription_invoices");

            migrationBuilder.RenameColumn(
                name: "max_ai_conversions_per_month",
                table: "plans",
                newName: "ai_credits_per_month");

            // A conversion was worth about 22 credits (₹22, a medium chapter on the best model), so 60 a month becomes 1,320.
            migrationBuilder.Sql("UPDATE plans SET ai_credits_per_month = ai_credits_per_month * 22 WHERE ai_credits_per_month IS NOT NULL;");

            migrationBuilder.AddColumn<string>(
                name: "ai_default_tier",
                table: "tenants",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "balanced");

            migrationBuilder.AddColumn<int>(
                name: "ai_teacher_monthly_cap",
                table: "tenants",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ai_credits",
                table: "subscription_invoices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_tiers",
                table: "plans",
                type: "character varying(60)",
                maxLength: 60,
                nullable: false,
                defaultValue: "quick,balanced,best");

            migrationBuilder.AddColumn<int>(
                name: "ai_top_up_credits",
                table: "plans",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "ai_top_up_price",
                table: "plans",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "ai_credit_accounts",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    month_start_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    monthly_used = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    top_up_balance = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    debt = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    warned_month_start_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_credit_accounts", x => x.tenant_id);
                    table.ForeignKey(
                        name: "fk_ai_credit_accounts_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ai_credit_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    credits = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    tier = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    model = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    input_tokens = table.Column<long>(type: "bigint", nullable: false),
                    output_tokens = table.Column<long>(type: "bigint", nullable: false),
                    cost_usd = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    open = table.Column<bool>(type: "boolean", nullable: false),
                    hold_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_credit_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_ai_credit_entries_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_subscription_invoices_subscription_id_period_start",
                table: "subscription_invoices",
                columns: new[] { "subscription_id", "period_start" },
                unique: true,
                filter: "status <> 'Void' AND ai_credits IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_ai_credit_entries_open_holds",
                table: "ai_credit_entries",
                column: "tenant_id",
                filter: "open");

            migrationBuilder.CreateIndex(
                name: "ix_ai_credit_entries_tenant_id_created_at_utc",
                table: "ai_credit_entries",
                columns: new[] { "tenant_id", "created_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_credit_accounts");

            migrationBuilder.DropTable(
                name: "ai_credit_entries");

            migrationBuilder.DropIndex(
                name: "ix_subscription_invoices_subscription_id_period_start",
                table: "subscription_invoices");

            migrationBuilder.DropColumn(
                name: "ai_default_tier",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "ai_teacher_monthly_cap",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "ai_credits",
                table: "subscription_invoices");

            migrationBuilder.DropColumn(
                name: "ai_tiers",
                table: "plans");

            migrationBuilder.DropColumn(
                name: "ai_top_up_credits",
                table: "plans");

            migrationBuilder.DropColumn(
                name: "ai_top_up_price",
                table: "plans");

            migrationBuilder.Sql("UPDATE plans SET ai_credits_per_month = ai_credits_per_month / 22 WHERE ai_credits_per_month IS NOT NULL;");

            migrationBuilder.RenameColumn(
                name: "ai_credits_per_month",
                table: "plans",
                newName: "max_ai_conversions_per_month");

            migrationBuilder.CreateTable(
                name: "teaching_ai_conversions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_teaching_ai_conversions", x => x.id);
                    table.ForeignKey(
                        name: "fk_teaching_ai_conversions_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_subscription_invoices_subscription_id_period_start",
                table: "subscription_invoices",
                columns: new[] { "subscription_id", "period_start" },
                unique: true,
                filter: "status <> 'Void'");

            migrationBuilder.CreateIndex(
                name: "ix_teaching_ai_conversions_tenant_id_created_at_utc",
                table: "teaching_ai_conversions",
                columns: new[] { "tenant_id", "created_at_utc" });
        }
    }
}
