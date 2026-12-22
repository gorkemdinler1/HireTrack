using Microsoft.EntityFrameworkCore;

namespace HireTrack;

/// <summary>Fictional Turkish recruiting workspace. The caller owns the startup transaction.</summary>
public static class Demo
{
    private sealed record Profile(int Job, string Name, string Role, string Source, int DaysAgo,
        string Stage, string Note = "", int? Slot = null, int HireAfterDays = 12);

    private static readonly TimeSpan Turkey = TimeSpan.FromHours(3);

    public static async Task SeedAsync(HireDb db)
    {
        if (await db.Jobs.AnyAsync()) return;

        var now = DateTimeOffset.UtcNow;
        var today = new DateTimeOffset(now.ToOffset(Turkey).Date, Turkey).ToUniversalTime();

        Job Posting(string title, string department, string location, string mode, int age, string description) =>
            new()
            {
                Title = title, Department = department, Location = location, Mode = mode,
                Description = description, CreatedAt = today.AddDays(-age).AddHours(9), IsOpen = true
            };

        Job[] jobs =
        [
            Posting(".NET Geliştirici", "Mühendislik", "İstanbul", "Hibrit", 34,
                "Ödeme servislerinde C# ve ASP.NET Core ile API geliştirecek bir ekip arkadaşı arıyoruz. PostgreSQL sorgularını iyileştirecek ve kritik akışlar için entegrasyon testleri yazacaksın."),
            Posting("Ürün Tasarımcısı", "Tasarım", "İstanbul", "Uzaktan", 31,
                "Mobil uygulamanın üyelik ve ödeme akışlarını tasarlayacaksın. Kullanıcı araştırması, Figma ve erişilebilir bileşen tasarımı deneyimi bekliyoruz. Başvuruna iki vaka çalışması ekle."),
            Posting("Veri Analisti", "Veri ve Analitik", "Ankara", "Hibrit", 23,
                "Ürün ekibinin deney sonuçlarını SQL ile analiz edecek ve Power BI raporlarını yöneteceksin. Analizlerini iş birimlerine açık bir dille sunabilmeni önemsiyoruz."),
            Posting("Müşteri Başarı Uzmanı", "Müşteri Deneyimi", "İzmir", "Ofis", 28,
                "Kurumsal müşterilerimizin ilk kurulumlarını koordine edecek, eğitimler verecek ve ürün kullanımlarını takip edeceksin. CRM deneyimi ve İngilizce iletişim becerisi bekliyoruz."),
            Posting("Frontend Geliştirici", "Mühendislik", "Ankara", "Uzaktan", 18,
                "React ve TypeScript ile yönetim panelimizi geliştireceksin. Tasarım ekibiyle ortak bir bileşen kütüphanesi oluşturacak ve uçtan uca tarayıcı testleri yazacaksın."),
            Posting("Test Otomasyon Uzmanı", "Kalite", "İstanbul", "Hibrit", 43,
                "Web ve API testlerini Playwright ile otomatikleştirip CI süreçlerine dahil edeceksin. Hata raporlama ve test verisi hazırlama deneyimi arıyoruz.")
        ];
        jobs[^1].IsOpen = false;

        var profiles = Profiles();
        var candidates = profiles.Select((p, i) => new Candidate
        {
            Skills = DemoSkills(p.Job, i),
            Name = p.Name, CurrentRole = p.Role, Source = p.Source,
            Email = Email(p.Name), Phone = $"+90 000 000 00 {i + 1:00}",
            CreatedAt = p.DaysAgo == 0
                ? today + (now - today) * (0.9 - i % 8 * 0.1)
                : today.AddDays(-p.DaysAgo).AddHours(9 + i % 8).AddMinutes(i * 13 % 60)
        }).ToArray();
        db.Jobs.AddRange(jobs);
        db.Candidates.AddRange(candidates);
        await db.SaveChangesAsync();

        var applications = profiles.Select((p, i) => new Application
        {
            JobId = jobs[p.Job].Id, CandidateId = candidates[i].Id, Stage = p.Stage,
            CreatedAt = candidates[i].CreatedAt, UpdatedAt = candidates[i].CreatedAt
        }).ToArray();
        db.Applications.AddRange(applications);
        await db.SaveChangesAsync();

        var sessions = Upcoming(today, now);
        for (int i = 0; i < profiles.Length; i++)
            AddHistory(db, profiles[i], applications[i], sessions, i);
        await db.SaveChangesAsync();
        await SeedEvaluations(db, candidates, applications);
    }

    private static async Task SeedEvaluations(HireDb db, Candidate[] people, Application[] applications)
    {
        var admin = await db.Accounts.OrderBy(a => a.Id).FirstAsync(a => a.Role == Roles.Admin);
        // External interviews are recorded by the workspace administrator. The
        // second round illustrates that not every skill is rated at every meeting.
        void Rate(string name, int round, int knowledge, int problem, int practical, int communication,
            string strengths, string improvements, params (string Skill, int Score)[] scores)
        {
            var candidate = people.Single(c => c.Name == name);
            var app = applications.Single(a => a.CandidateId == candidate.Id);
            var meeting = db.Interviews.Local.Where(i => i.ApplicationId == app.Id && i.Status == "completed")
                .OrderBy(i => i.StartsAt).ElementAt(round);
            var at = meeting.StartsAt.AddMinutes(meeting.Minutes + 15);
            db.Evaluations.Add(new InterviewEvaluation
            {
                InterviewId = meeting.Id, AuthorId = admin.Id, AuthorName = admin.FullName,
                Knowledge = knowledge, ProblemSolving = problem, Practical = practical, Communication = communication,
                Strengths = strengths, Improvements = improvements, UpdatedAt = at, Revision = 1,
                SkillScores = scores.Select(s => new SkillRating { Skill = s.Skill, Score = s.Score }).ToList()
            });
            db.Activities.Add(new Activity
            {
                ApplicationId = app.Id, InterviewId = meeting.Id, AuthorId = admin.Id, Kind = "evaluation",
                Text = $"Mülakat değerlendirmesi eklendi · {admin.FullName}", CreatedAt = at
            });
            if (at > app.UpdatedAt) app.UpdatedAt = at;
        }

        Rate("Ali Erdem", 0, 4, 5, 3, 4,
            "Yinelenen kuyruk mesajlarını ayırt eden bir çözüm tasarladı.",
            "Hata senaryolarını entegrasyon testlerine ekleyebilir.",
            ("C#", 4), ("ASP.NET Core", 3), ("Docker", 4));
        Rate("Damla Sönel", 0, 5, 4, 5, 4,
            "Ödeme akışındaki yarış durumunu bir testle gösterip giderdi.",
            "Dağıtık izleme adımlarını daha açık belgeleyebilir.",
            ("C#", 5), ("ASP.NET Core", 5), ("PostgreSQL", 3));
        Rate("Gizem Yavuz", 0, 4, 4, 4, 5,
            "Servis sınırlarını somut örneklerle anlattı.",
            "Yük testinde farklı veri boyutlarını deneyebilir.",
            ("C#", 4), ("ASP.NET Core", 4));
        Rate("Gizem Yavuz", 1, 5, 5, 4, 5,
            "Geciken isteklerin kaynağını servis günlüklerinden buldu.",
            "Yoğun trafikte bağlantı havuzunu ölçümle boyutlandırabilir.",
            ("C#", 5), ("PostgreSQL", 5));
        await db.SaveChangesAsync();
    }

    private static string[] DemoSkills(int job, int index) => job switch
    {
        0 => ["C#", "ASP.NET Core", index % 2 == 0 ? "PostgreSQL" : "Docker"],
        1 => ["Figma", index % 2 == 0 ? "Prototipleme" : "UX araştırması"],
        2 => ["SQL", "Power BI", index % 2 == 0 ? "Python" : "Excel"],
        3 => ["CRM", index % 2 == 0 ? "İngilizce" : "Müşteri eğitimi"],
        4 => ["React", "TypeScript", index % 2 == 0 ? "Next.js" : "Figma"],
        _ => ["Playwright", "CI/CD", "API testi"]
    };

    private static string Email(string name) => name.Replace('İ', 'i').ToLowerInvariant()
        .Replace(' ', '.').Replace('ı', 'i').Replace('ç', 'c').Replace('ğ', 'g')
        .Replace('ö', 'o').Replace('ş', 's').Replace('ü', 'u') + "@example.com";

    private static DateTimeOffset[] Upcoming(DateTimeOffset today, DateTimeOffset now)
    {
        // Keep near-term interviews in business hours even if the demo starts late in the evening.
        var next = today.AddHours(10) > now.AddHours(1) ? today : today.AddDays(1);
        return
        [
            next.AddHours(10), next.AddHours(13.5), next.AddHours(16),
            today.AddDays(2).AddHours(11), today.AddDays(3).AddHours(14),
            today.AddDays(5).AddHours(15.5), today.AddDays(6).AddHours(10.5)
        ];
    }

    private static void AddHistory(HireDb db, Profile profile, Application application,
        DateTimeOffset[] sessions, int index)
    {
        void Log(string kind, string text, DateTimeOffset at)
        {
            db.Activities.Add(new Activity
            {
                ApplicationId = application.Id, Kind = kind, Text = text, CreatedAt = at
            });
            if (at > application.UpdatedAt) application.UpdatedAt = at;
        }

        var created = application.CreatedAt;
        RecruitingStore.LogStage(db, application, null, "applied", created);
        if (profile.Stage == "applied") return;

        RecruitingStore.LogStage(db, application, "applied", "screening", created.AddDays(1));
        if (profile.Note.Length > 0)
            Log("note", profile.Note, created.AddDays(1).AddMinutes(45));
        if (profile.Stage == "screening") return;
        if (profile.Stage == "rejected")
        {
            RecruitingStore.LogStage(db, application, "screening", "rejected", created.AddDays(3));
            return;
        }

        RecruitingStore.LogStage(db, application, "screening", "interview", created.AddDays(3));
        string[] interviewers = ["Seda Tekin", "Alp Uzun", "Nil Özcan", "İdil Koç", "Umut Aksoy", "Canan Eren"];
        var host = interviewers[profile.Job];
        void InterviewAt(DateTimeOffset start, string status, DateTimeOffset booked)
        {
            var interview = new Interview
            {
                ApplicationId = application.Id, StartsAt = start, Minutes = index % 2 == 0 ? 45 : 60,
                Interviewer = host, Location = profile.Job switch
                {
                    3 => "İzmir ofisi · Salon 2", 2 => "Microsoft Teams", _ => "Google Meet"
                },
                Status = status, CreatedAt = booked
            };
            db.Interviews.Add(interview);
            var details = $" · {start.ToOffset(Turkey):dd.MM.yyyy HH:mm} · {host}";
            Log("interview", "Mülakat planlandı" + details, booked);
            if (status == "completed")
                Log("interview", "Mülakat tamamlandı" + details, start.AddMinutes(interview.Minutes));
            if (status == "cancelled")
                Log("interview", "Mülakat iptal edildi" + details, booked.AddHours(1));
        }

        var scheduled = created.AddDays(3).AddMinutes(15);
        if (profile.Slot is int slot)
        {
            if (slot == 0)
                InterviewAt(sessions[slot].AddHours(1), "cancelled", scheduled);
            if (profile.Name == "Ali Erdem")
                InterviewAt(created.AddDays(5), "completed", scheduled);
            InterviewAt(sessions[slot], "scheduled", scheduled.AddHours(2));
            return;
        }

        var interviewDay = new DateTimeOffset(created.ToOffset(Turkey).Date, Turkey).ToUniversalTime().AddDays(6);
        InterviewAt(interviewDay.AddHours(10 + index % 6), "completed", scheduled);
        if (profile.Name == "Gizem Yavuz")
            InterviewAt(interviewDay.AddDays(1).AddHours(13), "completed", interviewDay.AddHours(16));
        if (profile.Stage == "interview") return;
        RecruitingStore.LogStage(db, application, "interview", "offer", created.AddDays(8));
        if (profile.Stage == "hired")
            RecruitingStore.LogStage(db, application, "offer", "hired", created.AddDays(profile.HireAfterDays));
    }

    private static Profile[] Profiles() =>
    [
        new(0, "Ece Kaya", "Backend Geliştirici", "LinkedIn", 0, "applied"),
        new(1, "Mert Yalçın", "UI Tasarımcısı", "Referans", 0, "applied"),
        new(2, "Defne Çelik", "İş Zekâsı Analisti", "Kariyer sitesi", 0, "applied"),
        new(4, "Bora Özkan", "React Geliştirici", "E-posta", 1, "applied"),
        new(3, "Selin Demir", "Müşteri Temsilcisi", "LinkedIn", 1, "applied"),
        new(0, "Arda Kılıç", "Yazılım Mühendisi", "Referans", 1, "applied"),
        new(2, "Cemre Yılmaz", "Raporlama Uzmanı", "LinkedIn", 2, "applied"),
        new(4, "Kaan Gür", "Web Geliştirici", "Kariyer sitesi", 2, "applied"),
        new(1, "Duru Şen", "UX Tasarımcısı", "LinkedIn", 3, "applied"),
        new(0, "Emir Arslan", "Full Stack Geliştirici", "Kariyer sitesi", 3, "applied"),
        new(3, "Lara Aksu", "Hesap Yöneticisi", "Referans", 3, "applied"),
        new(0, "Kerem Acar", "C# Geliştirici", "LinkedIn", 4, "applied"),
        new(4, "Nehir Ersoy", "Arayüz Geliştirici", "LinkedIn", 4, "applied"),
        new(1, "Deniz Akın", "Dijital Tasarımcı", "E-posta", 5, "applied"),

        new(0, "Aylin Güneş", "Backend Mühendisi", "LinkedIn", 2, "screening", "Son projesindeki ödeme entegrasyonunu ilk görüşmede dinleyelim."),
        new(4, "Barış Ekin", "Frontend Geliştirici", "Referans", 3, "screening", "Erişilebilir form bileşenleri için örnek bir çalışma gönderdi."),
        new(2, "Melis Polat", "Veri Analisti", "LinkedIn", 3, "screening", "SQL deneyimi var. Deney tasarımı üzerine kısa bir vaka paylaşılacak."),
        new(3, "Tolga Ergin", "Müşteri İlişkileri Uzmanı", "Kariyer sitesi", 4, "screening", "Kurumsal müşteri eğitimlerini İngilizce de verebiliyor."),
        new(1, "Elif Taş", "Ürün Tasarımcısı", "E-posta", 4, "screening", "Portföyündeki ilk kullanım akışına ait araştırma notlarını istedik."),
        new(0, "Ozan İnce", ".NET Geliştirici", "Referans", 5, "screening", "Veritabanı geçişi projesinde aldığı sorumlulukları görüşelim."),
        new(2, "Sena Alkan", "BI Analisti", "Kariyer sitesi", 6, "screening", "Power BI ile hazırladığı haftalık satış panosunu sunacak."),
        new(4, "Eren Ünal", "JavaScript Geliştirici", "LinkedIn", 6, "screening", "TypeScript ve test deneyimi için teknik ekibin görüşünü bekliyoruz."),
        new(1, "Zeynep Tütüncü", "UX Araştırmacısı", "Referans", 7, "screening", "Kullanıcı görüşmelerinden tasarıma geçiş sürecini konuşalım."),
        new(3, "Onur Evren", "Satış Uzmanı", "LinkedIn", 8, "screening", "Müşteri yenileme süreciyle ilgili deneyimini paylaşacak."),

        new(0, "Aslı Yıldız", "Yazılım Mühendisi", "Referans", 5, "interview", "Teknik görüşmede ASP.NET Core ve eş zamanlı işlemler üzerine konuşalım.", 0),
        new(1, "Can Özdemir", "UX Tasarımcısı", "LinkedIn", 6, "interview", "Görüşmede mobil bankacılık vaka çalışmasını sunacak.", 1),
        new(2, "İpek Aydın", "Ürün Analisti", "Kariyer sitesi", 7, "interview", "Analiz örneğini paylaştı. SQL çözümünü birlikte inceleyelim.", 2),
        new(4, "Mete Toprak", "Frontend Mühendisi", "LinkedIn", 8, "interview", "Canlı kodlama için React başlangıç projesini gönderdik.", 3),
        new(3, "Derya Kurt", "Müşteri Başarı Uzmanı", "Referans", 8, "interview", "Müşteri toplantısı simülasyonu için örnek senaryo hazır.", 4),
        new(0, "Ali Erdem", "Backend Geliştirici", "LinkedIn", 9, "interview", "Mesaj kuyruğu ve işlem tutarlılığı örneğini teknik ekiple değerlendirelim.", 5),
        new(2, "Buse Ekinci", "Veri Uzmanı", "E-posta", 10, "interview", "Raporunu ürün ve veri ekiplerine birlikte sunacak.", 6),
        new(4, "Berk Duman", "React Geliştirici", "Kariyer sitesi", 11, "interview", "Performans ölçümleri üzerine bir örnek hazırlayacak."),

        new(0, "Damla Sönel", "Kıdemli Yazılım Uzmanı", "LinkedIn", 10, "offer", "Ödeme altyapısı deneyimi var. İhbar süresi dört hafta."),
        new(1, "Ulaş Arı", "Ürün Tasarımcısı", "Referans", 13, "offer", "Tasarım sistemini kurarken geliştiricilerle birlikte çalışmış."),
        new(3, "Cansu Aydın", "Müşteri Deneyimi Uzmanı", "Kariyer sitesi", 14, "offer", "Yeni müşteri kurulumlarını uçtan uca yönetmiş."),
        new(4, "Fırat Avcı", "Frontend Geliştirici", "LinkedIn", 15, "offer", "Açık kaynak bileşen geliştirme deneyimi var."),

        new(0, "Gizem Yavuz", ".NET Geliştirici", "Referans", 18, "hired", "Servislerin izlenebilirliği konusunda çalışmış.", HireAfterDays: 9),
        new(2, "Yiğit Koç", "Raporlama Uzmanı", "LinkedIn", 21, "hired", "Pazarlama ve ürün ekiplerine ortak rapor hazırlamış."),
        new(5, "Beste Aksoy", "Test Mühendisi", "Kariyer sitesi", 26, "hired", "Tarayıcı testlerini CI üzerinde paralel çalıştırmış.", HireAfterDays: 16),

        new(3, "Efe Bal", "Satış Danışmanı", "E-posta", 13, "rejected", "Aday yalnızca uzaktan çalışma seçeneklerini değerlendiriyor."),
        new(0, "Nisan Soylu", "Web Geliştirici", "LinkedIn", 17, "rejected", "Aday arayüz geliştirmeye odaklanmak istediğini iletti."),
        new(1, "Volkan Uçar", "Görsel Tasarımcı", "Kariyer sitesi", 19, "rejected", "Portföyünde mobil ürün tasarımı örneği bulunmuyor."),
        new(2, "Esra Korkmaz", "İş Analisti", "LinkedIn", 20, "rejected", "Aday başka bir teklif kabul ettiğini bildirdi."),
        new(5, "Taner Tekin", "Kalite Uzmanı", "Referans", 28, "rejected", "Manuel test ağırlıklı bir rol arıyor."),
        new(5, "Pınar Çınar", "Test Uzmanı", "LinkedIn", 29, "rejected", "Aday taşınma planını ertelediği için başvurusunu geri çekti.")
    ];
}
