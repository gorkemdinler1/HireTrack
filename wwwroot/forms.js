"use strict";
const modal = $("modal");
function show(title, html, wide = false) {
  modal.className = wide ? "wide" : "";
  modal.innerHTML = `<div class="cardTitle"><h2 id="modalTitle">${esc(title)}</h2>${button("close", icon("x", 20), "bare", "Kapat")}</div><div class="body">${html}<p id="error" role="alert"></p></div>`;
  if (!modal.open) modal.showModal();
  modal.scrollTop = 0;
  (
    modal.querySelector("input,textarea,select") ||
    modal.querySelector("button")
  )?.focus({ preventScroll: true });
}
const field = (label, key, required = true, type = "text", extra = "") =>
  `<label>${label}<input type="${type}" name="${key}" maxlength="${type === "email" ? 254 : type === "password" ? 128 : key === "username" ? 32 : 100}" ${required ? "required" : ""} ${extra}></label>`;
const select = (label, key, rows, id = "") =>
  `<label>${label}<select name="${key}" required>${options(rows, id)}</select></label>`;
const pair = (...parts) => '<div class="pair">' + parts.join("") + "</div>";
const choices = (list) => list.map((x) => [x, x]);
const message = (err) =>
  modal.open ? ($("error").textContent = err.message) : toast(err.message);
function form(title, body, submit, action) {
  show(
    title,
    `<form id="edit">${body}<div class="end">${button("close", "Vazgeç")}<button class="primary">${submit}</button></div></form>`,
  );
  $("edit").onsubmit = async (e) => {
    e.preventDefault();
    const b = e.submitter;
    b.disabled = true;
    try {
      await action(Object.fromEntries(new FormData(e.target)));
    } catch (err) {
      message(err);
    } finally {
      b.disabled = false;
    }
  };
}
async function save(path, body, success, then, method = "POST") {
  const r = await api(path, body, method);
  modal.close();
  await reload();
  if (then) then(r);
  toast(success);
}
function jobForm() {
  form(
    "Yeni ilan",
    field("Pozisyon adı", "title") +
      field("Departman", "department") +
      pair(
        field("Konum", "location"),
        select(
          "Çalışma biçimi",
          "mode",
          choices(["Hibrit", "Uzaktan", "Ofis"]),
        ),
      ) +
      '<label>İlan açıklaması<textarea name="description" maxlength="3000" rows="5"></textarea></label>',
    "İlanı aç",
    (f) => save("jobs", f, "İlan açıldı.", (r) => posting(r.id)),
  );
}
function posting(id) {
  const j = byId(data.jobs, id),
    apps = data.applications.filter((a) => a.jobId === j.id);
  show(
    j.title,
    `<div class="flex">${department(j)}${info(j.department, j.location + " · " + j.mode)}${tag(j.isOpen ? "open" : "closed")}</div>
  <p class="copy">${esc(j.description)}</p>
  <div class="flex buttons">${j.isOpen ? button("apply:" + j.id, icon("user-round-plus") + "Aday ekle", "primary") : ""}${button("toggle:" + j.id, j.isOpen ? "İlanı kapat" : "Yeniden aç")}</div>
  <div class="cardTitle"><h3>${apps.length} başvuru</h3>${button("go:people:" + j.id, "Panoyu aç" + icon("arrow-right", 15), "link")}</div>
  <div class="breakdown">${Object.entries(stages)
    .map(([s, l]) =>
      button(
        "go:people:" + j.id + ":" + s,
        tag(s) + "<b>" + apps.filter((a) => a.stage === s).length + "</b>",
        "bare",
      ),
    )
    .join("")}</div>`,
    true,
  );
}
function applyForm(jobId) {
  const jobs = data.jobs.filter((j) => j.isOpen);
  if (!jobs.length)
    return show(
      "Yeni başvuru",
      "Başvuru almak için önce bir ilan açın." +
        button("job", "Yeni ilan", "primary"),
    );
  const people = data.candidates.map((c) => [c.id, c.name + " · " + c.email]);
  form(
    "Aday ekle",
    select(
      "İlan",
      "jobId",
      jobs.map((j) => [j.id, j.title]),
      jobId || jobFilter,
    ) +
      select("Aday profili", "existing", [["new", "Yeni aday"], ...people]) +
      `<fieldset id="newPerson">${field("Ad soyad", "name")}${field("E-posta", "email", true, "email")}${pair(field("Telefon (isteğe bağlı)", "phone", false, "tel"), select("Kaynak", "source", choices(["LinkedIn", "Kariyer sitesi", "Referans", "E-posta", "Diğer"])))}${field("Mevcut pozisyon (isteğe bağlı)", "currentRole", false)}</fieldset>` +
      mailReceiptHint(),
    "Başvuru oluştur",
    ({ jobId, existing, ...profile }) =>
      save(
        "applications",
        {
          jobId: +jobId,
          ...(existing === "new" ? profile : { candidateId: +existing }),
        },
        "Başvuru oluşturuldu.",
        (r) => profileView(r.id),
      ),
  );
  $("edit").elements.existing.onchange = (e) => {
    $("newPerson").disabled = $("newPerson").hidden = e.target.value !== "new";
  };
}
function timeline(events) {
  const symbols = {
    applied: "user-round-plus",
    stage: "arrow-right",
    note: "sticky-note",
    interview: "calendar-clock",
    feedback: "clipboard-pen-line",
    evaluation: "target",
  };
  return `<div class="timeline">${events.map((e) => `<div>${icon(symbols[e.kind] || "info", 16)}${info(e.text, date(e.createdAt, { dateStyle: "medium", timeStyle: "short" }))}</div>`).join("")}</div>`;
}
function profileView(id) {
  const a = byId(data.applications, id),
    c = a.person;
  const events = data.activities
    .filter((e) => e.applicationId === a.id)
    .sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt));
  if (isInterviewer()) {
    const assigned = data.interviews.filter((i) => i.applicationId === a.id);
    return show(
      "Mülakat detayı",
      `
      <div class="identity flex">${avatar(c)}${info(c.name, c.currentRole)}</div>
      ${candidateSkills(c, true)}
      <h3 class="section">${esc(a.job.title)}</h3><p class="copy">${esc(a.job.description)}</p>
      ${assigned.map((i) => `<div class="compact"><div class="flex">${icon("calendar-clock")}${info(date(i.startsAt) + " · " + time(i.startsAt) + " · " + i.minutes + " dk", i.location)}</div>${tag(i.status)}${meetingActions(i)}</div>`).join("")}
      ${evaluationSummary(a)}
      <h3 class="section">Geri bildirimlerim</h3>
      ${events.length ? timeline(events) : "<p>Mülakat başladığında geri bildirim ekleyebilirsiniz.</p>"}
    `,
      true,
    );
  }
  const sessions = data.interviews.filter(
    (i) => i.applicationId === a.id && i.status === "scheduled",
  );
  show(
    "Başvuru detayı",
    `<div class="identity flex">${avatar(c)}${info(c.name, c.currentRole)}${tag(a.stage)}</div>
  <p class="contact">${esc([c.email, c.phone, c.source].filter(Boolean).join(" · "))}</p>
  ${candidateSkills(c)}
  ${resumeCard(c.resume)}
  <div class="profileLinks">
    ${button("notifications:" + a.id, icon("mail", 16) + "E-postalar", "link")}
    ${button("posting:" + a.jobId, icon("briefcase-business") + esc(a.job.title) + icon("arrow-up-right", 16), "link")}
    ${view === "compare" ? "" : button("compare:" + a.id, icon("columns-2", 16) + "Karşılaştır", "link")}
  </div>
  ${active(a) ? `<div class="steps"><select id="stage" aria-label="Aşama">${options(Object.entries(stages), a.stage)}</select>${button("move:" + a.id, "Güncelle", "primary")}${button("plan:" + a.id, icon("calendar-plus", 16) + "Mülakat planla")}</div>` : ""}
  ${sessions.map((i) => `<div class="flex compact">${icon("calendar-clock", 22)}${info(date(i.startsAt) + " · " + time(i.startsAt) + " · " + i.minutes + " dk", i.interviewer + " · " + i.location)}${meetingActions(i)}</div>`).join("")}
  ${evaluationSummary(a)}
  <form id="note" class="flex"><input name="text" aria-label="Not" placeholder="Başvuruya not ekle…" required maxlength="1500"><button>Not ekle</button></form>
  <h3>İşlem geçmişi</h3>
  ${timeline(events)}`,
    true,
  );
  bindCandidateProfile(a);
  $("note").onsubmit = async (e) => {
    e.preventDefault();
    const b = e.submitter;
    b.disabled = true;
    try {
      await save(
        "applications/" + a.id + "/notes",
        { text: e.target.elements.text.value },
        "Not eklendi.",
        () => profileView(id),
      );
    } catch (err) {
      message(err);
    } finally {
      b.disabled = false;
    }
  };
}
async function move(a, stage, reopen = true) {
  if (a.stage === stage) return;
  if (
    ["hired", "rejected"].includes(stage) &&
    !confirm(
      stages[stage] +
        " olarak işaretlensin mi? Bu işlem geri alınamaz ve bekleyen mülakatları iptal eder.",
    )
  )
    return;
  try {
    await save(
      "applications/" + a.id + "/stage",
      { stage, expectedStage: a.stage },
      "Aşama güncellendi.",
      reopen ? () => profileView(a.id) : null,
      "PUT",
    );
  } catch (err) {
    message(err);
  }
}
const interviewerChoices = () =>
  data.interviewers.map((u) => [u.id, u.fullName + " · @" + u.username]);
function schedule(id) {
  const apps = data.applications.filter(active);
  if (!apps.length)
    return show(
      "Mülakat planla",
      "Önce aktif bir başvuru oluşturun. " +
        button("apply", "Aday ekle", "primary"),
    );
  form(
    "Mülakat planla",
    select(
      "Aday ve pozisyon",
      "applicationId",
      apps.map((a) => [a.id, a.person.name + " · " + a.job.title]),
      id,
    ) +
      pair(
        field(
          "Tarih",
          "day",
          true,
          "date",
          `min="${dayKey(Date.now())}" value="${dayKey(Date.now() + 86400000)}"`,
        ),
        field("Saat (Türkiye)", "hour", true, "time", 'value="10:00"'),
      ) +
      pair(
        select(
          "Süre",
          "minutes",
          [15, 30, 45, 60, 90, 120, 180].map((n) => [n, n + " dakika"]),
          45,
        ),
        select("Görüşmeci hesabı", "interviewerId", [
          ["external", "Harici görüşmeci"],
          ...interviewerChoices(),
        ]),
      ) +
      field("Harici görüşmecinin adı", "interviewer") +
      field("Görüşme yeri veya bağlantı", "location") +
      mailScheduleHint(),
    "Kaydet",
    ({
      applicationId,
      minutes,
      day,
      hour,
      interviewerId,
      interviewer,
      location,
    }) =>
      save(
        "interviews",
        {
          applicationId: +applicationId,
          minutes: +minutes,
          startsAt: day + "T" + hour + ":00+03:00",
          location,
          ...(interviewerId === "external"
            ? { interviewer }
            : { interviewerId: +interviewerId }),
        },
        "Mülakat planlandı.",
        () => profileView(applicationId),
      ),
  );
  const inputs = $("edit").elements;
  inputs.interviewerId.onchange = () => {
    inputs.interviewer.disabled = inputs.interviewer.parentElement.hidden =
      inputs.interviewerId.value !== "external";
  };
}
function assign(id) {
  const i = byId(data.interviews, id);
  const choices = interviewerChoices().filter(
    ([uid]) => uid !== i.interviewerId,
  );
  if (!choices.length)
    return show(
      "Görüşmeci ata",
      `<p>Atanabilecek başka bir aktif görüşmeci bulunmuyor. Bir yönetici Interviewer rolünde hesap açabilir.</p>` +
        (isAdmin() ? button("go:users", "Kullanıcıları yönet", "link") : ""),
    );
  const inProfile = modal.open;
  form(
    "Görüşmeci ata",
    `<p>${esc(i.app.person.name)} · ${date(i.startsAt)} · ${time(i.startsAt)}</p>` +
      select("Görüşmeci hesabı", "interviewerId", [
        ["", "Hesap seçin"],
        ...choices,
      ]) +
      "<p>Seçilen kişi bu mülakatı ve adayın sınırlı profilini görebilecek.</p>",
    "Ata",
    ({ interviewerId }) =>
      save(
        "interviews/" + id + "/assignment",
        { interviewerId: +interviewerId },
        "Görüşmeci atandı.",
        inProfile ? () => profileView(i.applicationId) : null,
        "PUT",
      ),
  );
}
function feedback(id) {
  const i = byId(data.interviews, id);
  form(
    "Geri bildirim ekle",
    `<p>${esc(i.app.person.name)} · ${date(i.startsAt)} · ${time(i.startsAt)}</p>
     <label>Değerlendirmeniz<textarea name="text" rows="5" required maxlength="1500"></textarea></label>
     <p>Geri bildiriminizi işe alım ekibi ve yöneticiler görebilir.</p>`,
    "Kaydet",
    (f) =>
      save("interviews/" + id + "/feedback", f, "Geri bildirim eklendi.", () =>
        profileView(i.applicationId),
      ),
  );
}
function account() {
  const u = data.user;
  show(
    "Hesabım",
    `<div class="flex identity">${avatar({ id: u.id, name: u.fullName })}${info(u.fullName, "@" + u.username)}</div>
    <h3 class="section">${esc(u.role)}</h3><p>${roles[u.role]}</p>
    <div class="end">${button("password", icon("lock-keyhole") + "Parolamı değiştir", "primary")}</div>`,
  );
}
const newPassword = (label, name, required = true) =>
  field(
    label,
    name,
    required,
    "password",
    'minlength="12" autocomplete="new-password"',
  );
function passwordForm() {
  form(
    "Parolamı değiştir",
    field(
      "Mevcut parola",
      "currentPassword",
      true,
      "password",
      'autocomplete="current-password"',
    ) +
      newPassword("Yeni parola (en az 12 karakter)", "newPassword") +
      newPassword("Yeni parola tekrar", "confirmPassword") +
      "<p>Değişiklikten sonra tüm cihazlarda tekrar giriş yapmanız gerekir.</p>",
    "Parolayı değiştir",
    async ({ currentPassword, newPassword, confirmPassword }) => {
      if (newPassword !== confirmPassword)
        throw new Error("Yeni parolalar eşleşmiyor.");
      await api("session/password", { currentPassword, newPassword }, "PUT");
      sessionEvents?.postMessage("logout");
      lock();
      toast("Parolanız değiştirildi. Tekrar giriş yapın.");
    },
  );
}
function userForm(id) {
  const u = byId(data.users, id);
  const fields =
    field(
      "Ad soyad",
      "fullName",
      true,
      "text",
      `minlength="2" value="${esc(u?.fullName)}"`,
    ) +
    (u
      ? `<p>Kullanıcı adı · @${esc(u.username)}</p>`
      : field(
          "Kullanıcı adı",
          "username",
          true,
          "text",
          'autocomplete="off" pattern="[a-zA-Z0-9._\\-]{3,32}" title="3–32 karakter. İngilizce harf, rakam, nokta, alt çizgi ve kısa çizgi kullanın."',
        )) +
    select("Rol", "role", choices(["Interviewer", "HR", "Admin"]), u?.role) +
    '<p id="hint"></p>' +
    field(
      "Davet e-postası (isteğe bağlı)",
      "email",
      false,
      "email",
      `value="${esc(u?.email)}" autocomplete="off" placeholder="ornek@sirket.com" pattern=".+@.+[.].+"`,
    ) +
    (u
      ? select(
          "Hesap durumu",
          "active",
          [
            ["true", "Aktif"],
            ["false", "Pasif"],
          ],
          u.active,
        )
      : "") +
    newPassword(
      u
        ? "Yeni parola (değişmeyecekse boş bırakın)"
        : "İlk parola (en az 12 karakter)",
      "password",
      !u,
    ) +
    (u ? "<p>Kaydettiğinizde kullanıcının açık oturumları kapatılır.</p>" : "");
  form(
    u ? "Kullanıcıyı düzenle" : "Kullanıcı ekle",
    fields,
    u ? "Kaydet" : "Kullanıcı oluştur",
    ({ active, password, email, ...profile }) => {
      profile.email = email?.trim() || null;
      if (u) profile.active = active === "true";
      if (password) profile.password = password;
      return save(
        u ? "users/" + id : "users",
        profile,
        u ? "Kullanıcı güncellendi." : "Kullanıcı oluşturuldu.",
        null,
        u ? "PUT" : "POST",
      );
    },
  );
  const { role, email } = $("edit").elements;
  role.onchange = () => {
    $("hint").textContent = roles[role.value];
    email.disabled = email.parentElement.hidden = role.value !== "Interviewer";
  };
  role.onchange();
}
function find() {
  show(
    "Hızlı arama",
    '<label class="search">' +
      icon("search") +
      '<input type="search" id="lookup" aria-label="Hızlı arama" placeholder="Aday, e-posta veya ilan ara"></label><div id="hits"></div>',
  );
  const input = $("lookup");
  input.oninput = () => {
    const q = fold(input.value.trim());
    const jobs = data.jobs.filter((j) => fold(j.title).includes(q)).slice(0, 5);
    const list = data.applications
      .filter((a) => fold(a.person.name + " " + a.person.email).includes(q))
      .slice(0, 8);
    $("hits").innerHTML =
      jobs
        .map((j) =>
          button(
            "posting:" + j.id,
            department(j) + info(j.title, j.department),
            "session",
          ),
        )
        .join("") +
        list
          .map((a) =>
            button(
              "profile:" + a.id,
              avatar(a.person) + info(a.person.name, a.job.title),
              "session",
            ),
          )
          .join("") || blank("Sonuç yok.");
  };
  input.oninput();
  input.onkeydown = (e) => {
    if (e.key === "Enter") $("hits").querySelector("button")?.click();
  };
}
document.addEventListener("keydown", (e) => {
  if (
    data &&
    !isInterviewer() &&
    !modal.open &&
    (e.ctrlKey || e.metaKey) &&
    e.key.toLowerCase() === "k"
  ) {
    e.preventDefault();
    find();
  }
});
document.addEventListener("click", async (e) => {
  const el = e.target.closest("[data-do]");
  if (!el) return;
  const [action, id, job, filter] = el.dataset.do.split(":");
  el.disabled = true;
  try {
    switch (action) {
      case "go":
        go(id, job, filter);
        break;
      case "account":
        account();
        break;
      case "password":
        passwordForm();
        break;
      case "user":
      case "newUser":
        userForm(id);
        break;
      case "role":
        jobFilter = jobFilter === id ? "" : id;
        $("jobFilter").value = jobFilter;
        results();
        break;
      case "assign":
        assign(id);
        break;
      case "notifications":
        openNotifications(id);
        break;
      case "evaluate":
        openEvaluation(Number(id));
        break;
      case "compare": {
        const a = byId(data.applications, id);
        candidateComparison.start(a.jobId, a.id);
        break;
      }
      case "feedback":
        feedback(id);
        break;
      case "out":
        await api("session", null, "DELETE");
        sessionEvents?.postMessage("logout");
        lock();
        break;
      case "refresh":
        await reload();
        toast("Veriler güncellendi.");
        break;
      case "find":
        find();
        break;
      case "close":
        modal.close();
        break;
      case "layout":
        layout = id;
        render();
        break;
      case "job":
        jobForm();
        break;
      case "posting":
        posting(id);
        break;
      case "apply":
        applyForm(id);
        break;
      case "profile":
        profileView(id);
        break;
      case "move":
        await move(byId(data.applications, id), $("stage").value);
        break;
      case "plan":
        schedule(id);
        break;
      case "toggle": {
        const open = byId(data.jobs, id).isOpen;
        if (
          !open ||
          confirm(
            "İlan yeni başvurulara kapatılsın mı? Mevcut başvurular korunur.",
          )
        )
          await save(
            "jobs/" + id + "/status",
            { isOpen: !open },
            open ? "İlan kapatıldı." : "İlan açıldı.",
            null,
            "PUT",
          );
        break;
      }
      case "finish":
      case "cancel": {
        const cancel = action === "cancel";
        if (
          confirm(
            cancel
              ? "Mülakat iptal edilsin mi?"
              : "Mülakat tamamlandı olarak işaretlensin mi?",
          )
        )
          await save(
            "interviews/" + id + "/status",
            { status: cancel ? "cancelled" : "completed" },
            "Mülakat güncellendi.",
            modal.open
              ? () => profileView(byId(data.interviews, id).applicationId)
              : null,
            "PUT",
          );
        break;
      }
    }
  } catch (err) {
    message(err);
  } finally {
    el.disabled = false;
  }
});
$("access").onsubmit = async (e) => {
  e.preventDefault();
  const b = e.submitter;
  b.disabled = true;
  const err = e.target.querySelector("[role=alert]");
  err.textContent = "";
  try {
    await api("session", Object.fromEntries(new FormData(e.target)));
    sessionEvents?.postMessage("login");
    e.target.reset();
    await reload();
    go(isInterviewer() ? "calendar" : "home");
  } catch (ex) {
    err.textContent = ex.message;
  } finally {
    b.disabled = false;
  }
};
reload().catch((err) => {
  if ($("login").hidden) {
    lock();
    $("access").querySelector("[role=alert]").textContent = err.message;
  }
});
