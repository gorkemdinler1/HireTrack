using System.Net.Mail;
using MailKit.Security;

namespace HireTrack;

public sealed class MailSettings
{
    public string Mode { get; init; } = "off";
    public string Host { get; init; } = "";
    public int Port { get; init; } = 587;
    public string Sender { get; init; } = "";
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";
    public SecureSocketOptions Security => Mode == "sandbox" ? SecureSocketOptions.None :
        Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;

    public static MailSettings Load(IConfiguration configuration)
    {
        var mail = configuration.GetSection("Mail");
        var mode = mail["Mode"]?.Trim().ToLowerInvariant() ?? "off";
        if (mode == "off") return new();
        if (mode == "sandbox")
        {
            // Sandbox never reads relay credentials, sender or SMTP host overrides.
            var host = mail["SandboxHost"] ?? "127.0.0.1";
            if (host is not ("127.0.0.1" or "mailpit"))
                throw new InvalidOperationException("Sandbox requires local Mailpit.");
            return new() { Mode = mode, Host = host, Port = 1025, Sender = "recruiting@hiretrack.test" };
        }

        var options = mail.Get<MailSettings>() ?? throw new InvalidOperationException("Missing mail configuration.");
        if (mode != "smtp" || options.Mode != mode || string.IsNullOrWhiteSpace(options.Host) ||
            options.Port is < 1 or > 65535 || !ValidAddress(options.Sender) ||
            string.IsNullOrWhiteSpace(options.Username) || string.IsNullOrEmpty(options.Password))
            throw new InvalidOperationException("Set Mail__Mode to off, sandbox or smtp. SMTP requires Host, Port, Sender, Username and Password.");
        return options;
    }

    public static bool ValidAddress(string address) =>
        address.Length <= 254 && MailAddress.TryCreate(address, out var parsed) &&
        parsed.Address == address && parsed.Host.Contains('.') && !parsed.Host.EndsWith('.') &&
        !address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));
}
