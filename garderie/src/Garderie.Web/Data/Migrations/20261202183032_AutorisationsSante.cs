using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Garderie.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AutorisationsSante : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Autorisations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EnfantId = table.Column<int>(type: "INTEGER", nullable: false),
                    Type = table.Column<int>(type: "INTEGER", nullable: false),
                    Choix = table.Column<int>(type: "INTEGER", nullable: true),
                    Marque = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Duree = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    NomParent = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    SignatureFichier = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    SigneLe = table.Column<DateTime>(type: "TEXT", nullable: false),
                    SigneSurPlace = table.Column<bool>(type: "INTEGER", nullable: false),
                    IpParent = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Autorisations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Autorisations_Enfants_EnfantId",
                        column: x => x.EnfantId,
                        principalTable: "Enfants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LiensAutorisations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EnfantId = table.Column<int>(type: "INTEGER", nullable: false),
                    Type = table.Column<int>(type: "INTEGER", nullable: false),
                    But = table.Column<int>(type: "INTEGER", nullable: false),
                    JetonHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CreeLe = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpireLe = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UtiliseLe = table.Column<DateTime>(type: "TEXT", nullable: true),
                    AnnuleLe = table.Column<DateTime>(type: "TEXT", nullable: true),
                    EnvoyeA = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    SurPlace = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LiensAutorisations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LiensAutorisations_Enfants_EnfantId",
                        column: x => x.EnfantId,
                        principalTable: "Enfants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Pesees",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EnfantId = table.Column<int>(type: "INTEGER", nullable: false),
                    PoidsKg = table.Column<decimal>(type: "TEXT", precision: 5, scale: 1, nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Initiales = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    CreeLe = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Pesees", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Pesees_Enfants_EnfantId",
                        column: x => x.EnfantId,
                        principalTable: "Enfants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Autorisations_EnfantId",
                table: "Autorisations",
                column: "EnfantId");

            migrationBuilder.CreateIndex(
                name: "IX_LiensAutorisations_EnfantId",
                table: "LiensAutorisations",
                column: "EnfantId");

            migrationBuilder.CreateIndex(
                name: "IX_LiensAutorisations_JetonHash",
                table: "LiensAutorisations",
                column: "JetonHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Pesees_EnfantId",
                table: "Pesees",
                column: "EnfantId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Autorisations");

            migrationBuilder.DropTable(
                name: "LiensAutorisations");

            migrationBuilder.DropTable(
                name: "Pesees");
        }
    }
}
