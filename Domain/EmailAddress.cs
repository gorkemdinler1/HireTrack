using System.Net.Mail;

namespace HireTrack;

public static class EmailAddress
{
    public static bool Valid(string address) =>
        address.Length <= 254 && MailAddress.TryCreate(address, out var parsed) &&
        parsed.Address == address && parsed.Host.Contains('.') && !parsed.Host.EndsWith('.') &&
        !address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));
}
