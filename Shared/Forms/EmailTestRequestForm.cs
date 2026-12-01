namespace RevolutionaryWebApp.Shared.Forms;

using System.ComponentModel.DataAnnotations;
using SharedBase.ModelVerifiers;

public class EmailTestRequestForm
{
    [Required]
    [Email]
    [StringLength(254)]
    public string Recipient { get; set; } = string.Empty;

    [Range(1, long.MaxValue)]
    public long? MailboxId { get; set; }
}
