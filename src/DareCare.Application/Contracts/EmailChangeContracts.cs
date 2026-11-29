using System.ComponentModel.DataAnnotations;

namespace DareCare.Application.Contracts;

public sealed class RequestEmailChange
{
    [Required, EmailAddress, StringLength(256)]
    public string NewEmail { get; set; } = string.Empty;
    [Required, StringLength(128)]
    public string CurrentPassword { get; set; } = string.Empty;
}

public sealed class ConfirmEmailChange
{
    [Required, StringLength(6, MinimumLength = 6)]
    public string Code { get; set; } = string.Empty;
}
