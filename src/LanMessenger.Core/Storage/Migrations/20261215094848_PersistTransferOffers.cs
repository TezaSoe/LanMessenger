using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LanMessenger.Core.Storage.Migrations
{
    /// <inheritdoc />
    public partial class PersistTransferOffers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "OfferExpiresUnixMs",
                table: "Transfers",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "OfferLifetimeSeconds",
                table: "Transfers",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReceiveFolder",
                table: "Transfers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TransferFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    TransferId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FileId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    RelativePath = table.Column<string>(type: "TEXT", nullable: false),
                    SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    AccessToken = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    LocalPath = table.Column<string>(type: "TEXT", nullable: true),
                    LastWriteUnixMs = table.Column<long>(type: "INTEGER", nullable: true),
                    IsCompleted = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransferFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TransferFiles_Transfers_TransferId",
                        column: x => x.TransferId,
                        principalTable: "Transfers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TransferFiles_TransferId",
                table: "TransferFiles",
                column: "TransferId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TransferFiles");

            migrationBuilder.DropColumn(
                name: "OfferExpiresUnixMs",
                table: "Transfers");

            migrationBuilder.DropColumn(
                name: "OfferLifetimeSeconds",
                table: "Transfers");

            migrationBuilder.DropColumn(
                name: "ReceiveFolder",
                table: "Transfers");
        }
    }
}
