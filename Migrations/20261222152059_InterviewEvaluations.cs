using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HireTrack.Migrations
{
    /// <inheritdoc />
    public partial class InterviewEvaluations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Evaluations",
                columns: table => new
                {
                    InterviewId = table.Column<int>(type: "integer", nullable: false),
                    AuthorId = table.Column<int>(type: "integer", nullable: false),
                    AuthorName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Knowledge = table.Column<int>(type: "integer", nullable: false),
                    ProblemSolving = table.Column<int>(type: "integer", nullable: false),
                    Practical = table.Column<int>(type: "integer", nullable: false),
                    Communication = table.Column<int>(type: "integer", nullable: false),
                    Strengths = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Improvements = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Evaluations", x => x.InterviewId);
                    table.CheckConstraint("CK_EvaluationRevision", " \"Revision\" > 0 ");
                    table.CheckConstraint("CK_EvaluationScores", "\"Knowledge\" BETWEEN 1 AND 5 AND \"ProblemSolving\" BETWEEN 1 AND 5\nAND \"Practical\" BETWEEN 1 AND 5 AND \"Communication\" BETWEEN 1 AND 5");
                    table.ForeignKey(
                        name: "FK_Evaluations_Accounts_AuthorId",
                        column: x => x.AuthorId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Evaluations_Interviews_InterviewId",
                        column: x => x.InterviewId,
                        principalTable: "Interviews",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SkillRating",
                columns: table => new
                {
                    InterviewId = table.Column<int>(type: "integer", nullable: false),
                    Skill = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Score = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SkillRating", x => new { x.InterviewId, x.Skill });
                    table.CheckConstraint("CK_SkillScore", " \"Score\" BETWEEN 1 AND 5 ");
                    table.ForeignKey(
                        name: "FK_SkillRating_Evaluations_InterviewId",
                        column: x => x.InterviewId,
                        principalTable: "Evaluations",
                        principalColumn: "InterviewId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Evaluations_AuthorId",
                table: "Evaluations",
                column: "AuthorId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SkillRating");

            migrationBuilder.DropTable(
                name: "Evaluations");
        }
    }
}
