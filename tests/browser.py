"""UI regression tests. Run on a fresh HireTrack demo, never against real applicant data."""

import os
from datetime import datetime, timedelta, timezone
from uuid import uuid4
from playwright.sync_api import sync_playwright, expect

with sync_playwright() as p:
    browser = p.chromium.launch()
    page = browser.new_page(viewport={"width": 1440, "height": 960})
    errors = []
    page.on("pageerror", lambda e: errors.append(str(e)))
    page.set_default_timeout(8000)
    page.goto("http://127.0.0.1:5080")
    page.locator("[name=password]").fill(os.environ["HireTrack__Password"])
    page.click("#access button")
    expect(page.locator(".stat")).to_have_count(4)
    page.evaluate("document.fonts.ready")
    page.mouse.move(1, 1)

    def capture(name, full=True):
        if os.getenv("HIRE_SCREENSHOTS") == "1":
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

    capture("overview")
    for n in (30, 7, 14):
        page.select_option("#period", str(n))
        expect(page.locator(".point")).to_have_count(n)
    for w in (1024, 768, 320, 390):
        check_width(w)
    capture("mobile")
    page.set_viewport_size({"width": 1440, "height": 960})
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
    nav("jobs")
    action("job")
    fill(title="Platform Mühendisi", department="Altyapı", location="Ankara")
    submit()
    expect(page.locator("#modalTitle")).to_have_text("Platform Mühendisi")
    page.locator('#modal [data-do^="apply:"]').click()
    fill(name="Deneme Aday", email=f"{uuid4().hex}@example.org")
    submit()
    expect(page.locator(".identity")).to_contain_text("Deneme Aday")
    page.select_option("#stage", "interview")
    page.locator('#modal [data-do^="move:"]').click()
    expect(page.locator(".identity .tag")).to_have_text("Mülakat")
    note = "C# & SQL <örnek> değerlendirmesi"
    page.fill("#note input", note)
    page.click("#note button")
    expect(page.locator(".timeline")).to_contain_text(note)
    page.locator('#modal [data-do^="plan:"]').click()
    day = (datetime.now(timezone.utc) + timedelta(days=12)).date().isoformat()
    fill(day=day, hour="14:15", interviewer="Deneme İK", location="Ankara")
    submit()
    expect(page.locator(".compact")).to_contain_text("14:15")
    action("close")
    print("PASS posting, application, stage, notes and interview scheduling")
    check_width(390)
    nav("calendar")
    page.fill("#query", "Deneme Aday")
    expect(page.locator(".meeting")).to_have_count(1)
    check_width(390)
    page.once("dialog", lambda d: d.accept())
    page.locator('.meeting [data-do^="cancel:"]').click()
    expect(page.locator(".meeting .tag")).to_have_text("İptal edildi")
    page.keyboard.press("Control+k")
    page.fill("#lookup", "Deneme Aday")
    page.press("#lookup", "Enter")
    expect(page.locator(".timeline")).to_contain_text("Mülakat iptal edildi")
    action("close")
    action("out")
    expect(page.locator("#access")).to_be_visible()
    assert not errors, errors
    print("PASS mobile calendar, cancellation history, quick search and sign out")
    browser.close()
