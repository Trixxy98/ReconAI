using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ReconAI.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ImportSkippedRows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "skipped_row_count",
                table: "import_batches",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "skipped_row_count",
                table: "import_batches");
        }
    }
}
