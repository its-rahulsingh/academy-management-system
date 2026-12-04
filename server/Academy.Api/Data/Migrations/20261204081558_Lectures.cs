using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Academy.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Lectures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "lectures",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    start_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    end_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    faculty_id = table.Column<Guid>(type: "uuid", nullable: true),
                    subject_id = table.Column<Guid>(type: "uuid", nullable: true),
                    topic = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    clock_id = table.Column<Guid>(type: "uuid", nullable: true),
                    teaching_session_id = table.Column<Guid>(type: "uuid", nullable: true),
                    roll_taken_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    roll_taken_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_lectures", x => x.id);
                    table.ForeignKey(
                        name: "fk_lectures_faculty_clocks_clock_id",
                        column: x => x.clock_id,
                        principalTable: "faculty_clocks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_lectures_faculty_faculty_id",
                        column: x => x.faculty_id,
                        principalTable: "faculty",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_lectures_subjects_subject_id",
                        column: x => x.subject_id,
                        principalTable: "subjects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_lectures_teaching_sessions_teaching_session_id",
                        column: x => x.teaching_session_id,
                        principalTable: "teaching_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_lectures_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "lecture_attendance",
                columns: table => new
                {
                    lecture_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mark = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_lecture_attendance", x => new { x.lecture_id, x.student_id });
                    table.ForeignKey(
                        name: "fk_lecture_attendance_lectures_lecture_id",
                        column: x => x.lecture_id,
                        principalTable: "lectures",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_lecture_attendance_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_lecture_attendance_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "lecture_courses",
                columns: table => new
                {
                    lecture_id = table.Column<Guid>(type: "uuid", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_lecture_courses", x => new { x.lecture_id, x.course_id });
                    table.ForeignKey(
                        name: "fk_lecture_courses_courses_course_id",
                        column: x => x.course_id,
                        principalTable: "courses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_lecture_courses_lectures_lecture_id",
                        column: x => x.lecture_id,
                        principalTable: "lectures",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_lecture_courses_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_lecture_attendance_student_id",
                table: "lecture_attendance",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "ix_lecture_attendance_tenant_id_student_id",
                table: "lecture_attendance",
                columns: new[] { "tenant_id", "student_id" });

            migrationBuilder.CreateIndex(
                name: "ix_lecture_courses_course_id",
                table: "lecture_courses",
                column: "course_id");

            migrationBuilder.CreateIndex(
                name: "ix_lecture_courses_tenant_id_course_id",
                table: "lecture_courses",
                columns: new[] { "tenant_id", "course_id" });

            migrationBuilder.CreateIndex(
                name: "ix_lectures_clock_id",
                table: "lectures",
                column: "clock_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_lectures_faculty_id",
                table: "lectures",
                column: "faculty_id");

            migrationBuilder.CreateIndex(
                name: "ix_lectures_subject_id",
                table: "lectures",
                column: "subject_id");

            migrationBuilder.CreateIndex(
                name: "ix_lectures_teaching_session_id",
                table: "lectures",
                column: "teaching_session_id");

            migrationBuilder.CreateIndex(
                name: "ix_lectures_tenant_id_date",
                table: "lectures",
                columns: new[] { "tenant_id", "date" });

            // Classes clocked in before lectures existed become lectures too (without courses or a roll), so the
            // day view shows the full history. India time gives the date.
            migrationBuilder.Sql("""
                INSERT INTO lectures (id, date, start_at_utc, end_at_utc, faculty_id, subject_id, topic, clock_id, created_at_utc, tenant_id, created_by_user_id)
                SELECT gen_random_uuid(), (c.in_at_utc + interval '5 hours 30 minutes')::date, c.in_at_utc,
                       CASE WHEN c.session_id IS NULL THEN NULL ELSE COALESCE(c.corrected_end_utc, c.out_at_utc) END,
                       c.faculty_id, c.subject_id, COALESCE(LEFT(s.topic, 200), ''), c.id, c.created_at_utc, c.tenant_id, c.created_by_user_id
                FROM faculty_clocks c
                LEFT JOIN faculty_sessions s ON s.id = c.session_id;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "lecture_attendance");

            migrationBuilder.DropTable(
                name: "lecture_courses");

            migrationBuilder.DropTable(
                name: "lectures");
        }
    }
}
