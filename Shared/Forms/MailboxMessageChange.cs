namespace RevolutionaryWebApp.Shared.Forms;

using System.ComponentModel.DataAnnotations;

public class MailboxMessageChange
{
    [Required]
    public bool? Value { get; set; }
}
