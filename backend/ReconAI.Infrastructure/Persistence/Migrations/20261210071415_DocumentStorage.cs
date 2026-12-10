using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ReconAI.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DocumentStorage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_documents_organization_id_file_hash",
                table: "documents");

            migrationBuilder.AddColumn<string>(
                name: "processing_error",
                table: "documents",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "size_bytes",
                table: "documents",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateIndex(
                name: "ix_documents_organization_id_document_type",
                table: "documents",
                columns: new[] { "organization_id", "document_type" });

            migrationBuilder.CreateIndex(
                name: "ix_documents_organization_id_file_hash",
                table: "documents",
                columns: new[] { "organization_id", "file_hash" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_documents_organization_id_document_type",
                table: "documents");

            migrationBuilder.DropIndex(
                name: "ix_documents_organization_id_file_hash",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "processing_error",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "size_bytes",
                table: "documents");

            migrationBuilder.CreateIndex(
                name: "ix_documents_organization_id_file_hash",
                table: "documents",
                columns: new[] { "organization_id", "file_hash" });
        }
    }
}
