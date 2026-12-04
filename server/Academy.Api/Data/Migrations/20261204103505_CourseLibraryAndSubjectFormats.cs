using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Academy.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class CourseLibraryAndSubjectFormats : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "chapter_id",
                table: "teaching_decks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "subject_id",
                table: "teaching_decks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "visibility",
                table: "teaching_decks",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Draft");

            migrationBuilder.AddColumn<string>(
                name: "slide_format",
                table: "subjects",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "theory");

            migrationBuilder.AddColumn<string>(
                name: "slide_guide",
                table: "subjects",
                type: "character varying(600)",
                maxLength: 600,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "teaching_access",
                table: "faculty",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.CreateIndex(
                name: "ix_teaching_decks_chapter_id",
                table: "teaching_decks",
                column: "chapter_id");

            migrationBuilder.CreateIndex(
                name: "ix_teaching_decks_subject_id",
                table: "teaching_decks",
                column: "subject_id");

            migrationBuilder.CreateIndex(
                name: "ix_teaching_decks_tenant_id_subject_id",
                table: "teaching_decks",
                columns: new[] { "tenant_id", "subject_id" });

            migrationBuilder.AddForeignKey(
                name: "fk_teaching_decks_subjects_subject_id",
                table: "teaching_decks",
                column: "subject_id",
                principalTable: "subjects",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_teaching_decks_syllabus_chapters_chapter_id",
                table: "teaching_decks",
                column: "chapter_id",
                principalTable: "syllabus_chapters",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            // Decks already shared with students stay shared; the rest start as drafts.
            migrationBuilder.Sql("update teaching_decks set visibility = 'Students' where published_at_utc is not null;");
            // Each subject gets the format its name suggests; the academy can change it.
            migrationBuilder.Sql("""
                update subjects set slide_format = case
                    when lower(name) ~ '(math|phys|chem|account|statistic)' then 'numericals'
                    when lower(name) ~ '(bio|geog|botany|zoology|science)' then 'diagrams'
                    else 'theory' end;
                """);
            // Older decks typed their subject by hand: link them to the subject of the same name.
            migrationBuilder.Sql("""
                update teaching_decks d set subject_id = s.id
                from subjects s
                where s.tenant_id = d.tenant_id and lower(s.name) = lower(trim(d.subject)) and d.subject_id is null;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_teaching_decks_subjects_subject_id",
                table: "teaching_decks");

            migrationBuilder.DropForeignKey(
                name: "fk_teaching_decks_syllabus_chapters_chapter_id",
                table: "teaching_decks");

            migrationBuilder.DropIndex(
                name: "ix_teaching_decks_chapter_id",
                table: "teaching_decks");

            migrationBuilder.DropIndex(
                name: "ix_teaching_decks_subject_id",
                table: "teaching_decks");

            migrationBuilder.DropIndex(
                name: "ix_teaching_decks_tenant_id_subject_id",
                table: "teaching_decks");

            migrationBuilder.DropColumn(
                name: "chapter_id",
                table: "teaching_decks");

            migrationBuilder.DropColumn(
                name: "subject_id",
                table: "teaching_decks");

            migrationBuilder.DropColumn(
                name: "visibility",
                table: "teaching_decks");

            migrationBuilder.DropColumn(
                name: "slide_format",
                table: "subjects");

            migrationBuilder.DropColumn(
                name: "slide_guide",
                table: "subjects");

            migrationBuilder.DropColumn(
                name: "teaching_access",
                table: "faculty");
        }
    }
}
