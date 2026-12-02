namespace RevolutionaryWebApp.Shared.Models;

using System;
using System.Collections.Generic;
using DevCenterCommunication.Models;
using Enums;

public class MailboxInfo : IIdentifiable
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public bool Active { get; set; }
    public bool CanSend { get; set; }
    public int UnreadCount { get; set; }
    public long SizeBytes { get; set; }
    public DateTime? LastReceivedAt { get; set; }
    public bool NotifyNewMail { get; set; }

    /// <summary>
    ///   True when the user can create, rename, and delete folders (requires permission to send or being an admin)
    /// </summary>
    public bool CanManageFolders { get; set; }
}

public class MailboxSettingsDTO : IIdentifiable
{
    public long Id { get; set; }
    public Guid Version { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public bool Active { get; set; }
    public bool Archived { get; set; }
    public string ImapHost { get; set; } = string.Empty;
    public int ImapPort { get; set; }
    public bool SendingEnabled { get; set; }
    public string? SmtpHost { get; set; }
    public int? SmtpPort { get; set; }
    public List<MailboxGrantDTO> Grants { get; set; } = [];
}

public class MailboxGrantDTO
{
    public long UserId { get; set; }
    public bool CanSend { get; set; }
}

public class MailboxFolderDTO
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public char? Delimiter { get; set; }
    public MailboxFolderKind Kind { get; set; }
    public bool Selectable { get; set; }
}

public class MailboxMessageInfo : IIdentifiable
{
    public long Id { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string Correspondent { get; set; } = string.Empty;
    public DateTime ReceivedAt { get; set; }
    public bool IsRead { get; set; }
    public MailboxFolderKind? PendingMove { get; set; }
    public string? MoveError { get; set; }
}

public class MailboxMessageDTO : MailboxMessageInfo
{
    public string? From { get; set; }
    public string? To { get; set; }
    public string? ReplyAddress { get; set; }
    public string? Text { get; set; }
    public bool HasHtml { get; set; }
    public bool HasRawSource { get; set; }
    public string? ContentUnavailable { get; set; }
    public List<MailboxAttachmentDTO> Attachments { get; set; } = [];
}

public class MailboxHtmlPreviewDTO
{
    public string Document { get; set; } = string.Empty;
    public List<string> Links { get; set; } = [];
}

public class MailboxAttachmentDTO
{
    public int Index { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public bool CanPreview { get; set; }
}

public class MailboxDeliveryInfo : IIdentifiable
{
    public long Id { get; set; }
    public long? MailboxId { get; set; }
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public long? RequestedById { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public MailboxDeliveryStatus Status { get; set; }
    public string? Error { get; set; }
}

public class MailboxBulkChangeResult
{
    /// <summary>
    ///   Number of messages that were changed or queued to be moved
    /// </summary>
    public int Changed { get; set; }

    /// <summary>
    ///   Number of messages that were already in the wanted state, are waiting to be moved, or no longer exist
    /// </summary>
    public int Skipped { get; set; }
}
