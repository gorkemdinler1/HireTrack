"use strict";
const $ = (id) => document.getElementById(id);
const esc = (s) =>
  String(s ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;")
    .replaceAll("'", "&#39;");
const icon = (name, size = 18) =>
  `<svg aria-hidden="true" width="${size}" height="${size}"><use href="/icons.svg#${name}"/></svg>`;
const button = (action, content, css = "", title = "") =>
  `<button type="button" data-do="${action}" class="${css}" ${title ? `title="${esc(title)}" aria-label="${esc(title)}"` : ""}>${content}</button>`;
const blank = (text) => `<div class="empty">${icon("inbox", 27)}${text}</div>`;
const stages = {
  applied: "Başvuru",
  screening: "Ön görüşme",
  interview: "Mülakat",
  offer: "Teklif",
  hired: "İşe alındı",
  rejected: "Reddedildi",
};
const modes = {
  scheduled: "Planlandı",
  completed: "Tamamlandı",
  cancelled: "İptal edildi",
};
const pages = {
  home: ["Genel bakış", "layout-dashboard"],
  jobs: ["İlanlar", "briefcase-business"],
  people: ["Adaylar", "users"],
  calendar: ["Mülakatlar", "calendar-days"],
  compare: ["Karşılaştır", "columns-2"],
  analytics: ["Analitik", "chart-no-axes-combined"],
  users: ["Kullanıcılar", "shield-check"],
};
const roles = {
  Admin: "Kullanıcıları ve tüm işe alım süreçlerini yönetir.",
  HR: "İlanları, başvuruları ve mülakatları yönetir.",
  Interviewer:
    "Kendisine atanan mülakatları tamamlar, puanlar ve geri bildirim yazar.",
};
const isAdmin = () => data?.user.role === "Admin";
const isInterviewer = () => data?.user.role === "Interviewer";
const availablePage = (id) =>
  isInterviewer()
    ? id === "calendar"
    : !["users", "audit"].includes(id) || isAdmin();
const active = (a) => !["hired", "rejected"].includes(a.stage);
const tag = (s) =>
  `<span class="tag ${s}">${stages[s] || modes[s] || (s === "open" ? "Açık" : "Kapalı")}</span>`;
const dayKey = (value) =>
  new Date(+new Date(value) + 10800000).toISOString().slice(0, 10);
const date = (value, opts = { day: "numeric", month: "short" }) =>
  new Date(value).toLocaleString("tr-TR", {
    timeZone: "Europe/Istanbul",
    ...opts,
  });
const time = (value) => date(value, { hour: "2-digit", minute: "2-digit" });
// Skill identity preserves accents. Free-text search also matches plain ASCII.
const skillKey = (s) => s.normalize().replace(/[İı]/g, "I").toLowerCase();
const fold = (s) =>
  s
    .toLocaleLowerCase("tr-TR")
    .replaceAll("ı", "i")
    .normalize("NFD")
    .replace(/\p{M}/gu, "");
const initials = (s) =>
  esc(
    s
      .trim()
      .split(/\s+/)
      .slice(0, 2)
      .map((x) => x[0])
      .join("")
      .toLocaleUpperCase("tr-TR"),
  );
const avatar = (c) =>
  `<span class="avatar c${c.id % 6}">${initials(c.name)}</span>`;
const info = (name, caption) =>
  `<span class="info"><strong>${esc(name)}</strong><small>${esc(caption)}</small></span>`;
const options = (items, chosen) =>
  items
    .map(
      ([id, label]) =>
        `<option value="${esc(id)}" ${String(chosen) === String(id) ? "selected" : ""}>${esc(label)}</option>`,
    )
    .join("");
const byId = (rows, id) => rows.find((r) => r.id === Number(id));
let data,
  view = "home",
  period = 14,
  jobFilter = "",
  stateFilter = "",
  search = "",
  layout = "board",
  toastTimer;
function toast(text) {
  clearTimeout(toastTimer);
  $("toast").textContent = text;
  $("toast").hidden = false;
  toastTimer = setTimeout(() => ($("toast").hidden = true), 3200);
}
let sessionVersion = 0;
function lock() {
  sessionVersion++;
  candidateFilters.reset();
  candidateComparison.reset();
  hiringAnalytics.reset();
  auditHistory.reset();
  $("modal").close();
  $("modal").replaceChildren();
  $("login").hidden = false;
  $("shell").hidden = true;
  $("content").replaceChildren();
  $("top").replaceChildren();
  $("actions").replaceChildren();
  $("access").reset();
  $("access").querySelector("[role=alert]").textContent = "";
  data = null;
  view = "home";
  jobFilter = stateFilter = search = "";
  document.title = "HireTrack · Giriş";
  $("access").elements.username.focus();
}
const sessionEvents =
  typeof BroadcastChannel === "undefined"
    ? null
    : new BroadcastChannel("hiretrack-session");
if (sessionEvents) sessionEvents.onmessage = () => lock();

function request(path, body, method) {
  return fetch("/api/" + path, {
    method,
    body:
      body instanceof FormData ? body : body ? JSON.stringify(body) : undefined,
    headers:
      body instanceof FormData
        ? { "X-HireTrack": "1" }
        : { "X-HireTrack": "1", "Content-Type": "application/json" },
  });
}
let renewal;
async function renewSession() {
  if (!renewal) {
    // A waiting tab may already have a fresh cookie by the time it owns the lock.
    const rotate = async () => {
      const check = await request("workspace", null, "GET");
      const result =
        check.status === 401
          ? await request("session/refresh", {}, "POST")
          : check;
      if (!result.ok) return false;
      const { user } = await result.json();
      return !data || user.id === data.user.id;
    };
    renewal = (
      navigator.locks
        ? navigator.locks.request("hiretrack-session", rotate)
        : rotate()
    ).finally(() => (renewal = null));
  }
  return renewal;
}
const apiBlob = (path) => api(path, null, "GET", true);
async function api(path, body, method = body ? "POST" : "GET", binary = false) {
  // Ignore late responses and never replay a write after a sign-out in another tab.
  const version = sessionVersion;
  const ensureSameSession = () => {
    if (version !== sessionVersion) throw new Error("Oturum değişti.");
  };
  let res = await request(path, body, method);
  ensureSameSession();
  if (res.status === 401 && path !== "session") {
    const renewed = await renewSession();
    ensureSameSession();
    if (renewed) res = await request(path, body, method);
  }
  const result =
    binary && res.ok ? await res.blob() : await res.json().catch(() => null);
  ensureSameSession();
  if (res.status === 401 && path !== "session") lock();
  if (!res.ok && res.status >= 500 && result?.traceId)
    throw new Error(`${result.detail} İz kimliği · ${result.traceId}`);
  if (!res.ok)
    throw new Error(
      result?.detail ||
        (res.status === 429
          ? "Çok fazla deneme. Bir dakika bekleyin."
          : res.status === 401
            ? "Lütfen tekrar giriş yapın."
            : res.status === 403
              ? "Bu işlem için yetkiniz yok."
              : "İşlem tamamlanamadı. Tekrar deneyin."),
    );
  return result;
}
async function reload() {
  const snapshot = await api("workspace");
  if (snapshot.user.role === "Admin") snapshot.users = await api("users");
  const index = (rows) => new Map(rows.map((item) => [item.id, item]));
  const candidates = index(snapshot.candidates),
    jobs = index(snapshot.jobs),
    applications = index(snapshot.applications);
  for (const a of snapshot.applications) {
    a.person = candidates.get(a.candidateId);
    a.job = jobs.get(a.jobId);
  }
  for (const i of snapshot.interviews)
    i.app = applications.get(i.applicationId);
  data = snapshot;
  $("login").hidden = true;
  $("shell").hidden = false;
  render();
}
function go(page, job = "", filter = "") {
  $("modal").close();
  view = page;
  candidateFilters.reset();
  candidateComparison.reset();
  hiringAnalytics.reset();
  auditHistory.reset();
  jobFilter = String(job);
  stateFilter = filter;
  search = "";
  if (view === "people")
    layout = filter && filter !== "active" ? "list" : "board";
  render();
  window.scrollTo(0, 0);
}
function render() {
  if (!availablePage(view)) view = isInterviewer() ? "calendar" : "home";
  const section = view === "audit" ? "users" : view;
  const title = isInterviewer()
    ? "Mülakatlarım"
    : view === "audit"
      ? "İşlem geçmişi"
      : pages[view][0];
  document.title = title + " · HireTrack";
  $("top").innerHTML =
    `<a href="/" class="brand"><img src="/mark.svg" alt=""> HireTrack</a><nav>${Object.entries(
      pages,
    )
      .filter(([id]) => availablePage(id))
      .map(([id, [label, i]]) =>
        button("go:" + id, icon(i) + label, section === id ? "current" : ""),
      )
      .join("")}</nav>
  <div class="tools">${isInterviewer() ? "" : button("find", icon("search") + "<kbd>Ctrl K</kbd>", "quick", "Ara")}
  ${button("refresh", icon("refresh-cw"), "bare", "Yenile")}
  ${button("account", initials(data.user.fullName), "team", "Hesabım · " + data.user.fullName + " · " + data.user.role)}${button("out", icon("log-out"), "bare", "Çıkış yap")}</div>`;
  $("title").textContent =
    view === "home"
      ? "İşe alım özeti"
      : view === "analytics"
        ? "İşe alım analitiği"
        : view === "compare"
          ? "Aday karşılaştırma"
          : title;
  $("sub").innerHTML =
    view === "home"
      ? icon("calendar-days", 15) + date(Date.now(), { dateStyle: "full" })
      : {
          analytics: "",
          audit:
            "Kayıtlar, denetim özelliğinin etkinleştirildiği tarihten itibaren tutulur.",
          jobs: "Pozisyonları ve başvuru dağılımlarını inceleyin.",
          people: "Her başvurunun aşamasını ve notlarını takip edin.",
          compare:
            "Aynı ilana başvuran 2–4 adayın mülakat sonuçlarını inceleyin.",
          calendar: isInterviewer()
            ? "Size atanan mülakatlar Türkiye saatiyle gösterilir."
            : "Tüm saatler Türkiye saatiyle gösterilir.",
          users: "Ekip üyelerinin rollerini ve hesap erişimlerini yönetin.",
        }[view];
  const newApp = button(
    "apply",
    icon("user-round-plus") + "Aday ekle",
    view === "people" ? "primary" : "",
  );
  const newJob = button("job", icon("plus") + "Yeni ilan", "primary");
  const plan = button(
    "plan",
    icon("calendar-plus") + "Mülakat planla",
    view === "calendar" ? "primary" : "",
  );
  $("actions").innerHTML = {
    home: newApp + newJob,
    jobs: newJob,
    people: plan + newApp,
    compare: "",
    analytics: "",
    calendar: isInterviewer()
      ? ""
      : button("notifications", icon("mail") + "E-postalar") + plan,
    audit: `<button id="auditBack" data-do="go:users">${icon("chevron-left", 16)}Kullanıcılara dön</button>`,
    users:
      button("go:audit", icon("timeline") + "İşlem geçmişi") +
      button("newUser", icon("user-round-plus") + "Kullanıcı ekle", "primary"),
  }[view];
  if (view === "home") {
    dashboard();
    return;
  }
  if (view === "audit") return auditHistory.render();
  if (view === "analytics") return hiringAnalytics.render();
  if (view === "compare") return candidateComparison.render();
  const filters = {
    jobs: { open: "Açık", closed: "Kapalı" },
    people: { active: "Aktif", ...stages },
    calendar: isInterviewer()
      ? { scheduled: modes.scheduled, completed: modes.completed }
      : modes,
    users: { active: "Aktif", inactive: "Pasif" },
  };
  const userPage = view === "users";
  const peoplePage = view === "people";
  const groups = userPage
    ? [["", "Tüm roller"], ...Object.keys(roles).map((r) => [r, r])]
    : [["", "Tüm ilanlar"], ...data.jobs.map((j) => [j.id, j.title])];
  $("content").innerHTML =
    `<div class="filters${peoplePage ? " peopleFilters" : ""}"><label class="search">${icon("search")}<input type="search" id="query" placeholder="${userPage ? "Ad veya kullanıcı adı" : view === "jobs" ? "İlan veya departman" : peoplePage ? "Aday, pozisyon veya yetenek" : "Aday veya pozisyon"} ara" aria-label="Ara" value="${esc(search)}"></label>
  ${view === "jobs" ? "" : `<select id="jobFilter" aria-label="${userPage ? "Rol" : "Pozisyon"}">${options(groups, jobFilter)}</select>`}
  <select id="stateFilter" aria-label="Durum">${options([["", view === "people" ? "Tüm aşamalar" : "Tüm durumlar"], ...Object.entries(filters[view])], stateFilter)}</select>
  ${peoplePage ? `<button type="button" id="advancedToggle" aria-controls="advancedFilters">${icon("sliders-horizontal", 16)}Filtreler<span id="filterBadge" hidden></span></button><div class="tabs">${button("layout:board", icon("columns-3"), layout === "board" ? "chosen" : "", "Pano")}${button("layout:list", icon("list"), layout === "list" ? "chosen" : "", "Liste")}</div>` : ""}</div><div id="results"></div>`;
  if (peoplePage) candidateFilters.mount();
  $("query").oninput = (e) => {
    search = e.target.value;
    results();
  };
  $("stateFilter").onchange = (e) => {
    stateFilter = e.target.value;
    results();
  };
  if ($("jobFilter"))
    $("jobFilter").onchange = (e) => {
      jobFilter = e.target.value;
      results();
    };
  results();
}
function matches(a, q) {
  return (
    (!jobFilter || a.jobId === Number(jobFilter)) &&
    fold([a.person.name, a.job.title, a.person.email].join(" ")).includes(q)
  );
}
function results() {
  const q = fold(search.trim()),
    f = stateFilter;
  if (view === "users") {
    const rows = data.users.filter(
      (u) =>
        (!jobFilter || u.role === jobFilter) &&
        (!f || u.active === (f === "active")) &&
        fold(u.fullName + " " + u.username).includes(q),
    );
    $("results").innerHTML = userTable(rows);
  } else if (view === "jobs") {
    const jobs = data.jobs.filter(
      (j) =>
        (!f || j.isOpen === (f === "open")) &&
        fold([j.title, j.location, j.department].join(" ")).includes(q),
    );
    $("results").innerHTML = jobTable(jobs);
  } else if (view === "people") {
    const rows = candidateFilters.apply(data.applications, q, f);
    $("results").innerHTML = !rows.length
      ? blank("Eşleşen başvuru yok.")
      : layout === "board"
        ? board(rows)
        : peopleList(rows);
    if (layout === "board" && rows.length) wireDrag();
  } else {
    const rows = data.interviews.filter(
      (i) =>
        (!f || i.status === f) &&
        matches(i.app, "") &&
        (matches(i.app, q) || fold(i.interviewer).includes(q)),
    );
    const upcoming = rows.filter(
      (i) => i.status === "scheduled" && Date.parse(i.startsAt) >= Date.now(),
    );
    const future = new Set(upcoming);
    const past = rows.filter((i) => !future.has(i)).reverse();
    $("results").innerHTML = rows.length
      ? agenda("Yaklaşan mülakatlar", upcoming) +
        agenda(
          isInterviewer() ? "Geçmiş mülakatlar" : "Geçmiş ve iptal edilenler",
          past,
        )
      : blank(
          isInterviewer() && !data.interviews.length
            ? "Henüz size atanmış bir mülakat yok."
            : "Bu seçimde mülakat yok.",
        );
  }
}

function dashboard() {
  const jobs = data.jobs.filter((j) => j.isOpen);
  const apps = data.applications;
  const next = data.interviews.filter(
    (i) => i.status === "scheduled" && Date.parse(i.startsAt) >= Date.now(),
  );
  const stats = [
    ["briefcase-business", "Açık ilanlar", jobs.length, "jobs::open"],
    ["users", "Aktif başvurular", apps.filter(active).length, "people::active"],
    [
      "calendar-clock",
      "Yaklaşan mülakatlar",
      next.length,
      "calendar::scheduled",
    ],
    [
      "user-round-check",
      "İşe alınanlar",
      apps.filter((a) => a.stage === "hired").length,
      "people::hired",
    ],
  ];
  const all = (page, text = "Tümünü gör") =>
    button("go:" + page, text + icon("arrow-right", 16), "link");
  $("content").innerHTML =
    `<div class="stats">${stats.map(([sym, label, n, to], i) => button("go:" + to, `<span class="tile c${i}">${icon(sym, 23)}</span><span>${label}<b>${n}</b></span>${icon("arrow-up-right", 17)}`, "card stat")).join("")}</div>
  <div class="overview">
    <section class="card graph">
      <div class="cardTitle"><h2>Başvuru hareketi</h2><select id="period" aria-label="Grafik dönemi">${options(
        [7, 14, 30].map((k) => [k, "Son " + k + " gün"]),
        period,
      )}</select></div>
      <div id="chart"></div>
    </section>
    <section class="card"><div class="cardTitle"><h2>Mülakat ajandası</h2>${all("calendar")}</div>
    <div class="upcoming">${
      next
        .slice(0, 4)
        .map((i) =>
          button(
            "profile:" + i.applicationId,
            `<span class="slot"><b>${time(i.startsAt)}</b><small>${date(i.startsAt)}</small></span>${avatar(i.app.person)}${info(i.app.person.name, i.app.job.title)}${icon("chevron-right", 16)}`,
            "session",
          ),
        )
        .join("") || blank("Planlanmış mülakat yok.")
    }</div></section>
  </div>
  <section class="card jobs"><div class="cardTitle"><h2>Açık pozisyonlar</h2>${all("jobs", "Tüm ilanlar")}</div>${jobTable(jobs.slice(0, 5), true)}</section>`;
  $("period").onchange = (e) => {
    period = Number(e.target.value);
    plot();
  };
  plot();
}

function plot() {
  const counts = new Map();
  for (const a of data.applications) {
    const day = dayKey(a.createdAt);
    counts.set(day, (counts.get(day) || 0) + 1);
  }
  const days = Array.from({ length: period }, (_, i) => {
    const d = Date.now() - (period - i - 1) * 86400000;
    return { label: date(d), count: counts.get(dayKey(d)) || 0 };
  });
  const step = Math.max(
    1,
    Math.ceil(Math.max(...days.map((x) => x.count)) / 4),
  );
  const points = days.map((d, i) => [
    (i * 700) / (days.length - 1),
    180 - (44 * d.count) / step,
  ]);
  let line = "M" + points[0].join(" ");
  for (let i = 1; i < points.length; i++) {
    const [a, b] = points[i - 1],
      [x, y] = points[i],
      s = (x - a) * 0.42;
    line += ` C${a + s} ${b} ${x - s} ${y} ${x} ${y}`;
  }
  $("chart").innerHTML =
    `<div class="legend"><b>${days.reduce((n, d) => n + d.count, 0)}</b> yeni başvuru</div>
  <div class="plot">
  ${[0, 1, 2, 3, 4].map((n) => `<i style="bottom:${(n * 44) / 1.8}%"><span>${n * step}</span></i>`).join("")}
  <svg viewBox="0 0 700 180" preserveAspectRatio="none" aria-hidden="true">
  <defs><linearGradient id="fade" x1="0" x2="0" y1="0" y2="1"><stop stop-color="#725bff" stop-opacity=".24"/><stop offset="1" stop-color="#725bff" stop-opacity=".015"/></linearGradient></defs>
  <path d="${line} L700 180 L0 180 Z" fill="url(#fade)"/><path d="${line}" fill="none" stroke="#6852ed" stroke-width="3" vector-effect="non-scaling-stroke"/></svg>
  ${days.map(({ count, label }, i) => `<button class="point" style="left:${points[i][0] / 7}%;width:${100 / (days.length - 1)}%;--py:${points[i][1] / 1.8}%" aria-label="${label}, ${count} başvuru"><span>${label} · ${count} başvuru</span></button>`).join("")}
  ${Array.from({ length: 7 }, (_, i) => {
    const k = Math.round((i * (period - 1)) / 6);
    return `<small style="left:${points[k][0] / 7}%">${days[k].label}</small>`;
  }).join("")}</div>`;
}
function department(j) {
  const [i, c] = {
    Mühendislik: ["code-xml", 0],
    Tasarım: ["pen-tool", 2],
    "Veri ve Analitik": ["chart-no-axes-combined", 1],
    "Müşteri Deneyimi": ["headphones", 3],
  }[j.department] || ["briefcase-business", 4];
  return `<span class="tile c${c}">${icon(i, 19)}</span>`;
}
function jobTable(jobs, compact = false) {
  if (!jobs.length) return blank("Bu seçimde ilan yok.");
  return `<div class="jobTable ${compact ? "" : "card"}"><div class="jobRow tableHead"><span>Pozisyon</span><span>Konum</span><span>Başvuru</span><span>Aşama dağılımı</span><span>Durum</span></div>${jobs
    .map((j) => {
      const apps = data.applications.filter((a) => a.jobId === j.id);
      const counts = Object.entries(stages).map(([s, label]) => [
        s,
        label,
        apps.filter((a) => a.stage === s).length,
      ]);
      const title = counts.map(([, l, n]) => l + ": " + n).join(" · ");
      return button(
        "posting:" + j.id,
        `<span class="flex">${department(j)}${info(j.title, j.department)}</span>${info(j.location, j.mode)}
    <span class="flex count">${icon("users", 16)}${apps.length}</span>
    <span class="bar" title="${title}" aria-label="${title}">${counts.map(([s, , n]) => (n ? `<i class="${s}" style="flex:${n}"></i>` : "")).join("")}</span>
    ${tag(j.isOpen ? "open" : "closed")}${icon("chevron-right", 17)}`,
        "jobRow",
      );
    })
    .join("")}</div>`;
}
function board(rows) {
  const columns = Object.entries(stages).filter(
    ([s]) =>
      !stateFilter ||
      (stateFilter === "active"
        ? !["hired", "rejected"].includes(s)
        : s === stateFilter),
  );
  return `<div class="board">${columns
    .map(([stage, title]) => {
      const filtered = rows.filter((a) => a.stage === stage);
      return `<section data-stage="${stage}" class="lane ${stage}"><h2>${title}<span>${filtered.length}</span></h2>${filtered.map((a) => `<button data-do="profile:${a.id}" class="person card" draggable="${active(a)}"><span class="flex">${avatar(a.person)}${info(a.person.name, a.job.title)}</span>${candidateFilters.badges(a.person, 2)}<span class="meta"><span>${esc(a.person.source || "Doğrudan")}</span>${date(a.createdAt)}</span></button>`).join("") || '<p class="none">Başvuru yok</p>'}</section>`;
    })
    .join("")}</div>`;
}
function wireDrag() {
  let dragged;
  document.querySelectorAll(".person[draggable=true]").forEach((el) => {
    el.ondragstart = (e) => {
      dragged = byId(data.applications, el.dataset.do.split(":")[1]);
      e.dataTransfer.setData("text/plain", String(dragged.id));
    };
    el.ondragend = () => {
      dragged = null;
      document
        .querySelectorAll(".target")
        .forEach((e) => e.classList.remove("target"));
    };
  });
  document.querySelectorAll(".lane").forEach((col) => {
    const to = col.dataset.stage;
    col.ondragover = (e) => {
      if (dragged && dragged.stage !== to) {
        e.preventDefault();
        col.classList.add("target");
      }
    };
    col.ondragleave = (e) => {
      if (!col.contains(e.relatedTarget)) col.classList.remove("target");
    };
    col.ondrop = (e) => {
      e.preventDefault();
      if (dragged && dragged.stage !== to) move(dragged, to, false);
    };
  });
}
function peopleList(rows) {
  return rows.length
    ? `<div class="card">${rows.map((a) => button("profile:" + a.id, `<span class="flex">${avatar(a.person)}${info(a.person.name, a.job.title)}</span><span class="source">${esc(a.person.source || "Doğrudan")}</span>${candidateFilters.badges(a.person, 3)}<small>${date(a.createdAt)}</small>${tag(a.stage)}${icon("chevron-right", 16)}`, "personLine")).join("")}</div>`
    : blank("Eşleşen başvuru yok.");
}
function agenda(label, rows) {
  return rows.length
    ? `<h2 class="section">${label}</h2><div class="card">${rows
        .map(
          (
            i,
          ) => `<div class="meeting">${button("profile:" + i.applicationId, avatar(i.app.person) + info(i.app.person.name, i.app.job.title), "flex bare")}
  ${info(date(i.startsAt, { day: "numeric", month: "long", year: "numeric" }), time(i.startsAt) + " · " + i.minutes + " dk")}
  ${info(i.interviewer, i.location)}${tag(i.status)}
  <div class="flex">${meetingActions(i)}${evaluationAction(i)}</div></div>`,
        )
        .join("")}</div>`
    : "";
}

function meetingActions(i) {
  const started = Date.parse(i.startsAt) <= Date.now();
  const scheduled = i.status === "scheduled";
  const complete =
    started && scheduled
      ? button("finish:" + i.id, icon("check"), "", "Tamamla")
      : "";
  if (isInterviewer()) {
    return (
      complete +
      (started && i.status !== "cancelled"
        ? button(
            "feedback:" + i.id,
            icon("clipboard-pen-line"),
            "",
            "Geri bildirim ekle",
          )
        : "")
    );
  }
  if (!scheduled) return "";
  const needsAssignment =
    i.interviewerId && !byId(data.interviewers, i.interviewerId);
  return (
    complete +
    button(
      "assign:" + i.id,
      icon("user-round-cog"),
      needsAssignment ? "unassigned" : "",
      needsAssignment
        ? "Görüşmeci hesabı pasif. Yeniden atayın."
        : "Görüşmeci ata",
    ) +
    button("cancel:" + i.id, icon("x"), "", "Mülakatı iptal et")
  );
}
function userTable(rows) {
  const assignments = new Map();
  for (const i of data.interviews) {
    if (i.status === "scheduled" && i.interviewerId)
      assignments.set(
        i.interviewerId,
        (assignments.get(i.interviewerId) || 0) + 1,
      );
  }
  const roleCards = Object.entries(roles)
    .map(([role, description], index) => {
      const count = data.users.filter(
        (u) => u.role === role && u.active,
      ).length;
      const symbol = ["shield-check", "briefcase-business", "calendar-clock"][
        index
      ];
      return button(
        "role:" + role,
        `<span class="flex"><span class="tile c${index}">${icon(symbol, 21)}</span><strong>${role}</strong><small>${count} aktif</small></span><span>${description}</span>`,
        "card roleCard" + (role === jobFilter ? " chosen" : ""),
      );
    })
    .join("");
  const lines = rows
    .map((u) => {
      const self = u.id === data.user.id;
      const total = assignments.get(u.id);
      return `<div class="userRow">
      <span class="flex">${avatar({ id: u.id, name: u.fullName })}${info(u.fullName, "@" + u.username)}</span>
      <span class="userRole">${esc(u.role)}</span>
      <span class="tag ${u.active ? "open" : "closed"}">${u.active ? "Aktif" : "Pasif"}</span>
      ${self ? button("account", "Hesabım", "link") : button("user:" + u.id, icon("edit", 16) + "Düzenle", "editUser")}
      ${total && (!u.active || u.role !== "Interviewer") ? `<small class="warning">${total} planlı mülakata yeni görüşmeci atayın.</small>` : ""}
    </div>`;
    })
    .join("");
  return `<div class="roleCards">${roleCards}</div>
    <section class="card users"><div class="cardTitle"><h2>Ekip üyeleri</h2><small>${rows.length} hesap</small></div>
    ${lines || blank("Bu seçimde kullanıcı yok.")}</section>`;
}
