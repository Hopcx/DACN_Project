using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Project.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ToBeT26Accommodations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AltText",
                table: "QuestionMedia",
                type: "nvarchar(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AltText",
                table: "QuestionGroupMedia",
                type: "nvarchar(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ExtraTimePercent",
                table: "PracticeSessions",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ExtraMinutesGranted",
                table: "ExamAttempts",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ExtraTimePercent",
                table: "ExamAttempts",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "StudentAccommodations",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExtraTimePercent = table.Column<int>(type: "int", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StudentAccommodations", x => x.UserId);
                    table.CheckConstraint("CK_StudentAccommodations_Percent", "[ExtraTimePercent] IN (0,25,50,100)");
                    table.ForeignKey(
                        name: "FK_StudentAccommodations_Users_UpdatedBy",
                        column: x => x.UpdatedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StudentAccommodations_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StudentAccommodations_UpdatedBy",
                table: "StudentAccommodations",
                column: "UpdatedBy");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StudentAccommodations");

            migrationBuilder.DropColumn(
                name: "AltText",
                table: "QuestionMedia");

            migrationBuilder.DropColumn(
                name: "AltText",
                table: "QuestionGroupMedia");

            migrationBuilder.DropColumn(
                name: "ExtraTimePercent",
                table: "PracticeSessions");

            migrationBuilder.DropColumn(
                name: "ExtraMinutesGranted",
                table: "ExamAttempts");

            migrationBuilder.DropColumn(
                name: "ExtraTimePercent",
                table: "ExamAttempts");
        }
    }
}
