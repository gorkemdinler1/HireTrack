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
  `<label>${label}<input type="${type}" name="${key}" maxlength="${type === "email" ? 254 : 100}" ${required ? "required" : ""} ${extra}></label>`;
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
      `<fieldset id="newPerson">${field("Ad soyad", "name")}${field("E-posta", "email", true, "email")}${pair(field("Telefon (isteğe bağlı)", "phone", false, "tel"), select("Kaynak", "source", choices(["LinkedIn", "Kariyer sitesi", "Referans", "E-posta", "Diğer"])))}${field("Mevcut pozisyon (isteğe bağlı)", "currentRole", false)}</fieldset>`,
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
function profileView(id) {
  const a = byId(data.applications, id),
    c = a.person;
  const events = data.activities
    .filter((e) => e.applicationId === a.id)
    .sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt));
  const sessions = data.interviews.filter(
    (i) => i.applicationId === a.id && i.status === "scheduled",
  );
  show(
    "Başvuru detayı",
    `<div class="identity flex">${avatar(c)}${info(c.name, c.currentRole)}${tag(a.stage)}</div>
  <p class="contact">${esc([c.email, c.phone, c.source].filter(Boolean).join(" · "))}</p>
  ${button("posting:" + a.jobId, icon("briefcase-business") + esc(a.job.title) + icon("arrow-up-right", 16), "link")}
  ${active(a) ? `<div class="steps"><select id="stage" aria-label="Aşama">${options(Object.entries(stages), a.stage)}</select>${button("move:" + a.id, "Güncelle", "primary")}${button("plan:" + a.id, icon("calendar-plus", 16) + "Mülakat planla")}</div>` : ""}
  ${sessions.map((i) => `<div class="flex compact">${icon("calendar-clock", 22)}${info(date(i.startsAt) + " · " + time(i.startsAt) + " · " + i.minutes + " dk", i.interviewer + " · " + i.location)}${meetingActions(i)}</div>`).join("")}
  <form id="note" class="flex"><input name="text" aria-label="Not" placeholder="Başvuruya not ekle…" required maxlength="1500"><button>Not ekle</button></form>
  <h3>İşlem geçmişi</h3>
  <div class="timeline">${events.map((e) => `<div>${icon({ applied: "user-round-plus", stage: "arrow-right", note: "sticky-note", interview: "calendar-clock" }[e.kind], 16)}${info(e.text, date(e.createdAt, { dateStyle: "medium", timeStyle: "short" }))}</div>`).join("")}</div>`,
    true,
  );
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
        field("Görüşmeci", "interviewer"),
      ) +
      field("Görüşme yeri veya bağlantı", "location"),
    "Kaydet",
    ({ applicationId, minutes, day, hour, ...f }) =>
      save(
        "interviews",
        {
          applicationId: +applicationId,
          minutes: +minutes,
          startsAt: day + "T" + hour + ":00+03:00",
          ...f,
        },
        "Mülakat planlandı.",
        () => profileView(applicationId),
      ),
  );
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
      case "out":
        await api("session", null, "DELETE");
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
    await api("session", { password: e.target.elements.password.value });
    e.target.reset();
    await reload();
    go("home");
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
