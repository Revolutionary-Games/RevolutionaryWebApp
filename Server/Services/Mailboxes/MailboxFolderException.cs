namespace RevolutionaryWebApp.Server.Services.Mailboxes;

using System;

/// <summary>
///   A folder operation failed, the message is safe to show to the user
/// </summary>
public class MailboxFolderException(string message) : Exception(message);
