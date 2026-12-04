using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Project.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ToBeT22ItemAnalysisIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_QuestionOutcomes_User_Subject_Finished",
                table: "QuestionOutcomes");

            migrationBuilder.CreateIndex(
                name: "IX_QuestionOutcomes_Kind_Question",
                table: "QuestionOutcomes",
                columns: new[] { "SourceKind", "SourceQuestionId" })
                .Annotation("SqlServer:Include", new[] { "FinishedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_QuestionOutcomes_User_Subject_Finished",
                table: "QuestionOutcomes",
                columns: new[] { "UserId", "SubjectId", "FinishedAtUtc" })
                .Annotation("SqlServer:Include", new[] { "SourceKind", "SourceId", "ChapterId", "TagIdsJson", "IsCorrect", "ClassificationSource", "ScoreFraction" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_QuestionOutcomes_Kind_Question",
                table: "QuestionOutcomes");

            migrationBuilder.DropIndex(
                name: "IX_QuestionOutcomes_User_Subject_Finished",
                table: "QuestionOutcomes");

            migrationBuilder.CreateIndex(
                name: "IX_QuestionOutcomes_User_Subject_Finished",
                table: "QuestionOutcomes",
                columns: new[] { "UserId", "SubjectId", "FinishedAtUtc" })
                .Annotation("SqlServer:Include", new[] { "SourceKind", "SourceId", "ChapterId", "TagIdsJson", "IsCorrect", "ClassificationSource" });
        }
    }
}
