using System.Net.Mail;
using ReleaseMaster.Api;

namespace ReleaseMaster.Domain;

/// <summary>
/// Versand über den Mailserver des Kunden (ohne Anmeldung, wie bei internen Relays üblich) oder als .eml-Datei in einen
/// Ablageordner. Ohne beides ist der Versand aus und die App zeigt die Links zum Kopieren.
/// </summary>
public sealed class Mailer(Db db, IConfiguration cfg)
{
    private string S(string key) => AdminApi.Setting(db, cfg, key);

    public bool Configured => S("Mail:From").Length > 0 && (S("Mail:Host").Length > 0 || S("Mail:PickupDirectory").Length > 0);

    public void Send(string to, string subject, string body)
    {
        using var msg = new MailMessage(S("Mail:From"), to, subject, body) { BodyEncoding = System.Text.Encoding.UTF8, SubjectEncoding = System.Text.Encoding.UTF8 };
        using var smtp = new SmtpClient();
        if (S("Mail:PickupDirectory") is { Length: > 0 } dir)
        {
            smtp.DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory;
            smtp.PickupDirectoryLocation = dir;
        }
        else
        {
            smtp.Host = S("Mail:Host");
            smtp.Port = int.TryParse(S("Mail:Port"), out var p) ? p : 25;
            smtp.EnableSsl = S("Mail:Ssl").Equals("ja", StringComparison.OrdinalIgnoreCase) || S("Mail:Ssl").Equals("true", StringComparison.OrdinalIgnoreCase);
            smtp.Timeout = 15000;
        }
        smtp.Send(msg);
    }
}
