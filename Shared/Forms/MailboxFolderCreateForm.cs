namespace RevolutionaryWebApp.Shared.Forms;

using System.ComponentModel.DataAnnotations;

public class MailboxFolderCreateForm
{
    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    ///   Folder to create the new folder in. Null creates a top level folder.
    /// </summary>
    public long? ParentId { get; set; }
}
