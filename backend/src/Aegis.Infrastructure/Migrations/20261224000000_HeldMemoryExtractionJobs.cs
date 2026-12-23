// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aegis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class HeldMemoryExtractionJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_memory_extraction_status",
                table: "memory_extraction_jobs");

            migrationBuilder.AddCheckConstraint(
                name: "CK_memory_extraction_status",
                table: "memory_extraction_jobs",
                sql: "\"Status\" IN ('Pending','Processing','Completed','Failed','Suppressed','Held')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Held jobs cannot exist under the previous constraint. They never got a positive sign, so they become Suppressed, not Pending.
            migrationBuilder.Sql("UPDATE memory_extraction_jobs SET \"Status\" = 'Suppressed' WHERE \"Status\" = 'Held';");

            migrationBuilder.DropCheckConstraint(
                name: "CK_memory_extraction_status",
                table: "memory_extraction_jobs");

            migrationBuilder.AddCheckConstraint(
                name: "CK_memory_extraction_status",
                table: "memory_extraction_jobs",
                sql: "\"Status\" IN ('Pending','Processing','Completed','Failed','Suppressed')");
        }
    }
}
