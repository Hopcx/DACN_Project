using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Project.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ToBeT25Integrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AllowedNetworks",
                table: "Rooms",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "SecurityLevel",
                table: "ExamSchedules",
                type: "tinyint",
                nullable: false,
                defaultValue: (byte)0);

            migrationBuilder.AddColumn<int>(
                name: "ClientEventCount",
                table: "ExamAttempts",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ClientEventOverflow",
                table: "ExamAttempts",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "IntegrityFlags",
                table: "ExamAttempts",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastIp",
                table: "ExamAttempts",
                type: "nvarchar(45)",
                maxLength: 45,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SessionKeyHash",
                table: "ExamAttempts",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AttemptIntegrityEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AttemptId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Source = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    ClientAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Ip = table.Column<string>(type: "nvarchar(45)", maxLength: 45, nullable: true),
                    DetailJson = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    EventId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttemptIntegrityEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttemptIntegrityEvents_ExamAttempts_AttemptId",
                        column: x => x.AttemptId,
                        principalTable: "ExamAttempts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExamAttempts_IntegrityFlags",
                table: "ExamAttempts",
                column: "IntegrityFlags",
                filter: "[IntegrityFlags] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AttemptIntegrityEvents_AttemptId_RecordedAtUtc",
                table: "AttemptIntegrityEvents",
                columns: new[] { "AttemptId", "RecordedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "UX_AttemptIntegrityEvents_Event",
                table: "AttemptIntegrityEvents",
                columns: new[] { "AttemptId", "EventId" },
                unique: true,
                filter: "[EventId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttemptIntegrityEvents");

            migrationBuilder.DropIndex(
                name: "IX_ExamAttempts_IntegrityFlags",
                table: "ExamAttempts");

            migrationBuilder.DropColumn(
                name: "AllowedNetworks",
                table: "Rooms");

            migrationBuilder.DropColumn(
                name: "SecurityLevel",
                table: "ExamSchedules");

            migrationBuilder.DropColumn(
                name: "ClientEventCount",
                table: "ExamAttempts");

            migrationBuilder.DropColumn(
                name: "ClientEventOverflow",
                table: "ExamAttempts");

            migrationBuilder.DropColumn(
                name: "IntegrityFlags",
                table: "ExamAttempts");

            migrationBuilder.DropColumn(
                name: "LastIp",
                table: "ExamAttempts");

            migrationBuilder.DropColumn(
                name: "SessionKeyHash",
                table: "ExamAttempts");
        }
    }
}
