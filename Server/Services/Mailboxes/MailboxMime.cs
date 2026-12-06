namespace RevolutionaryWebApp.Server.Services.Mailboxes;

using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using MimeKit;
using MimeKit.Utils;
using Shared.Forms;
using Shared.Models;
using SharedBase.Utilities;

public static class MailboxMime
{
    public const int MaxInboundBytes = 32 * 1024 * 1024;
    public const int MaxSendRequestBytes = 16 * 1024 * 1024;

    private const int MaxPreviewBodyLength = 1024 * 1024;
    private static readonly ParserOptions ParserOptions = new() { MaxMimeDepth = 32 };

    public static bool IsAddress(string? value)
    {
        return value != null && !value.Any(char.IsControl) && MailboxAddress.TryParse(value, out var address) &&
            address.Address.Contains('@') && address.Address == value;
    }

    public static async Task<byte[]> Compose(string from, string senderName, MailboxComposeForm request,
        IFormFileCollection? files, MimeMessage? original, CancellationToken cancellationToken)
    {
        var text = request.Text;

        // HTML emails should always have a plain text alternative for clients that don't show HTML
        if (string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(request.Html))
            text = MailboxHtml.ToPlainText(request.Html, cancellationToken);

        var body = new BodyBuilder { TextBody = text, HtmlBody = request.Html };
        if (files != null)
        {
            foreach (var file in files)
            {
                using var stream = new MemoryStream((int)file.Length);
                await file.CopyToAsync(stream, cancellationToken);
                body.Attachments.Add(SafeFileName(file.FileName), stream.ToArray());
            }
        }

        var sender = MailboxAddress.Parse(from);
        sender.Name = senderName;
        using var message = new MimeMessage();
        message.Subject = request.Subject;
        message.Body = body.ToMessageBody();
        message.MessageId = MimeUtils.GenerateMessageId();

        message.From.Add(sender);
        message.To.Add(MailboxAddress.Parse(request.Recipient));

        if (!string.IsNullOrWhiteSpace(original?.MessageId))
        {
            message.InReplyTo = original.MessageId;
            foreach (var reference in original.References.TakeLast(50))
                message.References.Add(reference);

            message.References.Add(original.MessageId);
        }

        using var buffer = new MemoryStream();
        await message.WriteToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    public static async Task<MimeMessage> Load(byte[] mime, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(mime, false);
        return await MimeMessage.LoadAsync(ParserOptions, stream, cancellationToken);
    }

    public static void FillDetails(MailboxMessageDTO details, MimeMessage message)
    {
        details.From = message.From.ToString().Truncate(2000);
        details.To = message.To.ToString().Truncate(2000);
        details.ReplyAddress = (message.ReplyTo.Mailboxes.FirstOrDefault() ??
            message.From.Mailboxes.FirstOrDefault())?.Address;
        details.Text = LimitPreview(message.TextBody);
        details.HasHtml = !string.IsNullOrWhiteSpace(message.HtmlBody);
        details.Attachments = GetAttachments(message).Select((part, index) => new MailboxAttachmentDTO
        {
            Index = index,
            FileName = AttachmentName(part),
            ContentType = part.ContentType.MimeType,
            CanPreview = MailboxHtml.CanPreviewAttachment(part),
        }).ToList();
    }

    public static MimeEntity[] GetAttachments(MimeMessage message)
    {
        return message.BodyParts.Where(part => part.IsAttachment || part is MimePart { FileName.Length: > 0 })
            .ToArray();
    }

    public static async Task<byte[]> DecodeAttachment(MimeEntity part, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        switch (part)
        {
            case MimePart { Content: { } content }:
                await content.DecodeToAsync(buffer, cancellationToken);
                break;
            case MessagePart { Message: { } nested }:
                await nested.WriteToAsync(buffer, cancellationToken);
                break;
        }

        return buffer.ToArray();
    }

    public static string AttachmentName(MimeEntity part)
    {
        return SafeFileName(part.ContentDisposition?.FileName ?? part.ContentType.Name ??
            (part is MessagePart ? "message.eml" : "attachment"));
    }

    public static string? LimitPreview(string? body)
    {
        return body?.Length > MaxPreviewBodyLength ? body[..MaxPreviewBodyLength] : body;
    }

    private static string SafeFileName(string name)
    {
        var fileName = Path.GetFileName(name.Replace('\\', '/'));
        var clean = new string(fileName.Where(character => !char.IsControl(character)).ToArray())
            .Trim().Truncate(200);

        return string.IsNullOrWhiteSpace(clean) || clean is "." or ".." ? "attachment" : clean;
    }
}
