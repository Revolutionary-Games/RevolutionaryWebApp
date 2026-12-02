namespace RevolutionaryWebApp.Server.Services.Mailboxes;

using Shared.Models.Enums;

public sealed record RemoteMailboxFolder(string FullName, string Name, char? Delimiter, MailboxFolderKind Kind,
    bool Selectable);
