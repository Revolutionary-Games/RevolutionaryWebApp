namespace RevolutionaryWebApp.Server.Services.Mailboxes;

using System.Threading;
using System.Threading.Tasks;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Models;

public class MailboxConnections(IDataProtectionProvider dataProtection, IConfiguration configuration,
    ILogger<MailboxConnections> logger) : BaseEmailConfig(configuration)
{
    private readonly IDataProtector protector =
        dataProtection.CreateProtector("RevolutionaryWebApp.Mailboxes.Password");

    public string DefaultAddress => FromAddress;
    public string DefaultName => SenderName;

    public static async Task ConnectSmtp(SmtpClient client, string host, int port, SecureSocketOptions security,
        string username, string password, ILogger? logger, CancellationToken cancellationToken)
    {
        await MailHostConnector.ConnectAsync(client, host, port, security, logger, cancellationToken);
        if (!string.IsNullOrEmpty(password))
            await client.AuthenticateAsync(username, password, cancellationToken);
    }

    public static SecureSocketOptions SmtpSecurity(int port, bool requireTls)
    {
        if (port == 465)
            return SecureSocketOptions.SslOnConnect;

        return requireTls ? SecureSocketOptions.StartTls : SecureSocketOptions.StartTlsWhenAvailable;
    }

    public string ProtectPassword(string password)
    {
        return protector.Protect(password);
    }

    public async Task ConnectImap(ImapClient client, Mailbox mailbox, CancellationToken cancellationToken)
    {
        var password = protector.Unprotect(mailbox.ProtectedPassword!);
        var port = mailbox.ImapPort!.Value;
        await MailHostConnector.ConnectAsync(client, mailbox.ImapHost!, port,
            port == 143 ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect, logger, cancellationToken);
        await client.AuthenticateAsync(mailbox.Address!, password, cancellationToken);
    }

    public string DescribeDeliveryServer(Mailbox? mailbox)
    {
        if (mailbox == null)
            return Configured ? $"{Host}:{Port}" : "not configured";

        return $"{mailbox.SmtpHost}:{mailbox.SmtpPort}";
    }

    public Task ConnectDelivery(SmtpClient client, Mailbox? mailbox, CancellationToken cancellationToken)
    {
        if (mailbox == null)
        {
            ThrowIfNotConfigured();
            return ConnectSmtp(client, Host, Port, SmtpSecurity(Port, RequireTls), FromAddress, EmailPassword,
                logger, cancellationToken);
        }

        var port = mailbox.SmtpPort!.Value;
        return ConnectSmtp(client, mailbox.SmtpHost!, port, SmtpSecurity(port, true), mailbox.Address!,
            protector.Unprotect(mailbox.ProtectedPassword!), logger, cancellationToken);
    }
}
