using System.ComponentModel.DataAnnotations;

namespace DareCare.Application.Contracts;

public sealed class SaveFamilyMemberRequest
{
    [Required, StringLength(160, MinimumLength = 2)]
    public string FullName { get; set; } = string.Empty;
    [Required, StringLength(32)]
    public string Relationship { get; set; } = string.Empty;
    [StringLength(1000)]
    public string? CareNotes { get; set; }
}

public sealed record FamilyMemberResponse(Guid Id, string FullName, string Relationship, string? CareNotes);
public sealed record BookingRecipient(Guid? FamilyMemberId, string? FullName, string Relationship);

public sealed class CreateCareRequest
{
    public Guid? ServiceId { get; set; }
    [Required, StringLength(120, MinimumLength = 2)]
    public string City { get; set; } = string.Empty;
    public DateTimeOffset? PreferredStartsAt { get; set; }
    [Required, StringLength(1000, MinimumLength = 10)]
    public string Description { get; set; } = string.Empty;
}

public sealed class NurseQuestionnaireRequest
{
    public Guid? ServiceId { get; set; }
    [StringLength(180)]
    public string? CareType { get; set; }
    [MaxLength(16)]
    public string[]? Needs { get; set; }
    [StringLength(32)]
    public string? RecipientRelationship { get; set; }
    [StringLength(120)]
    public string? City { get; set; }
    public DateTimeOffset? StartsAt { get; set; }
    [MaxLength(16)]
    public Guid[]? SkillIds { get; set; }
}

public sealed class PublishCarePostRequest
{
    [Required, StringLength(160, MinimumLength = 3)]
    public string Title { get; set; } = string.Empty;
    [Required, StringLength(4000, MinimumLength = 10)]
    public string Body { get; set; } = string.Empty;
    public bool NotifyCareTip { get; set; }
}

public sealed class SaveTestimonialRequest
{
    [StringLength(500)]
    public string? Text { get; set; }
    public bool ConsentToPublish { get; set; }
}

public sealed class ApproveTestimonialRequest
{
    [Required] public bool? Approved { get; set; }
    public Guid Version { get; set; }
}
