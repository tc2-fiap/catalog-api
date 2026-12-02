using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FiapGames.Catalog.Api.Infrastructure.Persistence.Migrations
{
    // Written by hand (the context has no design-time factory); the model snapshot was updated to match.
    [DbContext(typeof(GamesDbContext))]
    [Migration("20261202030000_AddGameRating")]
    public partial class AddGameRating : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "RatingAverage",
                schema: "catalog",
                table: "games",
                type: "numeric(3,2)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RatingCount",
                schema: "catalog",
                table: "games",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "RatingAverage", schema: "catalog", table: "games");
            migrationBuilder.DropColumn(name: "RatingCount", schema: "catalog", table: "games");
        }
    }
}
