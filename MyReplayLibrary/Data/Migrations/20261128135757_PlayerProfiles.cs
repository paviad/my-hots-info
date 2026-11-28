using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MyReplayLibrary.Data.Migrations
{
    /// <inheritdoc />
    public partial class PlayerProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlayerProfiles",
                columns: table => new
                {
                    PlayerId = table.Column<int>(type: "INTEGER", nullable: false),
                    SummaryAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    PlayerLevel = table.Column<int>(type: "INTEGER", nullable: true),
                    Rank = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    GamesPlayed = table.Column<int>(type: "INTEGER", nullable: true),
                    MostPlayedJson = table.Column<string>(type: "TEXT", nullable: true),
                    RosterAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    RosterJson = table.Column<string>(type: "TEXT", nullable: true),
                    MatchesAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    MatchesJson = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlayerProfiles", x => x.PlayerId);
                    table.ForeignKey(
                        name: "FK_PlayerProfiles_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlayerProfiles");
        }
    }
}
