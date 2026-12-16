using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NodiaApi.Extraction;
using NodiaApi.Models;

namespace NodiaApi.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<CompanyMembership> CompanyMemberships => Set<CompanyMembership>();
    public DbSet<KnowledgeBase> KnowledgeBases => Set<KnowledgeBase>();
    public DbSet<KnowledgeDocument> KnowledgeDocuments => Set<KnowledgeDocument>();
    public DbSet<DocumentExtraction> DocumentExtractions => Set<DocumentExtraction>();

    /// <summary>
    /// JSON-formatet i jsonb-kolumnerna: camelCase (samma namn som <see cref="ProductFields"/>)
    /// och enums som camelCase-strängar ("notFoundInSource").
    /// </summary>
    private static readonly JsonSerializerOptions JsonbOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Enum-värde som snake_case-text i databasen: NeedsReview -> "needs_review".</summary>
    public static string ToDatabaseValue<TEnum>(TEnum value) where TEnum : struct, Enum =>
        JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());

    private static TEnum FromDatabaseValue<TEnum>(string value) where TEnum : struct, Enum =>
        Enum.Parse<TEnum>(value.Replace("_", ""), ignoreCase: true);

    private static ValueConverter<TEnum, string> SnakeCaseEnumConverter<TEnum>() where TEnum : struct, Enum =>
        new(v => ToDatabaseValue(v), v => FromDatabaseValue<TEnum>(v));

    /// <summary>"'a', 'b', 'c'" – alla värden i enumen, för CHECK-constraints.</summary>
    private static string SqlList<TEnum>() where TEnum : struct, Enum =>
        string.Join(", ", Enum.GetValues<TEnum>().Select(v => $"'{ToDatabaseValue(v)}'"));

    // EF anropar aldrig en konverterare med null (null lagras som SQL NULL direkt).
    private static ValueConverter<T?, string> JsonbConverter<T>() where T : class =>
        new(v => JsonSerializer.Serialize(v!, JsonbOptions), v => JsonSerializer.Deserialize<T>(v, JsonbOptions));

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Explicit schema i all genererad SQL – oberoende av anslutningens search_path.
        modelBuilder.HasDefaultSchema("public");

        // Tabell- och kolumnnamn i snake_case, som är konventionen i Postgres/Supabase.
        // Främmande nycklar mot auth.users kan EF inte modellera (Supabase äger auth-schemat),
        // så de läggs till med rå SQL i migrationen.

        modelBuilder.Entity<Company>(e =>
        {
            e.ToTable("companies", t =>
                t.HasCheckConstraint("ck_companies_name_not_blank", "btrim(name) <> ''"));

            e.HasKey(c => c.Id).HasName("pk_companies");

            e.Property(c => c.Id)
                .HasColumnName("id")
                .HasDefaultValueSql("gen_random_uuid()");

            e.Property(c => c.Name)
                .HasColumnName("name")
                .HasMaxLength(100)
                .IsRequired();

            e.Property(c => c.CreatedAt)
                .HasColumnName("created_at")
                .HasDefaultValueSql("now()");

            e.Property(c => c.CreatedBy)
                .HasColumnName("created_by");
        });

        modelBuilder.Entity<CompanyMembership>(e =>
        {
            e.ToTable("company_memberships", t =>
                t.HasCheckConstraint("ck_company_memberships_role", "role in ('owner', 'member')"));

            // Sammansatt PK: en användare kan bara ha ETT medlemskap per företag.
            // Fungerar också som index för frågan "är user X medlem i company Y?".
            e.HasKey(m => new { m.CompanyId, m.UserId }).HasName("pk_company_memberships");

            e.Property(m => m.CompanyId).HasColumnName("company_id");
            e.Property(m => m.UserId).HasColumnName("user_id");

            // Lagras som "owner"/"member" (matchar CHECK-constrainten ovan).
            e.Property(m => m.Role)
                .HasColumnName("role")
                .HasConversion(
                    role => role.ToString().ToLowerInvariant(),
                    value => Enum.Parse<CompanyRole>(value, ignoreCase: true))
                .IsRequired();

            e.Property(m => m.CreatedAt)
                .HasColumnName("created_at")
                .HasDefaultValueSql("now()");

            // "Vilka företag är jag medlem i?" – snabb uppslagning per användare.
            e.HasIndex(m => m.UserId).HasDatabaseName("ix_company_memberships_user_id");

            // Raderas ett företag försvinner dess medlemskap.
            e.HasOne(m => m.Company)
                .WithMany(c => c.Memberships)
                .HasForeignKey(m => m.CompanyId)
                .HasConstraintName("fk_company_memberships_companies_company_id")
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Unikt namn per företag (skiftlägesokänsligt) är ett uttrycksindex på
        // lower(name) och läggs till med rå SQL i migrationen, liksom FK:erna mot auth.users.
        modelBuilder.Entity<KnowledgeBase>(e =>
        {
            e.ToTable("knowledge_bases", t =>
            {
                t.HasCheckConstraint("ck_knowledge_bases_name_not_blank", "btrim(name) <> ''");
                // Ingen beskrivning lagras som null, aldrig som tom sträng.
                t.HasCheckConstraint("ck_knowledge_bases_description_not_blank",
                    "description is null or btrim(description) <> ''");
            });

            e.HasKey(kb => kb.Id).HasName("pk_knowledge_bases");

            // (id, company_id) är unikt eftersom id redan är det – nyckeln finns för att
            // knowledge_documents ska kunna peka på BÅDA kolumnerna (se nedan).
            e.HasAlternateKey(kb => new { kb.Id, kb.CompanyId })
                .HasName("ak_knowledge_bases_id_company_id");

            e.Property(kb => kb.Id)
                .HasColumnName("id")
                .HasDefaultValueSql("gen_random_uuid()");

            e.Property(kb => kb.CompanyId).HasColumnName("company_id");

            e.Property(kb => kb.Name)
                .HasColumnName("name")
                .HasMaxLength(KnowledgeBase.NameMaxLength)
                .IsRequired();

            e.Property(kb => kb.Description)
                .HasColumnName("description")
                .HasMaxLength(KnowledgeBase.DescriptionMaxLength);

            e.Property(kb => kb.CreatedAt)
                .HasColumnName("created_at")
                .HasDefaultValueSql("now()");

            e.Property(kb => kb.CreatedBy).HasColumnName("created_by");

            // Raderas ett företag försvinner dess kunskapsbaser (och därmed dokumentraderna).
            e.HasOne(kb => kb.Company)
                .WithMany()
                .HasForeignKey(kb => kb.CompanyId)
                .HasConstraintName("fk_knowledge_bases_companies_company_id")
                .OnDelete(DeleteBehavior.Cascade);

            // "Kunskapsbaser i företag X" – listningen och FK:n.
            e.HasIndex(kb => kb.CompanyId).HasDatabaseName("ix_knowledge_bases_company_id");
        });

        modelBuilder.Entity<KnowledgeDocument>(e =>
        {
            e.ToTable("knowledge_documents", t =>
            {
                t.HasCheckConstraint("ck_knowledge_documents_file_name_not_blank", "btrim(file_name) <> ''");
                t.HasCheckConstraint("ck_knowledge_documents_size_positive", "size_bytes > 0");

                // Filtyp och MIME-typ måste höra ihop – servern sätter båda.
                t.HasCheckConstraint("ck_knowledge_documents_file_type_content_type", """
                    (file_type = 'pdf' and content_type = 'application/pdf')
                    or (file_type = 'docx' and content_type = 'application/vnd.openxmlformats-officedocument.wordprocessingml.document')
                    or (file_type = 'txt' and content_type = 'text/plain')
                    """);

                // Lagringsvägen MÅSTE vara "{company_id}/{knowledge_base_id}/{id}" för just
                // den här raden, så en dokumentrad kan aldrig peka på ett annat företags fil.
                // (uuid::text och Guid.ToString() ger samma format: gemener med bindestreck.)
                t.HasCheckConstraint("ck_knowledge_documents_storage_path",
                    "storage_path = company_id::text || '/' || knowledge_base_id::text || '/' || id::text");
            });

            e.HasKey(d => d.Id).HasName("pk_knowledge_documents");

            // Unik eftersom id redan är det – finns för att document_extractions ska kunna peka
            // på dokumentet OCH dess kunskapsbas och företag samtidigt (se nedan).
            e.HasAlternateKey(d => new { d.Id, d.KnowledgeBaseId, d.CompanyId })
                .HasName("ak_knowledge_documents_id_knowledge_base_id_company_id");

            // Id sätts normalt av API:t (det behövs i lagringsvägen innan raden sparas).
            e.Property(d => d.Id)
                .HasColumnName("id")
                .HasDefaultValueSql("gen_random_uuid()");

            e.Property(d => d.CompanyId).HasColumnName("company_id");
            e.Property(d => d.KnowledgeBaseId).HasColumnName("knowledge_base_id");

            e.Property(d => d.FileName)
                .HasColumnName("file_name")
                .HasMaxLength(KnowledgeDocument.FileNameMaxLength)
                .IsRequired();

            // Lagras som "pdf"/"docx"/"txt" (matchar CHECK-constrainten ovan).
            e.Property(d => d.FileType)
                .HasColumnName("file_type")
                .HasConversion(
                    type => type.ToString().ToLowerInvariant(),
                    value => Enum.Parse<DocumentFileType>(value, ignoreCase: true))
                .IsRequired();

            e.Property(d => d.ContentType)
                .HasColumnName("content_type")
                .IsRequired();

            e.Property(d => d.SizeBytes).HasColumnName("size_bytes");

            e.Property(d => d.StoragePath)
                .HasColumnName("storage_path")
                .IsRequired();

            e.HasIndex(d => d.StoragePath)
                .IsUnique()
                .HasDatabaseName("ux_knowledge_documents_storage_path");

            e.Property(d => d.CreatedAt)
                .HasColumnName("created_at")
                .HasDefaultValueSql("now()");

            e.Property(d => d.UploadedBy).HasColumnName("uploaded_by");

            // Sammansatt FK: (knowledge_base_id, company_id) måste finnas som (id, company_id)
            // i knowledge_bases. Dokumentets företag är därmed ALLTID kunskapsbasens företag.
            // Raderas kunskapsbasen försvinner dokumentraderna. OBS: filerna i Storage
            // påverkas inte av databasen – den som raderar måste också städa Storage.
            e.HasOne(d => d.KnowledgeBase)
                .WithMany(kb => kb.Documents)
                .HasForeignKey(d => new { d.KnowledgeBaseId, d.CompanyId })
                .HasPrincipalKey(kb => new { kb.Id, kb.CompanyId })
                .HasConstraintName("fk_knowledge_documents_knowledge_bases")
                .OnDelete(DeleteBehavior.Cascade);

            // Täcker FK:n och listningen "dokument i kunskapsbas X i företag Y".
            e.HasIndex(d => new { d.KnowledgeBaseId, d.CompanyId })
                .HasDatabaseName("ix_knowledge_documents_knowledge_base_id_company_id");
        });

        // Partiella unika index och FK:er mot auth.users läggs till i migrationen
        // (indexen via EF nedan, FK:erna med rå SQL).
        modelBuilder.Entity<DocumentExtraction>(e =>
        {
            e.ToTable("document_extractions", t =>
            {
                // Bara kända värden – samma listor som enumarna i C#.
                t.HasCheckConstraint("ck_document_extractions_status",
                    $"status in ({SqlList<ExtractionStatus>()})");
                t.HasCheckConstraint("ck_document_extractions_error_code",
                    $"error_code is null or error_code in ({SqlList<ExtractionErrorCode>()})");

                // ---- Status och kolumner hör ihop. "(a) = (b)" betyder "a om och endast om b".
                // Felkod om och endast om misslyckad.
                t.HasCheckConstraint("ck_document_extractions_error_code_iff_failed",
                    "(status = 'failed') = (error_code is not null)");
                // Klar-tid om och endast om den inte pågår längre.
                t.HasCheckConstraint("ck_document_extractions_completed_at_iff_done",
                    "(status = 'processing') = (completed_at is null)");
                // AI-resultat om och endast om den lyckades. Ett ogiltigt AI-svar sparas aldrig.
                t.HasCheckConstraint("ck_document_extractions_ai_result_iff_succeeded",
                    "(status in ('needs_review', 'approved')) = (ai_result is not null)");
                t.HasCheckConstraint("ck_document_extractions_ai_issues_with_ai_result",
                    "(ai_result is null) = (ai_issues is null)");
                // Granskad data bara på lyckade extraktioner, och alltid med tidpunkt.
                t.HasCheckConstraint("ck_document_extractions_reviewed_data_with_reviewed_at",
                    "(reviewed_data is null) = (reviewed_at is null)");
                t.HasCheckConstraint("ck_document_extractions_reviewed_data_only_when_succeeded",
                    "reviewed_data is null or status in ('needs_review', 'approved')");
                // Godkänd om och endast om godkänd-tid finns, och bara med granskad data.
                // (approved_by krävs INTE: den blir null om användaren raderas.)
                t.HasCheckConstraint("ck_document_extractions_approved_at_iff_approved",
                    "(status = 'approved') = (approved_at is not null)");
                t.HasCheckConstraint("ck_document_extractions_approved_requires_reviewed_data",
                    "status <> 'approved' or reviewed_data is not null");

                // ---- JSON-formen (innehållet valideras i C# innan det sparas).
                t.HasCheckConstraint("ck_document_extractions_json_types", """
                    (ai_result is null or jsonb_typeof(ai_result) = 'object')
                    and (reviewed_data is null or jsonb_typeof(reviewed_data) = 'object')
                    and (ai_issues is null or jsonb_typeof(ai_issues) = 'array')
                    """);

                // ---- Övrigt.
                t.HasCheckConstraint("ck_document_extractions_schema_version_positive", "schema_version > 0");
                t.HasCheckConstraint("ck_document_extractions_counts_not_negative",
                    "page_count >= 0 and text_char_count >= 0 and input_tokens >= 0 and output_tokens >= 0");
                t.HasCheckConstraint("ck_document_extractions_ai_provider_and_model", """
                    (ai_provider is null) = (ai_model is null)
                    and (ai_provider is null or btrim(ai_provider) <> '')
                    and (ai_model is null or btrim(ai_model) <> '')
                    """);
            });

            e.HasKey(x => x.Id).HasName("pk_document_extractions");

            e.Property(x => x.Id)
                .HasColumnName("id")
                .HasDefaultValueSql("gen_random_uuid()");

            e.Property(x => x.CompanyId).HasColumnName("company_id");
            e.Property(x => x.KnowledgeBaseId).HasColumnName("knowledge_base_id");
            e.Property(x => x.DocumentId).HasColumnName("document_id");

            e.Property(x => x.Status)
                .HasColumnName("status")
                .HasConversion(SnakeCaseEnumConverter<ExtractionStatus>())
                .IsRequired();

            e.Property(x => x.ErrorCode)
                .HasColumnName("error_code")
                .HasConversion(SnakeCaseEnumConverter<ExtractionErrorCode>());

            // jsonb: schemat utvecklas med schema_version i stället för nya kolumner, och
            // validering sker strikt i C#. Records jämförs på värde, så EF ser ändringar.
            e.Property(x => x.AiResult)
                .HasColumnName("ai_result")
                .HasColumnType("jsonb")
                .HasConversion(JsonbConverter<ProductData>());

            e.Property(x => x.ReviewedData)
                .HasColumnName("reviewed_data")
                .HasColumnType("jsonb")
                .HasConversion(JsonbConverter<ProductData>());

            // En lista jämförs inte på värde av sig själv – därför en egen ValueComparer.
            e.Property(x => x.AiIssues)
                .HasColumnName("ai_issues")
                .HasColumnType("jsonb")
                .HasConversion(
                    JsonbConverter<IReadOnlyList<ProductFieldIssue>>(),
                    new ValueComparer<IReadOnlyList<ProductFieldIssue>?>(
                        (a, b) => a == null ? b == null : b != null && a.SequenceEqual(b),
                        v => v == null ? 0 : v.Aggregate(0, (hash, issue) => HashCode.Combine(hash, issue.GetHashCode())),
                        v => v == null ? null : v.ToList()));

            e.Property(x => x.SchemaVersion).HasColumnName("schema_version");
            e.Property(x => x.AiProvider).HasColumnName("ai_provider").HasMaxLength(50);
            e.Property(x => x.AiModel).HasColumnName("ai_model").HasMaxLength(100);
            e.Property(x => x.PromptVersion).HasColumnName("prompt_version");

            e.Property(x => x.PageCount).HasColumnName("page_count");
            e.Property(x => x.TextCharCount).HasColumnName("text_char_count");
            e.Property(x => x.InputTokens).HasColumnName("input_tokens");
            e.Property(x => x.OutputTokens).HasColumnName("output_tokens");

            e.Property(x => x.CreatedAt)
                .HasColumnName("created_at")
                .HasDefaultValueSql("now()");
            e.Property(x => x.CompletedAt).HasColumnName("completed_at");
            e.Property(x => x.ReviewedAt).HasColumnName("reviewed_at");
            e.Property(x => x.ApprovedAt).HasColumnName("approved_at");

            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.ReviewedBy).HasColumnName("reviewed_by");
            e.Property(x => x.ApprovedBy).HasColumnName("approved_by");

            // Npgsql mappar en uint med IsRowVersion till systemkolumnen xmin – ingen ny kolumn.
            e.Property(x => x.Version).IsRowVersion();

            // Sammansatt FK: (document_id, knowledge_base_id, company_id) måste finnas som
            // (id, knowledge_base_id, company_id) i knowledge_documents. Extraktionen hör därmed
            // ALLTID till dokumentets kunskapsbas och företag. Raderas dokumentet (eller dess
            // kunskapsbas eller företag) försvinner extraktionerna.
            e.HasOne(x => x.Document)
                .WithMany()
                .HasForeignKey(x => new { x.DocumentId, x.KnowledgeBaseId, x.CompanyId })
                .HasPrincipalKey(d => new { d.Id, d.KnowledgeBaseId, d.CompanyId })
                .HasConstraintName("fk_document_extractions_knowledge_documents")
                .OnDelete(DeleteBehavior.Cascade);

            // Täcker FK:n och listningen "extraktioner för dokument X".
            e.HasIndex(x => new { x.DocumentId, x.KnowledgeBaseId, x.CompanyId })
                .HasDatabaseName("ix_document_extractions_document_id_knowledge_base_id_company_id");

            // Högst EN pågående extraktion per dokument – stoppar dubbelkörning (och dubbel
            // kostnad) även om två förfrågningar kommer samtidigt.
            e.HasIndex(x => x.DocumentId, "ux_document_extractions_document_id_processing")
                .IsUnique()
                .HasFilter("status = 'processing'");

            // Högst EN godkänd extraktion per dokument.
            e.HasIndex(x => x.DocumentId, "ux_document_extractions_document_id_approved")
                .IsUnique()
                .HasFilter("status = 'approved'");
        });
    }
}
