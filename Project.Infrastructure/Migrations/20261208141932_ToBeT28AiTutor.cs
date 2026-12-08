using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Project.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ToBeT28AiTutor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AiArtifacts_Kind",
                table: "AiArtifacts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AiArtifacts_Status",
                table: "AiArtifacts");

            migrationBuilder.AddColumn<string>(
                name: "ApprovedContentJson",
                table: "AiArtifacts",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SelectionKey",
                table: "AiArtifacts",
                type: "varchar(400)",
                unicode: false,
                maxLength: 400,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AiTutorEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    QuestionId = table.Column<int>(type: "int", nullable: false),
                    SubjectId = table.Column<int>(type: "int", nullable: false),
                    ArtifactId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Source = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ContextId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Action = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    AtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiTutorEvents", x => x.Id);
                    table.CheckConstraint("CK_AiTutorEvents_Action", "[Action] IN (N'shown',N'opened',N'level2',N'level3',N'helpful',N'notHelpful',N'report')");
                    table.CheckConstraint("CK_AiTutorEvents_Source", "[Source] IN (N'practice',N'practiceReview',N'examReview',N'notebook')");
                    table.ForeignKey(
                        name: "FK_AiTutorEvents_AiArtifacts_ArtifactId",
                        column: x => x.ArtifactId,
                        principalTable: "AiArtifacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AiTutorEvents_Questions_QuestionId",
                        column: x => x.QuestionId,
                        principalTable: "Questions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AiTutorEvents_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiArtifacts_QuestionId_Kind_SelectionKey",
                table: "AiArtifacts",
                columns: new[] { "QuestionId", "Kind", "SelectionKey" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_AiArtifacts_Kind",
                table: "AiArtifacts",
                sql: "[Kind] IN (N'optionExplanation',N'tutorHint')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AiArtifacts_Status",
                table: "AiArtifacts",
                sql: "[Status] IN (N'draft',N'approved',N'rejected',N'flagged',N'hidden')");

            migrationBuilder.CreateIndex(
                name: "IX_AiTutorEvents_ArtifactId",
                table: "AiTutorEvents",
                column: "ArtifactId");

            migrationBuilder.CreateIndex(
                name: "IX_AiTutorEvents_QuestionId",
                table: "AiTutorEvents",
                column: "QuestionId");

            migrationBuilder.CreateIndex(
                name: "IX_AiTutorEvents_SubjectId_AtUtc",
                table: "AiTutorEvents",
                columns: new[] { "SubjectId", "AtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AiTutorEvents_UserId_QuestionId_Source_Action",
                table: "AiTutorEvents",
                columns: new[] { "UserId", "QuestionId", "Source", "Action" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiTutorEvents");

            // Gia sư AI (T28) không có chỗ trong ràng buộc cũ — xóa trước khi khôi phục ràng buộc T27
            migrationBuilder.Sql("DELETE FROM dbo.AiArtifacts WHERE Kind = N'tutorHint' OR Status IN (N'flagged', N'hidden');");

            migrationBuilder.DropIndex(
                name: "IX_AiArtifacts_QuestionId_Kind_SelectionKey",
                table: "AiArtifacts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AiArtifacts_Kind",
                table: "AiArtifacts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AiArtifacts_Status",
                table: "AiArtifacts");

            migrationBuilder.DropColumn(
                name: "ApprovedContentJson",
                table: "AiArtifacts");

            migrationBuilder.DropColumn(
                name: "SelectionKey",
                table: "AiArtifacts");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AiArtifacts_Kind",
                table: "AiArtifacts",
                sql: "[Kind] IN (N'optionExplanation')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AiArtifacts_Status",
                table: "AiArtifacts",
                sql: "[Status] IN (N'draft',N'approved',N'rejected')");
        }
    }
}
