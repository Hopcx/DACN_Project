using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Project.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ToBeT21PartialScoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ScoreFraction",
                table: "QuestionOutcomes",
                type: "decimal(5,4)",
                precision: 5,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "TimeOnQuestionMs",
                table: "QuestionOutcomes",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Score",
                table: "PracticeSessions",
                type: "decimal(9,2)",
                precision: 9,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "ScoringPolicy",
                table: "Exams",
                type: "tinyint",
                nullable: false,
                defaultValue: (byte)0);

            // T21 (QT21-4): không chấm lại dữ liệu cũ — kết quả cũ là tất cả-hoặc-không, nên tỉ lệ = 1 nếu đúng, 0 nếu sai;
            // phiên luyện tập đã chốt có điểm = số câu đúng (mỗi câu 1 điểm). Đề cũ giữ ScoringPolicy = 0.
            migrationBuilder.Sql("UPDATE dbo.QuestionOutcomes SET ScoreFraction = CASE WHEN IsCorrect = 1 THEN 1 ELSE 0 END;");
            migrationBuilder.Sql("UPDATE dbo.PracticeSessions SET Score = CorrectCount WHERE CorrectCount IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // T21: code trước T21 không đọc ScoringPolicy trong snapshot v8 nên sẽ chấm lại bài của đề chấm từng phần thành
            // tất cả-hoặc-không. Đã có lượt thi của đề như vậy thì không cho rollback tự động.
            migrationBuilder.Sql(@"IF EXISTS (SELECT 1 FROM dbo.Exams e WHERE e.ScoringPolicy = 1 AND EXISTS (SELECT 1 FROM dbo.ExamAttempts a WHERE a.ExamId = e.Id))
    THROW 50021, N'T21 rollback blocked: partial-credit exams already have attempts.', 1;");

            migrationBuilder.DropColumn(
                name: "ScoreFraction",
                table: "QuestionOutcomes");

            migrationBuilder.DropColumn(
                name: "TimeOnQuestionMs",
                table: "QuestionOutcomes");

            migrationBuilder.DropColumn(
                name: "Score",
                table: "PracticeSessions");

            migrationBuilder.DropColumn(
                name: "ScoringPolicy",
                table: "Exams");
        }
    }
}
