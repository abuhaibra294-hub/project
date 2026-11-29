using DareCare.Api.Security;
using DareCare.Application.Contracts;
using DareCare.Domain;
using DareCare.Domain.Entities;
using DareCare.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DareCare.Api.Controllers;

[ApiController]
[Route("api/v1/patients/me/family-members")]
[Authorize(Roles = AppRoles.Patient)]
public sealed class PatientFamilyController(DareCareDbContext db) : ControllerBase
{
    private static readonly string[] Relationships =
        ["Mother", "Father", "Parent", "Spouse", "Partner", "Child", "Son", "Daughter",
         "Sibling", "Brother", "Sister", "Grandparent", "Grandmother", "Grandfather",
         "Grandchild", "Other"];

    private IQueryable<PatientFamilyMember> OwnedMembers
    {
        get
        {
            var patientId = User.CurrentUserId();
            return db.PatientFamilyMembers.Where(m => m.PatientUserId == patientId);
        }
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<FamilyMemberResponse>>> All(CancellationToken ct) =>
        Ok(await OwnedMembers.AsNoTracking().OrderBy(m => m.FullName).ThenBy(m => m.Id)
            .Select(m => new FamilyMemberResponse(m.Id, m.FullName, m.Relationship, m.CareNotes)).ToListAsync(ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<FamilyMemberResponse>> Get(Guid id, CancellationToken ct)
    {
        var member = await OwnedMembers.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id, ct);
        return member is null ? NotFound() : Ok(ToResponse(member));
    }

    [HttpPost]
    public async Task<ActionResult<FamilyMemberResponse>> Create([FromBody] SaveFamilyMemberRequest input, CancellationToken ct)
    {
        var member = new PatientFamilyMember { PatientUserId = User.CurrentUserId() };
        if (!Apply(member, input)) return InvalidMember();
        db.PatientFamilyMembers.Add(member);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = member.Id }, ToResponse(member));
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<FamilyMemberResponse>> Update(Guid id, [FromBody] SaveFamilyMemberRequest input, CancellationToken ct)
    {
        var member = await OwnedMembers.SingleOrDefaultAsync(m => m.Id == id, ct);
        if (member is null) return NotFound();
        if (!Apply(member, input)) return InvalidMember();
        await db.SaveChangesAsync(ct);
        return Ok(ToResponse(member));
    }

    private BadRequestObjectResult InvalidMember() => BadRequest(new
    {
        message = "Provide a valid name and family relationship.",
        allowedRelationships = Relationships
    });

    private static bool Apply(PatientFamilyMember member, SaveFamilyMemberRequest input)
    {
        var name = input.FullName.Trim();
        var relationship = Relationships.FirstOrDefault(r =>
            r.Equals(input.Relationship.Trim(), StringComparison.OrdinalIgnoreCase));
        if (name.Length < 2 || relationship is null) return false;
        member.FullName = name;
        member.Relationship = relationship;
        member.CareNotes = string.IsNullOrWhiteSpace(input.CareNotes) ? null : input.CareNotes.Trim();
        return true;
    }

    private static FamilyMemberResponse ToResponse(PatientFamilyMember member) =>
        new(member.Id, member.FullName, member.Relationship, member.CareNotes);
}
