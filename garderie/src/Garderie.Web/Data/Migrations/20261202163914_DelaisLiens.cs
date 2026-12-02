using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Garderie.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class DelaisLiens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LienContratJours",
                table: "Parametres",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LienFicheHeures",
                table: "Parametres",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SignatureSurPlaceMinutes",
                table: "Parametres",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LienContratJours",
                table: "Parametres");

            migrationBuilder.DropColumn(
                name: "LienFicheHeures",
                table: "Parametres");

            migrationBuilder.DropColumn(
                name: "SignatureSurPlaceMinutes",
                table: "Parametres");
        }
    }
}
