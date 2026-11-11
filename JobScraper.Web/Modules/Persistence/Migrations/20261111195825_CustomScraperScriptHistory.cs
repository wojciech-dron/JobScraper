using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobScraper.Migrations
{
    /// <inheritdoc />
    public partial class CustomScraperScriptHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CustomScraperScriptHistories",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CustomScraperConfigId = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ListScraperScript = table.Column<string>(type: "TEXT", maxLength: 10000, nullable: false),
                    DetailsScraperScript = table.Column<string>(type: "TEXT", maxLength: 10000, nullable: true),
                    PaginationScript = table.Column<string>(type: "TEXT", maxLength: 10000, nullable: true),
                    DetailsScrapingEnabled = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomScraperScriptHistories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustomScraperScriptHistories_CustomScraperConfigs_CustomScraperConfigId",
                        column: x => x.CustomScraperConfigId,
                        principalTable: "CustomScraperConfigs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CustomScraperScriptHistories_CustomScraperConfigId_CreatedAt_Id",
                table: "CustomScraperScriptHistories",
                columns: new[] { "CustomScraperConfigId", "CreatedAt", "Id" },
                descending: new[] { false, true, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CustomScraperScriptHistories");
        }
    }
}
