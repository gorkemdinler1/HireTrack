"""UI regression tests. Run on a fresh HireTrack demo, never against real applicant data."""

import csv
import json
import os
import secrets
from datetime import UTC, datetime, timedelta, timezone
from email import policy
from email.parser import BytesParser
from time import monotonic, sleep
from urllib.error import URLError
from urllib.parse import urlencode
from urllib.request import ProxyHandler, build_opener

from playwright.sync_api import expect, sync_playwright


def check_loki(trace, marker):
    """Correlate a real denied request without forwarding any application cookies."""
    opener = build_opener(ProxyHandler({}))
    assert len(trace) == 32 and trace.isalnum()
    query = urlencode({"query": '{app="hiretrack"} |= "' + trace + '"', "limit": 50})
    deadline = monotonic() + 40
    while monotonic() < deadline:
        try:
            with opener.open(
                "http://127.0.0.1:3100/loki/api/v1/query_range?" + query, timeout=5
            ) as response:
                streams = json.load(response)["data"]["result"]
        except URLError:
            sleep(1)
            continue
        for stream in streams:
            for _, line, *_ in stream["values"]:
                assert marker not in line and "hiretrack.access" not in line
                event = json.loads(line)
                if (
                    event.get("Action") == "audit.list"
                    and event.get("TraceId") == trace
                ):
                    assert event["StatusCode"] == 403 and event["Route"] == "/api/audit"
                    print(
                        "PASS Serilog to Loki delivery, request correlation and query string exclusion"
                    )
                    return
        sleep(0.5)
    raise AssertionError("Expected the denied audit request in local Loki")


def check_mailbox(day, candidate, reviewer):
    """Inspect the actual SMTP messages without forwarding HireTrack cookies."""
    opener = build_opener(ProxyHandler({}))

    def get(path):
        with opener.open("http://127.0.0.1:8025/api/v1/" + path, timeout=5) as response:
            return response.read()

    subjects = {
        candidate: {"Başvurunuz alındı", "Mülakat daveti", "Mülakat iptali"},
        reviewer: {"Mülakat daveti", "Mülakat iptali"},
    }
    calendars = {address: set() for address in subjects}
    for item in json.loads(get("messages"))["messages"]:
        addresses = [recipient["Address"] for recipient in item["To"]]
        if not set(addresses).intersection(subjects):
            continue
        (address,) = addresses
        message = BytesParser(policy=policy.default).parsebytes(
            get(f"message/{item['ID']}/raw")
        )
        title, role = str(message["Subject"]).split(" · ")
        assert role == "Platform Mühendisi"
        subjects[address].remove(title)
        plain = message.get_body(preferencelist=("plain",)).get_content()
        html = message.get_body(preferencelist=("html",)).get_content()
        assert title in plain and title in html
        assert all(a not in plain + html for a in subjects)
        assert "C# & SQL" not in plain + html
        if title == "Başvurunuz alındı":
            assert not list(message.iter_attachments())
            continue
        assert "14:15" in plain and "14:15" in html
        (part,) = message.iter_attachments()
        assert part.get_filename() == "mulakat.ics"
        assert part.get_content_type() == "text/calendar"
        lines = part.get_payload(decode=True).decode().splitlines()
        assert "DTSTART:" + day.replace("-", "") + "T111500Z" in lines
        cancel = title == "Mülakat iptali"
        assert ("METHOD:CANCEL" if cancel else "METHOD:REQUEST") in lines
        assert ("SEQUENCE:1" if cancel else "SEQUENCE:0") in lines
        (uid,) = [line for line in lines if line.startswith("UID:")]
        calendars[address].add(uid)
    assert not any(subjects.values()), subjects
    assert all(len(uids) == 1 for uids in calendars.values())
    assert calendars[candidate] != calendars[reviewer]
    print(
        "PASS Mailpit receipts, private recipients and matching iCalendar invitations and cancellations"
    )


def sample_pdf(page):
    """Produce a real two-page file without storing applicant documents in the repo."""
    page.set_content("""
        <!doctype html><html lang="tr"><meta charset="utf-8"><title>Örnek CV</title>
        <style>
          @page { size: A4; margin: 0 }
          body { margin: 0; color: #202941; font: 17px/1.6 sans-serif }
          section { padding: 56px; border-top: 10px solid #6552db }
          section + section { break-before: page }
          header { display: flex; align-items: center; gap: 24px }
          strong { background: #eeebff; color: #5a45cf; font-size: 36px;
            padding: 18px 22px; border-radius: 20px }
          h1, h3, p { margin: 0 }
          h1 { font-size: 44px; line-height: 1.3 }
          h2 { color: #614ac7; font-size: 15px; letter-spacing: 2px;
            margin: 34px 0 16px; border-bottom: 1px solid #ddd9ed; padding-bottom: 8px }
          h3 { margin-top: 18px; font-size: 19px }
          p { color: #495572 }
          small { color: #57607a; margin-top: 16px; display: block }
          b { display: inline-block; background: #eef2fa; padding: 6px 12px;
            margin-right: 4px; border-radius: 8px; font-size: 15px }
        </style>
        <section>
          <header><strong>EK</strong><div><h1>Ela Koral</h1><p>Platform Mühendisi</p></div></header>
          <small>Ankara, Türkiye &nbsp; · &nbsp; ela.koral@example.org &nbsp; · &nbsp; Örnek profil</small>
          <h2>PROFİL</h2>
          <p>Ödeme ve sipariş servisleri geliştiriyorum. Özellikle arka plan
          işlemlerinde veri tutarlılığı ve servis izleme üzerine çalışıyorum.</p>
          <h2>TEKNİK BECERİLER</h2>
          <b>C#</b><b>ASP.NET Core</b><b>PostgreSQL</b><b>Terraform</b>
          <h2>DENEYİM</h2>
          <h3>Platform Mühendisi &nbsp; · &nbsp; 2024 – Günümüz</h3>
          <p>Ödeme kayıtlarını uzlaştıran servisler geliştirdim. Aynı isteğin
          tekrar gönderildiği durumlar için entegrasyon testleri yazdım.</p>
          <h3>Yazılım Geliştirici &nbsp; · &nbsp; 2022 – 2024</h3>
          <p>Sipariş API’sini geliştirdim ve PostgreSQL sorgularını iyileştirdim.</p>
          <h2>EĞİTİM</h2>
          <p>Bilgisayar Mühendisliği · Lisans, 2022</p>
        </section>
        <section>
          <h1>Ela Koral</h1><h2>SEÇİLİ PROJELER</h2>
          <h3>Servis izleme</h3>
          <p>Ödeme hatalarının kaynaklarını bulmak için istek sürelerini
          ve tekrar deneme sayılarını gösteren bir izleme paneli geliştirdim.</p>
          <h3>Test ortamları</h3>
          <p>Test veritabanlarını Terraform ile oluşturan bir iş akışı kurdum.</p>
        </section></html>
    """)
    return page.pdf(prefer_css_page_size=True, print_background=True)


with sync_playwright() as p:
    browser = p.chromium.launch()
    page = browser.new_page(viewport={"width": 1440, "height": 960})
    errors = []
    page.on("pageerror", lambda e: errors.append(str(e)))
    page.set_default_timeout(8000)
    pdf = sample_pdf(page)
    page.goto("http://127.0.0.1:5080")

    def capture(name, full=True):
        if os.getenv("HIRE_SCREENSHOTS") == "1":
            expect(page.locator("#toast")).to_be_hidden()
            page.screenshot(path=name + ".png", full_page=full)

    def check_width(w):
        page.set_viewport_size({"width": w, "height": 844})
        assert page.evaluate("document.body.scrollWidth") == w, w

    def action(key):
        page.locator(f'[data-do="{key}"]').first.click()

    def nav(key):
        page.locator(f'nav [data-do="go:{key}"]').click()

    def fill(**fields):
        for name, value in fields.items():
            page.locator(f'#edit [name="{name}"]').fill(value)

    def submit():
        page.locator("#edit button.primary").click()

    def login(username, password):
        page.fill("#access [name=username]", username)
        page.fill("#access [name=password]", password)
        page.click("#access button")
        expect(page.locator("#shell")).to_be_visible()

    def logout():
        action("out")
        expect(page.locator("#access")).to_be_visible()
        assert not any(
            c["name"].startswith("hiretrack.") for c in page.context.cookies()
        )

    def create_user(username, full_name, role):
        password = secrets.token_hex(20)
        action("newUser")
        fill(username=username, fullName=full_name, password=password)
        page.select_option("#edit [name=role]", role)
        submit()
        row = page.locator(".userRow").filter(has_text=username)
        expect(row).to_contain_text(full_name)
        return password

    def session_cookies():
        return {
            c["name"]: c
            for c in page.context.cookies()
            if c["name"].startswith("hiretrack.")
        }

    def skill_filter(name):
        page.fill("#skillSearch", name)
        page.locator("#skillChoices").get_by_role(
            "button", name=name, exact=True
        ).click()
        page.fill("#skillSearch", "")

    def check_document():
        page.click("#editSkills")
        for skill in ("C#", "ASP.NET Core", "PostgreSQL", "Terraform"):
            page.fill("#skillInput", skill)
            page.press("#skillInput", "Enter")
        page.click("#saveSkills")
        expect(page.locator(".candidateSkill")).to_have_count(4)
        page.set_input_files(
            "#cvFile",
            {"name": "not-a-cv.txt", "mimeType": "text/plain", "buffer": b"test"},
        )
        expect(page.locator("#cvError")).to_contain_text("PDF")
        page.set_input_files(
            "#cvFile",
            {"name": "Ela-Koral-CV.pdf", "mimeType": "application/pdf", "buffer": pdf},
        )
        expect(page.locator("#cvOpen")).to_be_visible(timeout=20000)
        # Exercise the retry path for a binary response as well as JSON.
        page.context.clear_cookies(name="hiretrack.access")
        page.click("#cvOpen")
        image = page.locator("#cvPage")
        expect(image).to_have_attribute("data-page", "1")
        expect(image).to_be_visible()
        expect(page.locator("#cvPosition")).to_have_text("1 / 2")
        page.mouse.move(1, 1)
        capture("resume", False)
        page.click("#cvZoomIn")
        expect(page.locator("#cvScale")).to_contain_text("125")
        page.click("#cvZoomOut")
        expect(page.locator("#cvScale")).to_contain_text("100")
        page.click("#cvNext")
        expect(image).to_have_attribute("data-page", "2")
        page.click("#cvPrevious")
        expect(image).to_have_attribute("data-page", "1")
        with page.expect_download() as download:
            page.click("#cvDownload")
        assert download.value.path().read_bytes() == pdf
        page.click("#cvBack")
        expect(page.locator("#cvOpen")).to_be_visible()
        print(
            "PASS skill editing, two-page PDF preview, token renewal and original download"
        )

    def check_filters():
        nav("people")
        action("layout:list")
        page.click("#advancedToggle")
        skill_filter("C#")
        skill_filter("PostgreSQL")
        rows = page.locator(".personLine")
        expect(rows.filter(has_text="Ela Koral")).to_have_count(1)
        page.mouse.move(1, 1)
        capture("filters", False)
        check_width(390)
        page.set_viewport_size({"width": 1440, "height": 960})
        page.select_option("#cvFilter", "yes")
        expect(rows).to_have_count(1)
        expect(rows.locator(".cvBadge")).to_be_visible()
        page.select_option("#cvFilter", "no")
        expect(rows.filter(has_text="Ela Koral")).to_have_count(0)
        page.select_option("#cvFilter", "")
        skill_filter("Figma")
        expect(rows.filter(has_text="Ela Koral")).to_have_count(0)
        page.select_option("#skillMode", "any")
        expect(rows.filter(has_text="Ela Koral")).to_have_count(1)
        page.select_option("#sourceFilter", label="LinkedIn")
        page.select_option("#stateFilter", "interview")
        page.select_option("#jobFilter", label="Platform Mühendisi")
        page.select_option("#sortPeople", "name")
        today = datetime.now(timezone(timedelta(hours=3))).date()
        page.fill("#applyFrom", today.isoformat())
        page.fill("#applyTo", today.isoformat())
        expect(rows).to_have_count(1)
        page.fill("#applyFrom", (today - timedelta(days=2)).isoformat())
        page.fill("#applyTo", (today - timedelta(days=1)).isoformat())
        expect(rows).to_have_count(0)
        page.click("#resetPeople")
        expect(rows).to_have_count(46)
        page.fill("#query", "Terraform")
        expect(rows.filter(has_text="Ela Koral")).to_have_count(1)
        action("layout:board")
        expect(page.locator(".person").filter(has_text="Ela Koral")).to_have_count(1)
        check_width(390)
        print(
            "PASS combined profile, skill, document and date filters in board and list"
        )

    def compare_candidates():
        nav("compare")
        table = page.locator("#compareTable")
        expect(table.locator(".compareTechnical td")).to_have_count(3)
        expect(table).to_contain_text("Gizem Yavuz")
        expect(table).to_contain_text("2 değerlendirme")
        expect(table).to_contain_text("4,33")
        expect(table.locator("tr.compareSkill")).to_have_count(4)
        page.mouse.move(1, 1)
        capture("comparison")
        page.fill("#compareSearch", "Ece Kaya")
        choices = page.locator("#compareChoices")
        choices.locator("label").filter(has_text="Ece Kaya").click()
        expect(table.locator(".compareTechnical td")).to_have_count(4)
        expect(table.locator(".compareTechnical")).to_contain_text("Puan yok")
        expect(table).to_contain_text("Profil etiketleri")
        page.fill("#compareSearch", "")
        expect(choices.locator("input:not(:checked)").first).to_be_disabled()
        for width in (1221, 1151, 1061, 961, 820, 721, 390, 320):
            check_width(width)
        page.set_viewport_size({"width": 1440, "height": 960})
        page.click("#compareClear")
        expect(table).to_have_count(0)
        page.select_option("#compareJob", label="Frontend Geliştirici")
        expect(choices).not_to_contain_text("Ece Kaya")
        print(
            "PASS comparison of 2–4 applicants, multi-round scores, missing values and mobile layout"
        )

    def evaluate_interview():
        nav("calendar")
        page.fill("#query", "Berk Duman")
        page.locator(".meeting .evaluationAction").click()
        form = page.locator("#evaluationForm")

        def rate(key, value):
            form.locator(f'input[name="{key}"][value="{value}"]').check()

        rate("knowledge", 5)
        rate("problemSolving", 4)
        expect(page.locator("#technicalScore")).to_have_text("—")
        rate("practical", 4)
        rate("communication", 5)
        rate("skill0", 5)
        rate("skill1", 4)
        rate("skill2", 3)
        page.click('[data-clear="skill2"]')
        expect(form.locator("input[name=skill2]:checked")).to_have_count(0)
        rate("skill2", 4)
        expect(page.locator("#technicalScore")).to_have_text("4,33")
        strengths = (
            "React bileşenlerindeki gereksiz render işlemlerini ölçtü ve azalttı."
        )
        page.fill("textarea[name=strengths]", strengths)
        page.fill(
            "textarea[name=improvements]",
            "Hata senaryoları için daha fazla bileşen testi yazabilir.",
        )
        page.locator(".reviewHeading").click()
        page.mouse.move(1, 1)
        capture("evaluation", False)
        page.click("#saveEvaluation")
        expect(page.locator(".meeting .evaluationAction")).to_contain_text("4,33")
        page.locator('.meeting [data-do^="profile:"]').click()
        page.fill("#note input", "Taslak")
        page.locator("#modal .evaluationAction").click()
        expect(form.locator("[name=strengths]")).to_have_value(strengths)
        check_width(390)
        assert page.locator("#modal").evaluate("d => d.scrollWidth <= d.clientWidth")
        rate("practical", 5)
        page.click("#saveEvaluation")
        expect(page.locator("#note input")).to_have_value("Taslak")
        expect(page.locator(".evaluationSummary")).to_contain_text("4,67")
        page.locator('#modal [data-do^="compare:"]').click()
        expect(page.locator("#compareChoices input:checked")).to_have_count(1)
        page.locator("#compareChoices label").filter(has_text="Fırat Avcı").click()
        expect(page.locator("#compareTable")).to_contain_text("4,67")
        expect(page.locator("#compareTable")).to_contain_text(strengths)
        page.set_viewport_size({"width": 1440, "height": 960})
        print(
            "PASS scoring, revision, profile draft and comparison from a candidate profile"
        )

    def check_audit(trace):
        page.set_viewport_size({"width": 1440, "height": 1060})
        nav("users")
        action("go:audit")
        rows = page.locator("#auditRows .auditRow")
        expect(rows).to_have_count(25)
        expect(page.locator("#auditPrev")).to_be_disabled()
        expect(page.locator("#auditNext")).to_be_enabled()
        page.mouse.move(1, 1)
        capture("audit", False)
        page.click("#auditNext")
        expect(page.locator("#auditPage")).to_have_text("Sayfa 2")
        page.click("#auditPrev")
        expect(page.locator("#auditPage")).to_have_text("Sayfa 1")
        page.select_option("#auditCategory", "application")
        page.click("#auditApply")
        change = page.locator('[data-action="application.stage"]').filter(
            has_text="Başvuru → Mülakat"
        )
        expect(change).to_have_count(1)
        expect(page.locator("#auditRows")).not_to_contain_text(note)
        expect(page.locator("#auditRows")).not_to_contain_text(candidate_email)
        change.click()
        expect(page.locator("#auditDetails")).to_contain_text("@admin")
        selected = page.input_value("#auditTraceValue")
        assert len(selected) == 32
        page.click("#auditTraceFilter")
        expect(page.locator("#auditTrace")).to_have_value(selected)
        expect(rows).to_have_count(1)
        page.click("#auditReset")
        page.fill("#auditTrace", "invalid")
        page.click("#auditApply")
        expect(page.locator("#auditWarning")).to_contain_text("32")
        page.fill("#auditTrace", trace)
        page.select_option("#auditOutcome", "denied")
        page.click("#auditApply")
        expect(rows).to_have_count(1)
        expect(rows.first).to_contain_text("@deniz.arslan")
        for width in (1024, 768, 390, 320):
            check_width(width)
        rows.first.click()
        expect(page.locator("#auditDetails")).to_contain_text("403")
        assert page.locator("#modal").evaluate("d => d.scrollWidth <= d.clientWidth")
        action("close")
        page.click("#auditReset")
        page.select_option("#auditCategory", "mail")
        page.click("#auditApply")
        expect(page.locator('[data-action="mail.deliver"]').first).to_contain_text(
            "Sistem"
        )
        page.click("#auditBack")
        expect(page.locator(".userRow").first).to_be_visible()
        print(
            "PASS audit viewer, paging, stage changes, redaction, worker events and denied access on mobile"
        )

    def check_analytics():
        nav("analytics")
        total = page.locator('[data-metric="applications"] b')
        duration = page.locator('[data-metric="averageDays"]')
        expect(total).to_have_text("45")
        expect(page.locator('[data-metric="hireRate"] b')).to_have_text("%6,7")
        expect(duration).to_contain_text("12,3 gün")
        expect(duration).to_contain_text("Medyan 12 gün")
        rows = page.locator("#reportTable tbody tr")
        expect(rows).to_have_count(5)
        expect(rows.first).to_contain_text("Mühendislik")
        expect(rows.first.locator("[data-field=applications]")).to_have_text("19")
        page.mouse.move(1, 1)
        capture("analytics")
        page.click("#metricHelp")
        expect(page.locator(".analyticsHelp")).to_contain_text("24 saatlik")
        action("close")
        page.select_option("#trendMode", "total")
        page.locator("#trendPlot").press("End")
        expect(page.locator("#trendPlot")).to_have_attribute("aria-valuemax", "29")
        expect(page.locator("#trendTooltip")).to_contain_text("45")
        page.locator("#trendPlot").press("ArrowLeft")
        expect(page.locator("#trendPlot")).to_have_attribute("aria-valuenow", "28")
        page.select_option("#funnelMode", "step")
        hired = page.locator("[data-milestone=hired]")
        expect(hired).to_contain_text("3 / 7")
        expect(hired).to_contain_text("%42,9")
        page.click("[data-sort=hireRate]")
        expect(rows.first).to_contain_text("Kalite")
        page.click("[data-group=sources]")
        expect(rows).to_have_count(4)
        expect(rows.filter(has_text="LinkedIn")).to_have_count(1)
        page.click("[data-group=departments]")
        rows.filter(has_text="Mühendislik").get_by_role("button").click()
        expect(total).to_have_text("19")
        expect(duration).to_contain_text("9 gün")
        with page.expect_download() as result:
            page.click("#reportCsv")
        with result.value.path().open(encoding="utf-8-sig", newline="") as f:
            report = list(csv.DictReader(f, delimiter=";"))
        assert all(r["Departman filtresi"] == "Mühendislik" for r in report)
        (dept,) = [r for r in report if r["Kırılım"] == "Departman"]
        assert dept["Başvuru"] == "19" and dept["Dönüşüm (%)"] == "5,3"
        assert sum(int(r["Başvuru"]) for r in report if r["Kırılım"] == "Kaynak") == 19
        print(
            "PASS analytics KPIs, stage conversion, keyboard chart, sorting and scoped CSV download"
        )

        page.select_option("#reportDepartment", "")
        expect(total).to_have_text("45")
        for width in (1280, 1024, 861, 768, 390, 320):
            check_width(width)
            assert page.locator("#top").evaluate(
                "d => d.scrollWidth <= d.clientWidth + 1"
            )
            assert page.locator("#reportTable").evaluate(
                "d => d.scrollWidth <= d.clientWidth + 1"
            )
        page.select_option("#mobileSort", "applications:-1")
        expect(rows.first).to_contain_text("Mühendislik")
        page.click("#reportDates")
        page.click("[data-length='7']")
        page.click("#reportPeriod .primary")
        expect(page.locator("#trendPlot")).to_have_attribute("aria-valuemax", "6")
        expect(duration.locator("b")).to_have_text("—")
        page.click("#reportDates")
        page.fill("#reportFrom", "2024-03-01")
        page.fill("#reportTo", "2024-02-29")
        page.click("#reportPeriod .primary")
        expect(page.locator("#error")).to_contain_text("sonra olamaz")
        page.fill("#reportFrom", "2024-02-29")
        page.click("#reportPeriod .primary")
        expect(page.locator(".reportEmpty")).to_contain_text("başvuru bulunamadı")
        expect(page.locator("#reportCsv")).to_be_disabled()
        page.click("#reportReset")
        expect(total).to_have_text("45")
        page.set_viewport_size({"width": 1440, "height": 960})
        print(
            "PASS analytics mobile controls, date range validation, missing durations and empty results"
        )

    login("admin", os.environ["HireTrack__AdminPassword"])
    expect(page.locator(".stat")).to_have_count(4)
    workspace = page.request.get("http://127.0.0.1:5080/api/workspace").json()
    if workspace.get("mailMode") != "sandbox":
        raise RuntimeError(
            "Run only on a disposable demo with Mailpit in sandbox mode."
        )
    cookies = session_cookies()
    assert (
        cookies["hiretrack.access"]["httpOnly"]
        and cookies["hiretrack.refresh"]["httpOnly"]
    )
    # Simulate expiry without waiting for the access token lifetime to elapse.
    page.context.clear_cookies(name="hiretrack.access")
    with page.expect_response("**/api/session/refresh") as refreshed:
        page.reload()
    assert refreshed.value.status == 200
    expect(page.locator(".stat")).to_have_count(4)
    rotated = session_cookies()
    assert "hiretrack.access" in rotated
    assert (
        rotated["hiretrack.refresh"]["value"] != cookies["hiretrack.refresh"]["value"]
    )
    print("PASS personal login, HTTP-only cookies and silent refresh rotation")
    page.evaluate("document.fonts.ready")
    page.mouse.move(1, 1)
    capture("overview")
    for n in (30, 7, 14):
        page.select_option("#period", str(n))
        expect(page.locator(".point")).to_have_count(n)
    for w in (1024, 768, 320, 390):
        check_width(w)
    capture("mobile")
    page.set_viewport_size({"width": 1440, "height": 960})
    check_analytics()
    nav("people")
    expect(page.locator(".person")).to_have_count(45)
    capture("pipeline", False)
    card = page.locator('[data-stage="applied"] .person').first
    name = card.locator("strong").inner_text()
    target = page.locator('[data-stage="screening"]')
    card.drag_to(target)
    expect(target.get_by_text(name, exact=True)).to_be_visible()
    action("layout:list")
    page.fill("#query", name)
    expect(page.locator(".personLine")).to_have_count(1)
    print("PASS responsive dashboard, date filters, drag and drop and list search")
    compare_candidates()
    evaluate_interview()
    nav("users")
    hr_password = create_user("deniz.arslan", "Deniz Arslan", "HR")
    interviewer = "Elif Kaya"
    reviewer_password = create_user("elif.kaya", "Elif K.", "Interviewer")
    reviewer = page.locator(".userRow").filter(has_text="elif.kaya")
    reviewer.locator('[data-do^="user:"]').click()
    reviewer_email = "elif.kaya@example.org"
    fill(fullName=interviewer, email=reviewer_email)
    submit()
    expect(reviewer).to_contain_text(interviewer)
    expect(page.locator("#modal")).to_be_hidden()
    page.mouse.move(1, 1)
    capture("users")
    for w in (320, 390):
        check_width(w)
    page.set_viewport_size({"width": 1440, "height": 960})
    print("PASS admin account creation and editing, mobile users view")
    nav("jobs")
    action("job")
    fill(title="Platform Mühendisi", department="Altyapı", location="Ankara")
    submit()
    expect(page.locator("#modalTitle")).to_have_text("Platform Mühendisi")
    page.locator('#modal [data-do^="apply:"]').click()
    candidate_email = "ela.koral@example.org"
    fill(name="Ela Koral", email=candidate_email)
    submit()
    expect(page.locator(".identity")).to_contain_text("Ela Koral")
    page.select_option("#stage", "interview")
    page.locator('#modal [data-do^="move:"]').click()
    expect(page.locator(".identity .tag")).to_have_text("Mülakat")
    note = "C# & SQL <örnek> değerlendirmesi"
    page.fill("#note input", note)
    page.click("#note button")
    expect(page.locator(".timeline")).to_contain_text(note)
    check_document()
    page.locator('#modal [data-do^="plan:"]').click()
    expect(page.locator("#mailScheduleHint")).to_contain_text("Mailpit")
    day = (datetime.now(UTC) + timedelta(days=12)).date().isoformat()
    fill(day=day, hour="14:15", interviewer="Deneme İK", location="Ankara")
    submit()
    expect(page.locator(".compact")).to_contain_text("14:15")
    action("close")
    print("PASS posting, application, stage, notes and interview scheduling")
    check_filters()
    nav("calendar")
    page.fill("#query", "Ela Koral")
    expect(page.locator(".meeting")).to_have_count(1)
    check_width(390)
    page.locator('.meeting [data-do^="assign:"]').click()
    interviewer_option = page.locator("#edit [name=interviewerId] option").filter(
        has_text=interviewer
    )
    page.select_option(
        "#edit [name=interviewerId]", interviewer_option.get_attribute("value")
    )
    submit()
    expect(page.locator(".meeting")).to_contain_text(interviewer)

    def wait_for_delivery(count):
        sent = page.locator(".mailRow[data-status=sent]")
        deadline = monotonic() + 20
        while sent.count() < count and monotonic() < deadline:
            page.wait_for_timeout(300)
            with page.expect_response("**/api/notifications*"):
                page.click("#mailRefresh")
        expect(sent).to_have_count(count)

    page.set_viewport_size({"width": 1440, "height": 960})
    action("notifications")
    expect(page.locator("#mailMode")).to_contain_text("Mailpit")
    expect(page.locator(".mailRow")).to_have_count(7)
    wait_for_delivery(3)
    page.mouse.move(1, 1)
    capture("notifications", False)
    page.select_option("#mailStatus", "pending")
    expect(page.locator(".mailRow")).to_have_count(4)
    page.select_option("#mailKind", "reminder24")
    expect(page.locator(".mailRow")).to_have_count(2)
    page.fill("#mailSearch", reviewer_email)
    expect(page.locator(".mailRow[data-audience=interviewer]")).to_have_count(1)
    check_width(390)
    assert page.locator("#modal").evaluate("d => d.scrollWidth <= d.clientWidth")
    action("close")
    print(
        "PASS delivery log, status, recipient and reminder filters on desktop and mobile"
    )
    logout()

    login("elif.kaya", reviewer_password)
    expect(page.locator(".meeting")).to_have_count(1)
    expect(page.locator(".meeting")).to_contain_text("Ela Koral")
    expect(
        page.locator(
            '[data-do="go:users"], [data-do="go:audit"], [data-do="go:analytics"], [data-do^="notifications"], [data-do="go:compare"], [data-do^="evaluate:"], [data-do="go:jobs"], [data-do="go:people"], [data-do="plan"], [data-do^="assign:"], [data-do^="cancel:"]'
        )
    ).to_have_count(0)
    check_width(390)
    page.locator('.meeting [data-do^="profile:"]').click()
    expect(page.locator("#modal")).to_be_visible()
    expect(page.locator("#modal")).not_to_contain_text(candidate_email)
    expect(page.locator("#modal")).not_to_contain_text(note)
    expect(page.locator(".candidateSkill")).to_have_count(4)
    expect(page.locator("#cvOpen, #cvFile, #cvDelete, #editSkills")).to_have_count(0)
    expect(page.locator("#modal")).not_to_contain_text("Ela-Koral-CV.pdf")
    expect(
        page.locator(
            "#note, #stage, #modal [data-do^='plan:'], #modal [data-do^='notifications']"
        )
    ).to_have_count(0)
    action("close")
    action("account")
    action("password")
    new_password = secrets.token_hex(20)
    fill(
        currentPassword=reviewer_password,
        newPassword=new_password,
        confirmPassword=new_password,
    )
    submit()
    expect(page.locator("#access")).to_be_visible()
    login("elif.kaya", new_password)
    expect(page.locator(".meeting")).to_have_count(1)
    logout()
    print("PASS assigned interviews only, limited profile and password change")

    login("deniz.arslan", hr_password)
    expect(page.locator(".stat")).to_have_count(4)
    expect(page.locator('[data-do="go:users"], [data-do="go:audit"]')).to_have_count(0)
    marker = secrets.token_hex(16)
    denied = page.request.get(
        "http://127.0.0.1:5080/api/audit?probe=" + marker,
        headers={"X-Trace-Id": marker},
    )
    assert denied.status == 403
    denied_trace = denied.headers["x-trace-id"]
    assert denied_trace != marker and denied.json()["traceId"] == denied_trace
    nav("analytics")
    expect(page.locator('[data-metric="applications"] b')).to_have_text("46")
    nav("compare")
    expect(page.locator("#compareTable")).to_contain_text("Gizem Yavuz")
    nav("calendar")
    page.fill("#query", "Berk Duman")
    page.locator(".meeting .evaluationAction").click()
    expect(page.locator("#evaluationForm")).to_contain_text("React bileşenlerindeki")
    expect(page.locator("#saveEvaluation")).to_have_count(0)
    page.click("#evaluationBack")
    print("PASS HR can compare and read another author's review without editing it")
    page.fill("#query", "Ela Koral")
    expect(page.locator(".meeting")).to_have_count(1)
    page.once("dialog", lambda d: d.accept())
    page.locator('.meeting [data-do^="cancel:"]').click()
    expect(page.locator(".meeting .tag")).to_have_text("İptal edildi")
    page.keyboard.press("Control+k")
    page.fill("#lookup", "Ela Koral")
    page.press("#lookup", "Enter")
    expect(page.locator(".timeline")).to_contain_text("Mülakat iptal edildi")
    page.locator('#modal [data-do^="notifications:"]').click()
    expect(page.locator(".mailRow[data-status=skipped]")).to_have_count(4)
    expect(page.locator(".mailRow[data-kind=cancellation]")).to_have_count(2)
    wait_for_delivery(5)
    check_mailbox(day, candidate_email, reviewer_email)
    page.click("#mailBack")
    page.click("#cvOpen")
    expect(page.locator("#cvPage")).to_have_attribute("data-page", "1")
    check_width(390)
    assert page.locator("#modal").evaluate("d => d.scrollWidth <= d.clientWidth")
    page.click("#cvBack")
    page.once("dialog", lambda d: d.accept())
    page.click("#cvDelete")
    expect(page.locator("#cvOpen")).to_have_count(0)
    expect(page.locator("#cvFile")).to_have_count(1)
    print("PASS interviewer CV privacy and HR preview and removal on mobile")
    action("close")
    logout()
    login("elif.kaya", new_password)
    expect(page.locator(".meeting")).to_have_count(0)
    expect(page.locator("#content")).not_to_contain_text("Ela Koral")
    logout()
    assert not errors, errors
    print("PASS mobile calendar, cancellation history, quick search and sign out")
    login("admin", os.environ["HireTrack__AdminPassword"])
    check_audit(denied_trace)
    logout()
    assert not errors, errors
    check_loki(denied_trace, marker)
    browser.close()
