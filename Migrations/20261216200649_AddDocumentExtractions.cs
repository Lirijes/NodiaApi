using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NodiaApi.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentExtractions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "ak_knowledge_documents_id_knowledge_base_id_company_id",
                schema: "public",
                table: "knowledge_documents",
                columns: new[] { "id", "knowledge_base_id", "company_id" });

            migrationBuilder.CreateTable(
                name: "document_extractions",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    knowledge_base_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    error_code = table.Column<string>(type: "text", nullable: true),
                    ai_result = table.Column<string>(type: "jsonb", nullable: true),
                    ai_issues = table.Column<string>(type: "jsonb", nullable: true),
                    reviewed_data = table.Column<string>(type: "jsonb", nullable: true),
                    schema_version = table.Column<int>(type: "integer", nullable: false),
                    ai_provider = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ai_model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    prompt_version = table.Column<int>(type: "integer", nullable: true),
                    page_count = table.Column<int>(type: "integer", nullable: true),
                    text_char_count = table.Column<int>(type: "integer", nullable: true),
                    input_tokens = table.Column<int>(type: "integer", nullable: true),
                    output_tokens = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reviewed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_extractions", x => x.id);
                    table.CheckConstraint("ck_document_extractions_ai_issues_with_ai_result", "(ai_result is null) = (ai_issues is null)");
                    table.CheckConstraint("ck_document_extractions_ai_provider_and_model", "(ai_provider is null) = (ai_model is null)\nand (ai_provider is null or btrim(ai_provider) <> '')\nand (ai_model is null or btrim(ai_model) <> '')");
                    table.CheckConstraint("ck_document_extractions_ai_result_iff_succeeded", "(status in ('needs_review', 'approved')) = (ai_result is not null)");
                    table.CheckConstraint("ck_document_extractions_approved_at_iff_approved", "(status = 'approved') = (approved_at is not null)");
                    table.CheckConstraint("ck_document_extractions_approved_requires_reviewed_data", "status <> 'approved' or reviewed_data is not null");
                    table.CheckConstraint("ck_document_extractions_completed_at_iff_done", "(status = 'processing') = (completed_at is null)");
                    table.CheckConstraint("ck_document_extractions_counts_not_negative", "page_count >= 0 and text_char_count >= 0 and input_tokens >= 0 and output_tokens >= 0");
                    table.CheckConstraint("ck_document_extractions_error_code", "error_code is null or error_code in ('pdf_empty', 'pdf_no_text_layer', 'pdf_corrupt', 'pdf_encrypted', 'pdf_too_large', 'pdf_too_many_pages', 'pdf_too_much_text', 'ai_unavailable', 'ai_refused', 'ai_invalid_output', 'interrupted')");
                    table.CheckConstraint("ck_document_extractions_error_code_iff_failed", "(status = 'failed') = (error_code is not null)");
                    table.CheckConstraint("ck_document_extractions_json_types", "(ai_result is null or jsonb_typeof(ai_result) = 'object')\nand (reviewed_data is null or jsonb_typeof(reviewed_data) = 'object')\nand (ai_issues is null or jsonb_typeof(ai_issues) = 'array')");
                    table.CheckConstraint("ck_document_extractions_reviewed_data_only_when_succeeded", "reviewed_data is null or status in ('needs_review', 'approved')");
                    table.CheckConstraint("ck_document_extractions_reviewed_data_with_reviewed_at", "(reviewed_data is null) = (reviewed_at is null)");
                    table.CheckConstraint("ck_document_extractions_schema_version_positive", "schema_version > 0");
                    table.CheckConstraint("ck_document_extractions_status", "status in ('processing', 'needs_review', 'approved', 'failed')");
                    table.ForeignKey(
                        name: "fk_document_extractions_knowledge_documents",
                        columns: x => new { x.document_id, x.knowledge_base_id, x.company_id },
                        principalSchema: "public",
                        principalTable: "knowledge_documents",
                        principalColumns: new[] { "id", "knowledge_base_id", "company_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_document_extractions_document_id_knowledge_base_id_company_id",
                schema: "public",
                table: "document_extractions",
                columns: new[] { "document_id", "knowledge_base_id", "company_id" });

            migrationBuilder.CreateIndex(
                name: "ux_document_extractions_document_id_approved",
                schema: "public",
                table: "document_extractions",
                column: "document_id",
                unique: true,
                filter: "status = 'approved'");

            migrationBuilder.CreateIndex(
                name: "ux_document_extractions_document_id_processing",
                schema: "public",
                table: "document_extractions",
                column: "document_id",
                unique: true,
                filter: "status = 'processing'");

            // ------------------------------------------------------------------
            // 1) Främmande nycklar mot Supabase Auth (auth.users), som i tidigare migrationer.
            //    created_by/reviewed_by/approved_by är bara historik och nollställs om
            //    användaren raderas. Därför kräver inga CHECK-regler dem – bara *_at.
            // ------------------------------------------------------------------
            migrationBuilder.Sql("""
                alter table public.document_extractions
                    add constraint fk_document_extractions_auth_users_created_by
                    foreign key (created_by) references auth.users (id) on delete set null,
                    add constraint fk_document_extractions_auth_users_reviewed_by
                    foreign key (reviewed_by) references auth.users (id) on delete set null,
                    add constraint fk_document_extractions_auth_users_approved_by
                    foreign key (approved_by) references auth.users (id) on delete set null;
                """);

            // ------------------------------------------------------------------
            // 2) Stäng Supabase Data API (PostgREST) för den nya tabellen – samma mönster som
            //    tidigare. Backend ansluter som "postgres" och påverkas inte.
            //    RLS utan policies = deny-all; REVOKE tar dessutom bort tabellrättigheterna.
            // ------------------------------------------------------------------
            migrationBuilder.Sql("""
                alter table public.document_extractions enable row level security;

                revoke all on table public.document_extractions from anon, authenticated;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // FK:erna mot auth.users, RLS och rättigheterna försvinner med tabellen.
            migrationBuilder.DropTable(
                name: "document_extractions",
                schema: "public");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_knowledge_documents_id_knowledge_base_id_company_id",
                schema: "public",
                table: "knowledge_documents");
        }
    }
}
