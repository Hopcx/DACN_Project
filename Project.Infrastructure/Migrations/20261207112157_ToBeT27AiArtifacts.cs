using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Project.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ToBeT27AiArtifacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Explanation",
                table: "Answers",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AiArtifacts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    QuestionId = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Model = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    PromptVersion = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    InputHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ContentJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    InputTokens = table.Column<int>(type: "int", nullable: false),
                    OutputTokens = table.Column<int>(type: "int", nullable: false),
                    CacheReadTokens = table.Column<int>(type: "int", nullable: false),
                    CostMicroUsd = table.Column<long>(type: "bigint", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReviewedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReviewedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiArtifacts", x => x.Id);
                    table.CheckConstraint("CK_AiArtifacts_Kind", "[Kind] IN (N'optionExplanation')");
                    table.CheckConstraint("CK_AiArtifacts_Status", "[Status] IN (N'draft',N'approved',N'rejected')");
                    table.CheckConstraint("CK_AiArtifacts_Tokens", "[InputTokens] >= 0 AND [OutputTokens] >= 0 AND [CacheReadTokens] >= 0 AND [CostMicroUsd] >= 0");
                    table.ForeignKey(
                        name: "FK_AiArtifacts_Questions_QuestionId",
                        column: x => x.QuestionId,
                        principalTable: "Questions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AiArtifacts_Users_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AiArtifacts_Users_ReviewedBy",
                        column: x => x.ReviewedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiArtifacts_CreatedAtUtc",
                table: "AiArtifacts",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AiArtifacts_CreatedBy_CreatedAtUtc",
                table: "AiArtifacts",
                columns: new[] { "CreatedBy", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AiArtifacts_QuestionId_InputHash",
                table: "AiArtifacts",
                columns: new[] { "QuestionId", "InputHash" });

            migrationBuilder.CreateIndex(
                name: "IX_AiArtifacts_ReviewedBy",
                table: "AiArtifacts",
                column: "ReviewedBy");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiArtifacts");

            migrationBuilder.DropColumn(
                name: "Explanation",
                table: "Answers");
        }
    }
}
