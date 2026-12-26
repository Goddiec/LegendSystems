using MailKit;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using MimeKit;
using MySqlConnector;

namespace LegendSystems.API.Services;

public sealed class EmailService
{
    private readonly IDataProtectionProvider _protection;

    public EmailService(IDataProtectionProvider protection)
    {
        _protection = protection;
    }

    public async Task SendAsync(
        MySqlConnection connection,
        string recipient,
        string subject,
        string body,
        CancellationToken cancellationToken,
        byte[]? pdf = null,
        string? fileName = null, string? cc = null)
    {
        string host;
        string username;
        string password;
        string encryption;
        string sender;
        string name;
        int port;

        // Load company email settings
        await using (var command = new MySqlCommand(@"
            SELECT
                email_enabled,
                sender_name,
                from_email,
                smtp_server,
                smtp_port,
                smtp_username,
                smtp_password,
                smtp_encryption
            FROM tblemailsettings
            WHERE id = 1", connection))
        await using (var reader =
            await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken) ||
                !reader.GetBoolean(0))
            {
                throw new InvalidOperationException(
                    "Email is not enabled for this company.");
            }

            string Read(int i) =>
                reader.IsDBNull(i) ? "" : reader.GetString(i);

            name = Read(1);
            sender = Read(2);
            host = Read(3);
            port = reader.GetInt32(4);
            username = Read(5);
            password = Read(6);
            encryption = Read(7);
        }

        // Validate SMTP configuration
        if (string.IsNullOrWhiteSpace(host) ||
            string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrEmpty(password))
        {
            throw new InvalidOperationException(
                "Save the SMTP server, username and password first.");
        }

        // Configure encryption
        var security = encryption.Trim().ToUpperInvariant() switch
        {
            "STARTTLS" => SecureSocketOptions.StartTls,
            "SSL" => SecureSocketOptions.SslOnConnect,
            "SSL/TLS" => SecureSocketOptions.SslOnConnect,
            "TLS" => SecureSocketOptions.SslOnConnect,

            _ => throw new InvalidOperationException(
                "Invalid SMTP encryption.")
        };

        // Decrypt saved SMTP password
        password = _protection
            .CreateProtector("BackOffice.EmailSettings.v1")
            .Unprotect(password);

        // Create email message
        var message = new MimeMessage();

        message.From.Add(new MailboxAddress(name, sender));
        message.To.Add(MailboxAddress.Parse(recipient));
        if (!string.IsNullOrWhiteSpace(cc))
            foreach (var address in cc.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                message.Cc.Add(MailboxAddress.Parse(address.Trim()));
        message.Subject = subject;

        // Create email body
        var content = new BodyBuilder
        {
            TextBody = body
        };

        // Attach PDF document when supplied
        if (pdf is not null && pdf.Length > 0)
        {
            content.Attachments.Add(
                fileName ?? "Document.pdf",
                pdf,
                new ContentType("application", "pdf"));
        }

        message.Body = content.ToMessageBody();

        // Connect using MailKit SMTP client
        using var client = new MailKit.Net.Smtp.SmtpClient
        {
            Timeout = 20000
        };

        await client.ConnectAsync(
            host,
            port,
            security,
            cancellationToken);

        await client.AuthenticateAsync(
            username,
            password,
            cancellationToken);

        await client.SendAsync(
            message,
            cancellationToken);

        // SMTP acceptance has already succeeded; a failed QUIT must not trigger a resend.
        try { await client.DisconnectAsync(true, cancellationToken); }
        catch (Exception) { }
    }
}