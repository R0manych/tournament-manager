using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zettel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddHemagonIds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HemagonNominationId",
                table: "Tournaments",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HemagonTournamentId",
                table: "Tournaments",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HemagonId",
                table: "Fighters",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HemagonUsername",
                table: "Fighters",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tournaments_HemagonTournamentId_HemagonNominationId",
                table: "Tournaments",
                columns: new[] { "HemagonTournamentId", "HemagonNominationId" },
                unique: true,
                filter: "\"HemagonTournamentId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Tournament_HemagonPairComplete",
                table: "Tournaments",
                sql: "(\"HemagonTournamentId\" IS NULL) = (\"HemagonNominationId\" IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_Fighters_HemagonId",
                table: "Fighters",
                column: "HemagonId",
                unique: true,
                filter: "\"HemagonId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Tournaments_HemagonTournamentId_HemagonNominationId",
                table: "Tournaments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Tournament_HemagonPairComplete",
                table: "Tournaments");

            migrationBuilder.DropIndex(
                name: "IX_Fighters_HemagonId",
                table: "Fighters");

            migrationBuilder.DropColumn(
                name: "HemagonNominationId",
                table: "Tournaments");

            migrationBuilder.DropColumn(
                name: "HemagonTournamentId",
                table: "Tournaments");

            migrationBuilder.DropColumn(
                name: "HemagonId",
                table: "Fighters");

            migrationBuilder.DropColumn(
                name: "HemagonUsername",
                table: "Fighters");
        }
    }
}
