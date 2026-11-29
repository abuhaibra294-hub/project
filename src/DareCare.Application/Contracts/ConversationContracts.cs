using System.ComponentModel.DataAnnotations;

namespace DareCare.Application.Contracts;

public sealed class OpenConversationRequest
{
    public Guid NurseProfileId { get; set; }
    public Guid? BookingId { get; set; }
}

public sealed class SendCareMessageRequest
{
    [StringLength(4000)]
    public string? Text { get; set; }
    [MaxLength(4)]
    public Guid[]? AttachmentIds { get; set; }
}

public sealed record ConversationResponse(Guid Id, Guid NurseProfileId, Guid? BookingId, string CounterpartyName,
    string? LatestMessage, DateTime? LatestMessageAtUtc, int UnreadCount);
public sealed record CareAttachmentResponse(Guid Id, string FileName, string ContentType, int Size);
public sealed record CareMessageResponse(Guid Id, Guid SenderUserId, string? Text,
    IReadOnlyList<CareAttachmentResponse> Attachments, DateTime CreatedAtUtc);
public sealed record ReadStateResponse(int MarkedRead);
