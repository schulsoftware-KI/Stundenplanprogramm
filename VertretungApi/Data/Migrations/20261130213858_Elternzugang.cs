using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace VertretungApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class Elternzugang : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ElternNachVolljaehrigkeit",
                table: "Schueler",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ElternZustimmungAm",
                table: "Schueler",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "VolljaehrigAb",
                table: "Schueler",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ElternCodes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SchuelerId = table.Column<int>(type: "integer", nullable: false),
                    CodeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ErstelltVon = table.Column<string>(type: "text", nullable: false),
                    ErstelltAm = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    GueltigBis = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EingeloestAm = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EingeloestKontoId = table.Column<int>(type: "integer", nullable: true),
                    IstPseudo = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ElternCodes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ElternCodes_Schueler_SchuelerId",
                        column: x => x.SchuelerId,
                        principalTable: "Schueler",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ElternVerknuepfungen",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ElternKontoId = table.Column<int>(type: "integer", nullable: false),
                    SchuelerId = table.Column<int>(type: "integer", nullable: false),
                    Seit = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UeberCodeId = table.Column<int>(type: "integer", nullable: true),
                    IstPseudo = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ElternVerknuepfungen", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ElternVerknuepfungen_Benutzer_ElternKontoId",
                        column: x => x.ElternKontoId,
                        principalTable: "Benutzer",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ElternVerknuepfungen_Schueler_SchuelerId",
                        column: x => x.SchuelerId,
                        principalTable: "Schueler",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ElternCodes_CodeHash",
                table: "ElternCodes",
                column: "CodeHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ElternCodes_SchuelerId",
                table: "ElternCodes",
                column: "SchuelerId");

            migrationBuilder.CreateIndex(
                name: "IX_ElternVerknuepfungen_ElternKontoId_SchuelerId",
                table: "ElternVerknuepfungen",
                columns: new[] { "ElternKontoId", "SchuelerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ElternVerknuepfungen_SchuelerId",
                table: "ElternVerknuepfungen",
                column: "SchuelerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ElternCodes");

            migrationBuilder.DropTable(
                name: "ElternVerknuepfungen");

            migrationBuilder.DropColumn(
                name: "ElternNachVolljaehrigkeit",
                table: "Schueler");

            migrationBuilder.DropColumn(
                name: "ElternZustimmungAm",
                table: "Schueler");

            migrationBuilder.DropColumn(
                name: "VolljaehrigAb",
                table: "Schueler");
        }
    }
}
