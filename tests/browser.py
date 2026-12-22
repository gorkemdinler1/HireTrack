"""UI regression tests. Run on a fresh HireTrack demo, never against real applicant data."""

import os
import secrets
from datetime import UTC, datetime, timedelta
from uuid import uuid4

from playwright.sync_api import expect, sync_playwright

with sync_playwright() as p:
    browser = p.chromium.launch()
    page = browser.new_page(viewport={"width": 1440, "height": 960})
    errors = []
    page.on("pageerror", lambda e: errors.append(str(e)))
    page.set_default_timeout(8000)
    page.goto("http://127.0.0.1:5080")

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

    login("admin", os.environ["HireTrack__AdminPassword"])
    expect(page.locator(".stat")).to_have_count(4)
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
    nav("users")
    hr_password = create_user("deniz.arslan", "Deniz Arslan", "HR")
    interviewer = "Elif Kaya"
    reviewer_password = create_user("elif.kaya", "Elif K.", "Interviewer")
    reviewer = page.locator(".userRow").filter(has_text="elif.kaya")
    reviewer.locator('[data-do^="user:"]').click()
    fill(fullName=interviewer)
    submit()
    expect(reviewer).to_contain_text(interviewer)
    expect(page.locator("#modal")).to_be_hidden()
    page.mouse.move(1, 1)
    expect(page.locator("#toast")).to_be_hidden()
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
    candidate_email = f"{uuid4().hex}@example.org"
    fill(name="Deneme Aday", email=candidate_email)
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
    day = (datetime.now(UTC) + timedelta(days=12)).date().isoformat()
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
    page.locator('.meeting [data-do^="assign:"]').click()
    interviewer_option = page.locator("#edit [name=interviewerId] option").filter(
        has_text=interviewer
    )
    page.select_option(
        "#edit [name=interviewerId]", interviewer_option.get_attribute("value")
    )
    submit()
    expect(page.locator(".meeting")).to_contain_text(interviewer)
    logout()

    login("elif.kaya", reviewer_password)
    expect(page.locator(".meeting")).to_have_count(1)
    expect(page.locator(".meeting")).to_contain_text("Deneme Aday")
    expect(
        page.locator(
            '[data-do="go:users"], [data-do="go:jobs"], [data-do="go:people"], [data-do="plan"], [data-do^="assign:"], [data-do^="cancel:"]'
        )
    ).to_have_count(0)
    check_width(390)
    page.locator('.meeting [data-do^="profile:"]').click()
    expect(page.locator("#modal")).to_be_visible()
    expect(page.locator("#modal")).not_to_contain_text(candidate_email)
    expect(page.locator("#modal")).not_to_contain_text(note)
    expect(page.locator("#note, #stage, #modal [data-do^='plan:']")).to_have_count(0)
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
    expect(page.locator('[data-do="go:users"]')).to_have_count(0)
    nav("calendar")
    page.fill("#query", "Deneme Aday")
    expect(page.locator(".meeting")).to_have_count(1)
    page.once("dialog", lambda d: d.accept())
    page.locator('.meeting [data-do^="cancel:"]').click()
    expect(page.locator(".meeting .tag")).to_have_text("İptal edildi")
    page.keyboard.press("Control+k")
    page.fill("#lookup", "Deneme Aday")
    page.press("#lookup", "Enter")
    expect(page.locator(".timeline")).to_contain_text("Mülakat iptal edildi")
    action("close")
    logout()
    login("elif.kaya", new_password)
    expect(page.locator(".meeting")).to_have_count(0)
    expect(page.locator("#content")).not_to_contain_text("Deneme Aday")
    logout()
    assert not errors, errors
    print("PASS mobile calendar, cancellation history, quick search and sign out")
    browser.close()
