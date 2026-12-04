using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Academy.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ClassWritingAndLogoOnAllPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "custom_branding",
                table: "plans");

            migrationBuilder.CreateTable(
                name: "teaching_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    deck_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    snapshot_json = table.Column<string>(type: "jsonb", nullable: false),
                    shared = table.Column<bool>(type: "boolean", nullable: false),
                    ink_slides = table.Column<int>(type: "integer", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_teaching_sessions", x => x.id);
                    table.ForeignKey(
                        name: "fk_teaching_sessions_teaching_decks_deck_id",
                        column: x => x.deck_id,
                        principalTable: "teaching_decks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_teaching_sessions_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "teaching_session_inks",
                columns: table => new
                {
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    slide = table.Column<int>(type: "integer", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    strokes_json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_teaching_session_inks", x => new { x.session_id, x.slide });
                    table.ForeignKey(
                        name: "fk_teaching_session_inks_teaching_sessions_session_id",
                        column: x => x.session_id,
                        principalTable: "teaching_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_teaching_session_inks_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_teaching_session_inks_tenant_id",
                table: "teaching_session_inks",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_teaching_sessions_deck_id",
                table: "teaching_sessions",
                column: "deck_id");

            migrationBuilder.CreateIndex(
                name: "ix_teaching_sessions_tenant_id_deck_id",
                table: "teaching_sessions",
                columns: new[] { "tenant_id", "deck_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "teaching_session_inks");

            migrationBuilder.DropTable(
                name: "teaching_sessions");

            migrationBuilder.AddColumn<bool>(
                name: "custom_branding",
                table: "plans",
                type: "boolean",
                nullable: false,
                defaultValue: true);
        }
    }
}
