using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LanMessenger.Core.Storage.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Messages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    LocalNodeId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PeerNodeId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PeerName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Text = table.Column<string>(type: "TEXT", nullable: false),
                    TimestampUnixMs = table.Column<long>(type: "INTEGER", nullable: false),
                    State = table.Column<int>(type: "INTEGER", nullable: false),
                    IsIncoming = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Messages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Transfers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    LocalNodeId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PeerNodeId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PeerName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    State = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: true),
                    SavedPath = table.Column<string>(type: "TEXT", nullable: true),
                    BytesTransferred = table.Column<long>(type: "INTEGER", nullable: false),
                    TotalBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    IsIncoming = table.Column<bool>(type: "INTEGER", nullable: false),
                    TimestampUnixMs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Transfers", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Messages_LocalNodeId_PeerNodeId_TimestampUnixMs",
                table: "Messages",
                columns: new[] { "LocalNodeId", "PeerNodeId", "TimestampUnixMs" });

            migrationBuilder.CreateIndex(
                name: "IX_Messages_PeerNodeId_TimestampUnixMs",
                table: "Messages",
                columns: new[] { "PeerNodeId", "TimestampUnixMs" });

            migrationBuilder.CreateIndex(
                name: "IX_Messages_State",
                table: "Messages",
                column: "State");

            migrationBuilder.CreateIndex(
                name: "IX_Transfers_PeerNodeId_TimestampUnixMs",
                table: "Transfers",
                columns: new[] { "PeerNodeId", "TimestampUnixMs" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Messages");

            migrationBuilder.DropTable(
                name: "Transfers");
        }
    }
}
