using Microsoft.EntityFrameworkCore.Migrations;
using Pgvector;

#nullable disable

namespace ReconAI.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EmbeddingDimensions1024 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Vectors from another model (or size) cannot be compared with bge-m3 vectors and cannot be cast.
            // Documents are re-embedded by the ingestion pipeline.
            migrationBuilder.Sql("UPDATE document_chunks SET embedding = NULL WHERE embedding IS NOT NULL;");

            migrationBuilder.AlterColumn<Vector>(
                name: "embedding",
                table: "document_chunks",
                type: "vector(1024)",
                nullable: true,
                oldClrType: typeof(Vector),
                oldType: "vector(1536)",
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Vectors from another model (or size) cannot be compared with bge-m3 vectors and cannot be cast.
            // Documents are re-embedded by the ingestion pipeline.
            migrationBuilder.Sql("UPDATE document_chunks SET embedding = NULL WHERE embedding IS NOT NULL;");

            migrationBuilder.AlterColumn<Vector>(
                name: "embedding",
                table: "document_chunks",
                type: "vector(1536)",
                nullable: true,
                oldClrType: typeof(Vector),
                oldType: "vector(1024)",
                oldNullable: true);
        }
    }
}
