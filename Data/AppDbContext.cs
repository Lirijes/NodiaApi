using Microsoft.EntityFrameworkCore;
using NodiaApi.Models;

namespace NodiaApi.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<CompanyMembership> CompanyMemberships => Set<CompanyMembership>();
    public DbSet<KnowledgeBase> KnowledgeBases => Set<KnowledgeBase>();
    public DbSet<KnowledgeDocument> KnowledgeDocuments => Set<KnowledgeDocument>();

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
    }
}
