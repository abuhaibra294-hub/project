using System.ComponentModel.DataAnnotations;

namespace DareCare.Api.Contracts;

public sealed class UploadCareAttachmentRequest
{
    [Required]
    public IFormFile File { get; set; } = null!;
}
