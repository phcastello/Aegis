using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aegis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AllowLinuxNodePairing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_node_attempt_platform",
                table: "node_pairing_attempts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_node_platform",
                table: "aegis_nodes");

            migrationBuilder.AddCheckConstraint(
                name: "ck_node_attempt_platform",
                table: "node_pairing_attempts",
                sql: "\"Platform\" IN ('Android', 'Windows', 'Linux')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_node_platform",
                table: "aegis_nodes",
                sql: "\"Platform\" IN ('Android', 'Windows', 'Linux')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_node_attempt_platform",
                table: "node_pairing_attempts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_node_platform",
                table: "aegis_nodes");

            migrationBuilder.AddCheckConstraint(
                name: "ck_node_attempt_platform",
                table: "node_pairing_attempts",
                sql: "\"Platform\" IN ('Android', 'Windows')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_node_platform",
                table: "aegis_nodes",
                sql: "\"Platform\" IN ('Android', 'Windows')");
        }
    }
}
