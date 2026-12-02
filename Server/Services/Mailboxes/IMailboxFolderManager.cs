namespace RevolutionaryWebApp.Server.Services.Mailboxes;

using System.Threading;
using System.Threading.Tasks;
using Models;

/// <summary>
///   Creates and deletes folders directly on the IMAP server of a mailbox
/// </summary>
public interface IMailboxFolderManager
{
    /// <summary>
    ///   Creates a new folder on the mail server
    /// </summary>
    /// <param name="mailbox">Mailbox with the connection settings</param>
    /// <param name="parentFullName">Full name of the parent folder, null to create a top level folder</param>
    /// <param name="name">Name of the new folder</param>
    /// <param name="cancellationToken">Cancellation</param>
    /// <returns>
    ///   Info about the created folder, or null when the folder was created but the server didn't report it. In that
    ///   case the folder is found by the next mailbox synchronization.
    /// </returns>
    /// <exception cref="MailboxFolderException">When the folder can't be created</exception>
    public Task<RemoteMailboxFolder?> Create(Mailbox mailbox, string? parentFullName, string name,
        CancellationToken cancellationToken);

    /// <summary>
    ///   Renames a folder on the mail server, keeping it in the same parent folder. Subfolders are renamed along
    ///   with it by the server.
    /// </summary>
    /// <returns>Info about the folder after the rename</returns>
    /// <exception cref="MailboxFolderException">When the folder can't be renamed</exception>
    public Task<RemoteMailboxFolder> Rename(Mailbox mailbox, string fullName, string newName,
        CancellationToken cancellationToken);

    /// <summary>
    ///   Deletes an empty folder from the mail server. A folder that already doesn't exist is not an error.
    /// </summary>
    /// <exception cref="MailboxFolderException">When the folder can't be deleted</exception>
    public Task Delete(Mailbox mailbox, string fullName, CancellationToken cancellationToken);
}
