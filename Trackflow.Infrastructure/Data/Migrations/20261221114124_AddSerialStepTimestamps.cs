using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Trackflow.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSerialStepTimestamps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "InspectedAt",
                table: "SerialNumbers",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PrintedAt",
                table: "SerialNumbers",
                type: "datetime2",
                nullable: true);

            // Backfill for rows that existed before the columns did. APPROXIMATION: no per-step times were recorded, so the
            // last time a serial row was written stands in (UpdatedAt, or CreatedAt when it was never updated). A serial
            // that went through several steps therefore gets the time of its last change for every step it has passed, and
            // all serials changed in one SaveChanges share a time only by coincidence. Status values: 1 Printed, 2 Verified,
            // 3 Rejected, 4 Aggregated. Printed or later has been printed; verified, rejected or aggregated has been
            // inspected. Generated serials get no time. New rows are stamped exactly by the printer and camera services.
            migrationBuilder.Sql(@"
UPDATE SerialNumbers
SET PrintedAt = COALESCE(UpdatedAt, CreatedAt)
WHERE Status >= 1;

UPDATE SerialNumbers
SET InspectedAt = COALESCE(UpdatedAt, CreatedAt)
WHERE Status IN (2, 3, 4);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InspectedAt",
                table: "SerialNumbers");

            migrationBuilder.DropColumn(
                name: "PrintedAt",
                table: "SerialNumbers");
        }
    }
}
