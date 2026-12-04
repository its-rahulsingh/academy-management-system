using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Academy.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class LectureSlides : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "deck_id",
                table: "lectures",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "slide_count",
                table: "lectures",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "slides_shown",
                table: "lectures",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "ix_lectures_deck_id",
                table: "lectures",
                column: "deck_id");

            migrationBuilder.AddForeignKey(
                name: "fk_lectures_teaching_decks_deck_id",
                table: "lectures",
                column: "deck_id",
                principalTable: "teaching_decks",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_lectures_teaching_decks_deck_id",
                table: "lectures");

            migrationBuilder.DropIndex(
                name: "ix_lectures_deck_id",
                table: "lectures");

            migrationBuilder.DropColumn(
                name: "deck_id",
                table: "lectures");

            migrationBuilder.DropColumn(
                name: "slide_count",
                table: "lectures");

            migrationBuilder.DropColumn(
                name: "slides_shown",
                table: "lectures");
        }
    }
}
