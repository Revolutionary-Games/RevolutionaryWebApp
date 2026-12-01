namespace RevolutionaryWebApp.Server.Services.Mailboxes;

public enum MailboxRetryResult
{
    Queued,
    NotFound,
    Unavailable,
    QuotaExceeded,
}
