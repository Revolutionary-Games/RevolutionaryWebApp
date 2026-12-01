namespace RevolutionaryWebApp.Shared.Forms;

using System.ComponentModel.DataAnnotations;

public class MailboxNotificationChange
{
    [Required]
    public bool? Enabled { get; set; }
}
