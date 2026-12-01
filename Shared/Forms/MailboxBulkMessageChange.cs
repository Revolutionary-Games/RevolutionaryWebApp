namespace RevolutionaryWebApp.Shared.Forms;

using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Models.Enums;

public class MailboxBulkMessageChange
{
    public const int MaxMessages = 100;

    [Required]
    public MailboxBulkAction? Action { get; set; }

    [Required]
    [MinLength(1)]
    [MaxLength(MaxMessages)]
    public List<long> MessageIds { get; set; } = [];

    /// <summary>
    ///   Destination folder, required when <see cref="Action"/> is <see cref="MailboxBulkAction.Move"/>
    /// </summary>
    public long? FolderId { get; set; }
}
