using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Academy.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class TeachingStudioSharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "published_at_utc",
                table: "teaching_decks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "share_answers",
                table: "teaching_decks",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "max_ai_conversions_per_month",
                table: "plans",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "teaching_ai_conversions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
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

            migrationBuilder.CreateTable(
                name: "teaching_deck_courses",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    deck_id = table.Column<Guid>(type: "uuid", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_teaching_deck_courses", x => new { x.tenant_id, x.deck_id, x.course_id });
                    table.ForeignKey(
                        name: "fk_teaching_deck_courses_courses_course_id",
                        column: x => x.course_id,
                        principalTable: "courses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_teaching_deck_courses_teaching_decks_deck_id",
                        column: x => x.deck_id,
                        principalTable: "teaching_decks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_teaching_deck_courses_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_teaching_ai_conversions_tenant_id_created_at_utc",
                table: "teaching_ai_conversions",
                columns: new[] { "tenant_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_teaching_deck_courses_course_id",
                table: "teaching_deck_courses",
                column: "course_id");

            migrationBuilder.CreateIndex(
                name: "ix_teaching_deck_courses_deck_id",
                table: "teaching_deck_courses",
                column: "deck_id");

            migrationBuilder.CreateIndex(
                name: "ix_teaching_deck_courses_tenant_id_course_id",
                table: "teaching_deck_courses",
                columns: new[] { "tenant_id", "course_id" });

            // Existing plans keep the allowance every academy had before plans set it (60 a month); the free plan
            // gets a small taste. AI costs money per conversion, so no existing plan becomes unlimited by accident.
            migrationBuilder.Sql("UPDATE plans SET max_ai_conversions_per_month = CASE WHEN code = 'free' THEN 10 ELSE 60 END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "teaching_ai_conversions");

            migrationBuilder.DropTable(
                name: "teaching_deck_courses");

            migrationBuilder.DropColumn(
                name: "published_at_utc",
                table: "teaching_decks");

            migrationBuilder.DropColumn(
                name: "share_answers",
                table: "teaching_decks");

            migrationBuilder.DropColumn(
                name: "max_ai_conversions_per_month",
                table: "plans");
        }
    }
}
