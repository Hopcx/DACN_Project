using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Project.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ToBeT23ReviewCards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_QuestionOutcomes_SourceKind",
                table: "QuestionOutcomes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PracticeSessions_Kind",
                table: "PracticeSessions");

            migrationBuilder.AddColumn<byte>(
                name: "Confidence",
                table: "QuestionOutcomes",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "CbmScore",
                table: "PracticeSessions",
                type: "decimal(9,2)",
                precision: 9,
                scale: 2,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ReviewCards",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceQuestionId = table.Column<int>(type: "int", nullable: false),
                    SubjectId = table.Column<int>(type: "int", nullable: false),
                    Stability = table.Column<double>(type: "float", nullable: true),
                    Difficulty = table.Column<double>(type: "float", nullable: true),
                    DueAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastReviewAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Reps = table.Column<int>(type: "int", nullable: false),
                    Lapses = table.Column<int>(type: "int", nullable: false),
                    InNotebook = table.Column<bool>(type: "bit", nullable: false),
                    Origin = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    ReasonCode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    Note = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    CorrectStreak = table.Column<int>(type: "int", nullable: false),
                    LastCorrectAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    WrongCount = table.Column<int>(type: "int", nullable: false),
                    LastWrongAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastWrongSourceKind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    ResolvedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReviewCards", x => new { x.UserId, x.SourceQuestionId });
                    table.CheckConstraint("CK_ReviewCards_Origin", "[Origin] IN ('wrong','manual')");
                    table.CheckConstraint("CK_ReviewCards_Reason", "[ReasonCode] IS NULL OR [ReasonCode] IN ('notLearned','misconception','misread','calculation','guess')");
                    table.ForeignKey(
                        name: "FK_ReviewCards_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReviewCardSources",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceKind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AppliedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReviewCardSources", x => new { x.UserId, x.SourceKind, x.SourceId });
                    table.CheckConstraint("CK_ReviewCardSources_SourceKind", "[SourceKind] IN ('exam','practice','mock','review')");
                    table.ForeignKey(
                        name: "FK_ReviewCardSources_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QuestionOutcomes_Question_Finished",
                table: "QuestionOutcomes",
                columns: new[] { "SourceQuestionId", "FinishedAtUtc" })
                .Annotation("SqlServer:Include", new[] { "TimeOnQuestionMs" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_QuestionOutcomes_Confidence",
                table: "QuestionOutcomes",
                sql: "[Confidence] IS NULL OR [Confidence] BETWEEN 1 AND 3");

            migrationBuilder.AddCheckConstraint(
                name: "CK_QuestionOutcomes_SourceKind",
                table: "QuestionOutcomes",
                sql: "[SourceKind] IN ('exam','practice','mock','review')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PracticeSessions_Kind",
                table: "PracticeSessions",
                sql: "[Kind] IN ('practice','mock','review')");

            migrationBuilder.CreateIndex(
                name: "IX_ReviewCards_UserId_SubjectId_DueAtUtc",
                table: "ReviewCards",
                columns: new[] { "UserId", "SubjectId", "DueAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ReviewCards_UserId_SubjectId_InNotebook",
                table: "ReviewCards",
                columns: new[] { "UserId", "SubjectId", "InNotebook" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReviewCards");

            migrationBuilder.DropTable(
                name: "ReviewCardSources");

            migrationBuilder.DropIndex(
                name: "IX_QuestionOutcomes_Question_Finished",
                table: "QuestionOutcomes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_QuestionOutcomes_Confidence",
                table: "QuestionOutcomes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_QuestionOutcomes_SourceKind",
                table: "QuestionOutcomes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PracticeSessions_Kind",
                table: "PracticeSessions");

            migrationBuilder.DropColumn(
                name: "Confidence",
                table: "QuestionOutcomes");

            migrationBuilder.DropColumn(
                name: "CbmScore",
                table: "PracticeSessions");

            // Review T23: rollback bỏ dữ liệu ôn tập (Kind/SourceKind 'review') để ràng buộc cũ áp được
            migrationBuilder.Sql("DELETE FROM [QuestionOutcomes] WHERE [SourceKind] = 'review';");
            migrationBuilder.Sql("DELETE FROM [PracticeSessions] WHERE [Kind] = 'review';");

            migrationBuilder.AddCheckConstraint(
                name: "CK_QuestionOutcomes_SourceKind",
                table: "QuestionOutcomes",
                sql: "[SourceKind] IN ('exam','practice','mock')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PracticeSessions_Kind",
                table: "PracticeSessions",
                sql: "[Kind] IN ('practice','mock')");
        }
    }
}
