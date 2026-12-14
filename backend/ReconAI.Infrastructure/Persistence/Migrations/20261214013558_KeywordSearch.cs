using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;

#nullable disable

namespace ReconAI.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KeywordSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Adds normalised forms of identifiers (INV-2026-12522 -> INV202612522) and amounts
            // (1,734.85 -> 1734.85) to the text, because the default parser splits them into useless pieces.
            // The AI service tokenises search queries with this same function.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION reconai_search_text(t text) RETURNS text
                LANGUAGE sql IMMUTABLE PARALLEL SAFE AS $fn$
                  SELECT t
                    || coalesce(' ' || (SELECT string_agg(replace(m[1], '-', ''), ' ')
                                        FROM regexp_matches(t, '([A-Za-z0-9]+(?:-[A-Za-z0-9]+)+)', 'g') AS m
                                        WHERE m[1] ~ '[0-9]'), '')
                    || coalesce(' ' || (SELECT string_agg(replace(m[1], ',', ''), ' ')
                                        FROM regexp_matches(t, '([0-9]{1,3}(?:,[0-9]{3})+(?:\.[0-9]{1,2})?)', 'g') AS m), '')
                $fn$;
                """);

            migrationBuilder.AddColumn<NpgsqlTsVector>(
                name: "search_vector",
                table: "document_chunks",
                type: "tsvector",
                nullable: true,
                computedColumnSql: "to_tsvector('simple'::regconfig, reconai_search_text(coalesce(section_title, '') || ' ' || chunk_text))",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "ix_document_chunks_search_vector",
                table: "document_chunks",
                column: "search_vector")
                .Annotation("Npgsql:IndexMethod", "gin");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_document_chunks_search_vector",
                table: "document_chunks");

            migrationBuilder.DropColumn(
                name: "search_vector",
                table: "document_chunks");

            migrationBuilder.Sql("DROP FUNCTION IF EXISTS reconai_search_text(text);");
        }
    }
}
