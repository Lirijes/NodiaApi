using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NodiaApi.Auth;
using NodiaApi.Data;
using NodiaApi.Models;

namespace NodiaApi.Controllers;

/// <summary>
/// Kunskapsbaser inom ett företag.
///
/// Säkerhetsregler (samma som <see cref="CompaniesController"/>):
/// - [CompanyMember] på klassen: den som inte är medlem i {companyId} får 404 innan någon action körs.
///   Alla medlemmar (Member och Owner) får lista, läsa och skapa.
/// - Varje fråga filtrerar ändå på {companyId} OCH på den inloggade användarens medlemskap
///   (försvar på djupet) – en kunskapsbas läses aldrig enbart på sitt id.
/// - company_id, skapare och id sätts av servern; requesten innehåller bara namn och beskrivning.
/// </summary>
[ApiController]
[Route("api/companies/{companyId:guid}/knowledge-bases")]
[Authorize]
[CompanyMember]
public class KnowledgeBasesController(AppDbContext db) : ControllerBase
{
    // GET /api/companies/{companyId}/knowledge-bases
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<KnowledgeBaseResponse>>> List(Guid companyId, CancellationToken ct)
    {
        var knowledgeBases = await VisibleKnowledgeBases(companyId)
            .OrderBy(kb => kb.Name)
            .ThenBy(kb => kb.Id)
            .Select(ToResponse)
            .ToListAsync(ct);

        return Ok(knowledgeBases);
    }

    // GET /api/companies/{companyId}/knowledge-bases/{knowledgeBaseId}
    // 404 både om kunskapsbasen inte finns och om den tillhör ett annat företag.
    [HttpGet("{knowledgeBaseId:guid}")]
    public async Task<ActionResult<KnowledgeBaseResponse>> Get(Guid companyId, Guid knowledgeBaseId, CancellationToken ct)
    {
        var knowledgeBase = await VisibleKnowledgeBases(companyId)
            .Where(kb => kb.Id == knowledgeBaseId)
            .Select(ToResponse)
            .FirstOrDefaultAsync(ct);

        return knowledgeBase is null ? NotFound() : Ok(knowledgeBase);
    }

    // POST /api/companies/{companyId}/knowledge-bases
    [HttpPost]
    public async Task<ActionResult<KnowledgeBaseResponse>> Create(
        Guid companyId, CreateKnowledgeBaseRequest request, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > KnowledgeBase.NameMaxLength)
        {
            ModelState.AddModelError(nameof(CreateKnowledgeBaseRequest.Name),
                $"Name must be between 1 and {KnowledgeBase.NameMaxLength} characters.");
        }

        // Tom eller blank beskrivning lagras som null (matchar CHECK-constrainten).
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (description is { Length: > KnowledgeBase.DescriptionMaxLength })
        {
            ModelState.AddModelError(nameof(CreateKnowledgeBaseRequest.Description),
                $"Description must be at most {KnowledgeBase.DescriptionMaxLength} characters.");
        }

        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        // Företag och skapare kommer från route (verifierad av [CompanyMember]) och JWT – aldrig från body.
        var knowledgeBase = new KnowledgeBase
        {
            CompanyId = companyId,
            Name = name,
            Description = description,
            CreatedBy = User.GetUserId(),
        };
        db.KnowledgeBases.Add(knowledgeBase);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsConstraintViolation(ex, PostgresErrorCodes.UniqueViolation, "ux_knowledge_bases_company_id_name"))
        {
            // Databasens unika index är sanningen (skiftlägesokänsligt) – fångar även samtidiga anrop.
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "A knowledge base with this name already exists.");
        }
        catch (DbUpdateException ex) when (IsConstraintViolation(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_knowledge_bases_auth_users_created_by"))
        {
            // Token är fortfarande giltig men användaren har raderats i Supabase Auth.
            return Unauthorized();
        }

        var response = new KnowledgeBaseResponse(
            knowledgeBase.Id, knowledgeBase.Name, knowledgeBase.Description, DocumentCount: 0, knowledgeBase.CreatedAt);
        return CreatedAtAction(nameof(Get), new { companyId, knowledgeBaseId = knowledgeBase.Id }, response);
    }

    /// <summary>Kunskapsbaser i {companyId} som den inloggade användaren får se (se <see cref="KnowledgeQueries"/>).</summary>
    private IQueryable<KnowledgeBase> VisibleKnowledgeBases(Guid companyId) =>
        db.VisibleKnowledgeBases(companyId, User.GetUserId());

    // Dokumenten nås via den sammansatta FK:n (knowledge_base_id, company_id) och tillhör därmed samma företag.
    private static readonly System.Linq.Expressions.Expression<Func<KnowledgeBase, KnowledgeBaseResponse>> ToResponse =
        kb => new KnowledgeBaseResponse(kb.Id, kb.Name, kb.Description, kb.Documents.Count, kb.CreatedAt);

    private static bool IsConstraintViolation(DbUpdateException ex, string sqlState, string constraintName) =>
        ex.InnerException is PostgresException pg && pg.SqlState == sqlState && pg.ConstraintName == constraintName;
}

/// <summary>Body för POST. Innehåller medvetet BARA namn och beskrivning.</summary>
public record CreateKnowledgeBaseRequest([Required] string? Name, string? Description);

public record KnowledgeBaseResponse(
    Guid Id, string Name, string? Description, int DocumentCount, DateTimeOffset CreatedAt);
