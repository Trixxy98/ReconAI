using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ReconAI.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReconciliationRunDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_reconciliation_runs_bank_account_id",
                table: "reconciliation_runs");

            migrationBuilder.DropIndex(
                name: "ix_reconciliation_matches_run_id",
                table: "reconciliation_matches");

            migrationBuilder.AddColumn<string>(
                name: "engine_options",
                table: "reconciliation_runs",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "engine_version",
                table: "reconciliation_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "competing_candidates",
                table: "reconciliation_matches",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "evidence",
                table: "reconciliation_matches",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_ambiguous",
                table: "reconciliation_matches",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "ix_reconciliation_runs_bank_account_id_period_start",
                table: "reconciliation_runs",
                columns: new[] { "bank_account_id", "period_start" });

            migrationBuilder.CreateIndex(
                name: "ix_reconciliation_matches_run_id_status",
                table: "reconciliation_matches",
                columns: new[] { "run_id", "status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_reconciliation_runs_bank_account_id_period_start",
                table: "reconciliation_runs");

            migrationBuilder.DropIndex(
                name: "ix_reconciliation_matches_run_id_status",
                table: "reconciliation_matches");

            migrationBuilder.DropColumn(
                name: "engine_options",
                table: "reconciliation_runs");

            migrationBuilder.DropColumn(
                name: "engine_version",
                table: "reconciliation_runs");

            migrationBuilder.DropColumn(
                name: "competing_candidates",
                table: "reconciliation_matches");

            migrationBuilder.DropColumn(
                name: "evidence",
                table: "reconciliation_matches");

            migrationBuilder.DropColumn(
                name: "is_ambiguous",
                table: "reconciliation_matches");

            migrationBuilder.CreateIndex(
                name: "ix_reconciliation_runs_bank_account_id",
                table: "reconciliation_runs",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_reconciliation_matches_run_id",
                table: "reconciliation_matches",
                column: "run_id");
        }
    }
}
