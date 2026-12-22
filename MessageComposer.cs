using System.Globalization;
using System.Net;
using System.Text;
using MimeKit;

namespace HireTrack;

internal sealed record MailContent(Guid MessageId, string Sender, string Recipient, string Kind, string Audience,
    string CandidateName, string JobTitle, int? InterviewId, DateTimeOffset? StartsAt, int Minutes,
    string? Location, string CalendarUid, DateTimeOffset CreatedAt);

internal static class MessageComposer
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    public static MimeMessage Compose(MailContent data)
    {
        var candidate = SingleLine(data.CandidateName);
        var job = SingleLine(data.JobTitle);
        var reviewer = data.Audience == "interviewer";
        var (title, note) = data.Kind switch
        {
            "received" => ("Başvurunuz alındı", "Başvurunuzu aldık. İlginiz için teşekkür ederiz."),
            "invitation" => ("Mülakat daveti", reviewer
                ? "Bu görüşme size atandı. Ekteki dosyayla takviminize ekleyebilirsiniz."
                : "Sizi mülakata davet ediyoruz. Ekteki dosyayla görüşmeyi takviminize ekleyebilirsiniz."),
            "reminder24" or "reminder1" => ("Mülakat hatırlatması", "Yaklaşan görüşmenizi hatırlatmak isteriz."),
            "cancellation" => ("Mülakat iptali", reviewer
                ? "Bu görüşmeye katılmanız artık gerekmiyor. Takviminizden kaldırabilirsiniz."
                : "Planlanan görüşmeniz iptal edildi. Takviminizden kaldırabilirsiniz."),
            _ => throw new ArgumentException("Unknown notification kind.")
        };
        var greeting = reviewer ? "Merhaba," : $"Merhaba {candidate},";
        var fields = new List<(string Label, string Value)> { ("Pozisyon", job) };
        if (reviewer) fields.Add(("Aday", candidate));
        if (data.StartsAt is { } start)
        {
            var local = TimeZoneInfo.ConvertTime(start, Istanbul);
            fields.Add(("Tarih", local.ToString("d MMMM yyyy dddd", Turkish)));
            fields.Add(("Saat", $"{local:HH:mm} (Türkiye saati) · {data.Minutes} dakika"));
            if (data.Kind != "cancellation") fields.Add(("Görüşme yeri", SingleLine(data.Location ?? "")));
        }

        var body = new BodyBuilder
        {
            TextBody = $"{title}\n\n{greeting}\n{note}\n\n" +
                string.Join("\n", fields.Select(f => $"{f.Label} · {f.Value}")) + "\n\nHireTrack",
            HtmlBody = Html(title, greeting, note, fields)
        };
        if (data.Kind is "invitation" or "cancellation")
        {
            var cancel = data.Kind == "cancellation";
            var method = cancel ? "CANCEL" : "REQUEST";
            var type = new ContentType("text", "calendar") { Charset = "utf-8" };
            type.Parameters["method"] = method;
            var summary = $"Mülakat · {job}" + (reviewer ? $" · {candidate}" : "");
            var attachment = (MimePart)body.Attachments.Add("mulakat.ics", Calendar(data, method, summary, cancel), type);
            attachment.ContentTransferEncoding = ContentEncoding.Base64;
        }

        var message = new MimeMessage
        {
            MessageId = $"{data.MessageId:N}@hiretrack.local",
            Subject = $"{title} · {job}",
            Body = body.ToMessageBody()
        };
        message.From.Add(new MailboxAddress("HireTrack", data.Sender));
        message.To.Add(new MailboxAddress("", data.Recipient));
        return message;
    }

    private static string SingleLine(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Html(string title, string greeting, string note, List<(string Label, string Value)> fields)
    {
        var rows = string.Concat(fields.Select(f => $"""
            <tr><th align="left" style="padding:10px;color:#616b82;font-weight:normal;width:120px">{f.Label}</th>
            <td style="padding:10px;overflow-wrap:anywhere">{WebUtility.HtmlEncode(f.Value)}</td></tr>
            """));
        return $"""
            <!doctype html><html lang="tr"><body style="margin:0;background:#f6f7fc;color:#1b2039;font:15px/1.6 Arial,sans-serif">
            <div style="max-width:560px;margin:24px auto;background:white;border:1px solid #e4e7ef;border-radius:12px">
            <div style="background:#191931;color:white;padding:16px 24px;border-radius:12px 12px 0 0;font-size:19px"><b>HireTrack</b></div>
            <div style="padding:24px"><h1 style="margin:0;font-size:23px;color:#513bc8">{title}</h1>
            <p>{WebUtility.HtmlEncode(greeting)}</p><p>{note}</p>
            <table style="width:100%;background:#f6f7fc;font-size:14px;border-radius:8px">{rows}</table>
            </div></div></body></html>
            """;
    }

    private static byte[] Calendar(MailContent data, string method, string summary, bool cancel)
    {
        var start = data.StartsAt ?? throw new ArgumentException("Missing interview time.");
        var calendar = new StringBuilder();
        static string Utc(DateTimeOffset time) => time.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        static string Escape(string s) => SingleLine(s).Replace("\\", "\\\\").Replace(",", "\\,").Replace(";", "\\;");
        static string Address(string email) => Uri.EscapeDataString(email).Replace("%40", "@");

        // RFC 5545 lines are folded at 75 octets, never halfway through a UTF-8 character.
        void Line(string value)
        {
            int width = 0;
            foreach (var rune in value.EnumerateRunes())
            {
                if (width + rune.Utf8SequenceLength > 75)
                {
                    calendar.Append("\r\n ");
                    width = 1;
                }
                calendar.Append(rune);
                width += rune.Utf8SequenceLength;
            }
            calendar.Append("\r\n");
        }
        Line("BEGIN:VCALENDAR");
        Line("VERSION:2.0");
        Line("PRODID:-//HireTrack//Interviews//TR");
        Line($"METHOD:{method}");
        Line("BEGIN:VEVENT");
        Line($"UID:{Escape(data.CalendarUid)}");
        Line($"DTSTAMP:{Utc(data.CreatedAt)}");
        Line($"DTSTART:{Utc(start)}");
        Line($"DTEND:{Utc(start.AddMinutes(data.Minutes))}");
        Line($"SEQUENCE:{(cancel ? 1 : 0)}");
        Line(cancel ? "STATUS:CANCELLED" : "STATUS:CONFIRMED");
        Line($"SUMMARY:{Escape(summary)}");
        if (!cancel) Line($"LOCATION:{Escape(data.Location ?? "")}");
        Line($"ORGANIZER;CN=HireTrack:mailto:{Address(data.Sender)}");
        Line($"ATTENDEE;RSVP=FALSE:mailto:{Address(data.Recipient)}");
        Line("END:VEVENT");
        Line("END:VCALENDAR");
        return Encoding.UTF8.GetBytes(calendar.ToString());
    }
}
