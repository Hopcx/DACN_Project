using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Project.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ToBeT29ExamBlueprint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AiArtifacts_Kind",
                table: "AiArtifacts");

            migrationBuilder.AlterColumn<int>(
                name: "QuestionId",
                table: "AiArtifacts",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AddColumn<Guid>(
                name: "BatchId",
                table: "AiArtifacts",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SubjectId",
                table: "AiArtifacts",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ExamBlueprints",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExamId = table.Column<int>(type: "int", nullable: false),
                    CellsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TargetP = table.Column<decimal>(type: "decimal(4,3)", precision: 4, scale: 3, nullable: true),
                    ExposureDays = table.Column<int>(type: "int", nullable: false),
                    AllowExposed = table.Column<bool>(type: "bit", nullable: false),
                    VariantCount = table.Column<int>(type: "int", nullable: false),
                    MaxOverlapPercent = table.Column<int>(type: "int", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExamBlueprints", x => x.Id);
                    table.CheckConstraint("CK_ExamBlueprints_Params", "[ExposureDays] BETWEEN 0 AND 3650 AND [VariantCount] BETWEEN 1 AND 10 AND ([TargetP] IS NULL OR [TargetP] BETWEEN 0 AND 1) AND ([MaxOverlapPercent] IS NULL OR [MaxOverlapPercent] BETWEEN 0 AND 100)");
                    table.ForeignKey(
                        name: "FK_ExamBlueprints_Exams_ExamId",
                        column: x => x.ExamId,
                        principalTable: "Exams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ExamBlueprints_Users_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExamBlueprints_Users_UpdatedBy",
                        column: x => x.UpdatedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiArtifacts_SubjectId_Kind_Status",
                table: "AiArtifacts",
                columns: new[] { "SubjectId", "Kind", "Status" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_AiArtifacts_Draft",
                table: "AiArtifacts",
                sql: "[Kind] <> N'questionDraft' OR ([SubjectId] IS NOT NULL AND [BatchId] IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AiArtifacts_Kind",
                table: "AiArtifacts",
                sql: "[Kind] IN (N'optionExplanation',N'tutorHint',N'questionDraft')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AiArtifacts_Question",
                table: "AiArtifacts",
                sql: "[QuestionId] IS NOT NULL OR [Kind] = N'questionDraft'");

            migrationBuilder.CreateIndex(
                name: "IX_ExamBlueprints_CreatedBy",
                table: "ExamBlueprints",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_ExamBlueprints_ExamId",
                table: "ExamBlueprints",
                column: "ExamId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExamBlueprints_UpdatedBy",
                table: "ExamBlueprints",
                column: "UpdatedBy");

            migrationBuilder.AddForeignKey(
                name: "FK_AiArtifacts_Subjects_SubjectId",
                table: "AiArtifacts",
                column: "SubjectId",
                principalTable: "Subjects",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Rollback: dòng nháp câu AI (QuestionId có thể null, kind mới) phải xóa trước khi QuestionId về NOT NULL và constraint cũ.
            // Câu hỏi đã tạo giữ nguyên trong ngân hàng (mất nguồn gốc AI và lịch sử chi phí soạn câu của tháng).
            migrationBuilder.Sql("DELETE FROM dbo.AiArtifacts WHERE Kind = N'questionDraft' OR QuestionId IS NULL;");

            migrationBuilder.DropForeignKey(
                name: "FK_AiArtifacts_Subjects_SubjectId",
                table: "AiArtifacts");

            migrationBuilder.DropTable(
                name: "ExamBlueprints");

            migrationBuilder.DropIndex(
                name: "IX_AiArtifacts_SubjectId_Kind_Status",
                table: "AiArtifacts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AiArtifacts_Draft",
                table: "AiArtifacts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AiArtifacts_Kind",
                table: "AiArtifacts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AiArtifacts_Question",
                table: "AiArtifacts");

            migrationBuilder.DropColumn(
                name: "BatchId",
                table: "AiArtifacts");

            migrationBuilder.DropColumn(
                name: "SubjectId",
                table: "AiArtifacts");

            migrationBuilder.AlterColumn<int>(
                name: "QuestionId",
                table: "AiArtifacts",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_AiArtifacts_Kind",
                table: "AiArtifacts",
                sql: "[Kind] IN (N'optionExplanation',N'tutorHint')");
        }
    }
}
