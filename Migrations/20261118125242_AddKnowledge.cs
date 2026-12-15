using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NodiaApi.Migrations
{
    /// <inheritdoc />
    public partial class AddKnowledge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "knowledge_bases",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_knowledge_bases", x => x.id);
                    table.UniqueConstraint("ak_knowledge_bases_id_company_id", x => new { x.id, x.company_id });
                    table.CheckConstraint("ck_knowledge_bases_description_not_blank", "description is null or btrim(description) <> ''");
                    table.CheckConstraint("ck_knowledge_bases_name_not_blank", "btrim(name) <> ''");
                    table.ForeignKey(
                        name: "fk_knowledge_bases_companies_company_id",
                        column: x => x.company_id,
                        principalSchema: "public",
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "knowledge_documents",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    knowledge_base_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    file_type = table.Column<string>(type: "text", nullable: false),
                    content_type = table.Column<string>(type: "text", nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    storage_path = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    uploaded_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_knowledge_documents", x => x.id);
                    table.CheckConstraint("ck_knowledge_documents_file_name_not_blank", "btrim(file_name) <> ''");
                    table.CheckConstraint("ck_knowledge_documents_file_type_content_type", "(file_type = 'pdf' and content_type = 'application/pdf')\nor (file_type = 'docx' and content_type = 'application/vnd.openxmlformats-officedocument.wordprocessingml.document')\nor (file_type = 'txt' and content_type = 'text/plain')");
                    table.CheckConstraint("ck_knowledge_documents_size_positive", "size_bytes > 0");
                    table.CheckConstraint("ck_knowledge_documents_storage_path", "storage_path = company_id::text || '/' || knowledge_base_id::text || '/' || id::text");
                    table.ForeignKey(
                        name: "fk_knowledge_documents_knowledge_bases",
                        columns: x => new { x.knowledge_base_id, x.company_id },
                        principalSchema: "public",
                        principalTable: "knowledge_bases",
                        principalColumns: new[] { "id", "company_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_knowledge_bases_company_id",
                schema: "public",
                table: "knowledge_bases",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_knowledge_documents_knowledge_base_id_company_id",
                schema: "public",
                table: "knowledge_documents",
                columns: new[] { "knowledge_base_id", "company_id" });

            migrationBuilder.CreateIndex(
                name: "ux_knowledge_documents_storage_path",
                schema: "public",
                table: "knowledge_documents",
                column: "storage_path",
                unique: true);

            // ------------------------------------------------------------------
            // 1) Unikt kunskapsbasnamn per företag, skiftlägesokänsligt
            //    ("Policies" och "policies" räknas som samma namn).
            //    Uttrycksindex på lower(name) kan EF inte modellera, därför rå SQL.
            // ------------------------------------------------------------------
            migrationBuilder.Sql("""
                create unique index ux_knowledge_bases_company_id_name
                    on public.knowledge_bases (company_id, lower(name));
                """);

            // ------------------------------------------------------------------
            // 2) Främmande nycklar mot Supabase Auth (auth.users), som i AddCompanies.
            //    created_by/uploaded_by är bara historik och nollställs om användaren raderas.
            // ------------------------------------------------------------------
            migrationBuilder.Sql("""
                alter table public.knowledge_bases
                    add constraint fk_knowledge_bases_auth_users_created_by
                    foreign key (created_by) references auth.users (id) on delete set null;

                alter table public.knowledge_documents
                    add constraint fk_knowledge_documents_auth_users_uploaded_by
                    foreign key (uploaded_by) references auth.users (id) on delete set null;
                """);

            // ------------------------------------------------------------------
            // 3) Stäng Supabase Data API (PostgREST) för de nya tabellerna – samma
            //    mönster som AddCompanies. Backend ansluter som "postgres" och påverkas inte.
            //    RLS utan policies = deny-all; REVOKE tar dessutom bort tabellrättigheterna.
            //    (Default privileges är redan stängda, men vi förlitar oss inte enbart på det.)
            // ------------------------------------------------------------------
            migrationBuilder.Sql("""
                alter table public.knowledge_bases enable row level security;
                alter table public.knowledge_documents enable row level security;

                revoke all on table public.knowledge_bases from anon, authenticated;
                revoke all on table public.knowledge_documents from anon, authenticated;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Uttrycksindexet, FK:erna mot auth.users, RLS och rättigheterna
            // försvinner med tabellerna.
            migrationBuilder.DropTable(
                name: "knowledge_documents",
                schema: "public");

            migrationBuilder.DropTable(
                name: "knowledge_bases",
                schema: "public");
        }
    }
}
