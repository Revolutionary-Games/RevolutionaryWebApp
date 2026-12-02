namespace RevolutionaryWebApp.Shared.Forms;

using System.ComponentModel.DataAnnotations;

public class MailboxFolderRenameForm
{
    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;
}
