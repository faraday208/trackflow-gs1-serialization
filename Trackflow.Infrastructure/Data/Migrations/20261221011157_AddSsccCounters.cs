using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Trackflow.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSsccCounters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SsccCounters",
                columns: table => new
                {
                    CompanyPrefix = table.Column<string>(type: "nvarchar(7)", maxLength: 7, nullable: false),
                    NextReference = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SsccCounters", x => x.CompanyPrefix);
                });

            // Seed every prefix that already has SSCCs with highest issued serial reference + 1, soft-deleted packing
            // units included (an SSCC is never reissued). Layout: extension digit (1), prefix (7), serial reference (9),
            // check digit (1); the application only ever issues extension digit 0. Prefixes without SSCCs get their
            // row on first use.
            migrationBuilder.Sql(@"
INSERT INTO SsccCounters (CompanyPrefix, NextReference)
SELECT SUBSTRING(SSCC, 2, 7), MAX(CAST(SUBSTRING(SSCC, 9, 9) AS bigint)) + 1
FROM PackingUnits
WHERE LEN(SSCC) = 18 AND SSCC NOT LIKE '%[^0-9]%' AND LEFT(SSCC, 1) = '0'
GROUP BY SUBSTRING(SSCC, 2, 7);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SsccCounters");
        }
    }
}
