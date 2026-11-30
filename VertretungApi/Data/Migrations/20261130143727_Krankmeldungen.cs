using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace VertretungApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class Krankmeldungen : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Meldungen",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SchuelerId = table.Column<int>(type: "integer", nullable: false),
                    VonDatum = table.Column<DateOnly>(type: "date", nullable: false),
                    VonStunde = table.Column<int>(type: "integer", nullable: true),
                    BisDatum = table.Column<DateOnly>(type: "date", nullable: false),
                    BisStunde = table.Column<int>(type: "integer", nullable: true),
                    Art = table.Column<int>(type: "integer", nullable: false),
                    Quelle = table.Column<int>(type: "integer", nullable: false),
                    GemeldetVon = table.Column<int>(type: "integer", nullable: false),
                    Weg = table.Column<int>(type: "integer", nullable: false),
                    ErfasstVon = table.Column<string>(type: "text", nullable: false),
                    ErfasstAm = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EntschuldigungId = table.Column<int>(type: "integer", nullable: true),
                    EntschuldigungAutomatisch = table.Column<bool>(type: "boolean", nullable: false),
                    KenntnisVon = table.Column<string>(type: "text", nullable: true),
                    KenntnisAm = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IstPseudo = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Meldungen", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Meldungen_Entschuldigungen_EntschuldigungId",
                        column: x => x.EntschuldigungId,
                        principalTable: "Entschuldigungen",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Meldungen_Schueler_SchuelerId",
                        column: x => x.SchuelerId,
                        principalTable: "Schueler",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Meldungen_BisDatum",
                table: "Meldungen",
                column: "BisDatum");

            migrationBuilder.CreateIndex(
                name: "IX_Meldungen_EntschuldigungId",
                table: "Meldungen",
                column: "EntschuldigungId");

            migrationBuilder.CreateIndex(
                name: "IX_Meldungen_ErfasstAm",
                table: "Meldungen",
                column: "ErfasstAm");

            migrationBuilder.CreateIndex(
                name: "IX_Meldungen_SchuelerId_VonDatum",
                table: "Meldungen",
                columns: new[] { "SchuelerId", "VonDatum" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Meldungen");
        }
    }
}
