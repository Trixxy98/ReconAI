using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ReconAI.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ImportDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "column_mapping",
                table: "import_batches",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "period_end",
                table: "import_batches",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "period_start",
                table: "import_batches",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "voucher_no",
                table: "cashbook_transactions",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "column_mapping",
                table: "import_batches");

            migrationBuilder.DropColumn(
                name: "period_end",
                table: "import_batches");

            migrationBuilder.DropColumn(
                name: "period_start",
                table: "import_batches");

            migrationBuilder.DropColumn(
                name: "voucher_no",
                table: "cashbook_transactions");
        }
    }
}
