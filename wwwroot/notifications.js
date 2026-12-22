"use strict";

const mailKinds = {
  received: "Başvuru alındı",
  invitation: "Mülakat daveti",
  reminder24: "Hatırlatma · 24 saat",
  reminder1: "Hatırlatma · 1 saat",
  cancellation: "Mülakat iptali",
};
const mailStates = {
  pending: "Bekliyor",
  sent: "Gönderildi",
  failed: "Başarısız",
  skipped: "Atlandı",
};
const mailModes = {
  sandbox: "Test ortamı · E-postalar yalnızca Mailpit’e gider.",
  smtp: "SMTP etkin · E-postalar alıcıların adreslerine gönderilir.",
  off: "E-posta gönderimi kapalı.",
};

function mailScheduleHint() {
  const text =
    data.mailMode === "off"
      ? mailModes.off
      : "Adaya ve e-posta adresi kayıtlı görüşmeciye davet gönderilir. Kalan süreye göre mülakattan 24 saat ve 1 saat önce hatırlatma yapılır." +
        (data.mailMode === "sandbox" ? " " + mailModes.sandbox : "");
  return `<p class="mailHint" id="mailScheduleHint">${icon("mail", 17)}<span>${text}</span></p>`;
}

function mailReceiptHint() {
  if (data.mailMode === "off") return "";
  const text =
    data.mailMode === "sandbox"
      ? "Test ortamında başvuru bildirimi yalnızca Mailpit’e gider."
      : "Başvurunun alındığı adaya e-posta ile bildirilir.";
  return `<p class="mailHint">${icon("mail", 17)}<span>${text}</span></p>`;
}

function canRetryMail(item, mode) {
  return item?.status === "failed" && mode !== "off" && item.mode === mode;
}

function openNotifications(id) {
  if (isInterviewer()) return;
  const app = id && byId(data.applications, id);
  const back = app && returnToProfile(app);
  const path = app ? "notifications?applicationId=" + app.id : "notifications";
  const selectFilter = (id, all, labels) =>
    `<select id="${id}" aria-label="${all}">${options([["", all], ...Object.entries(labels)], "")}</select>`;
  show(
    "E-posta bildirimleri",
    `<div id="mailLog">
      ${app ? `<div class="flex mailProfile"><button id="mailBack" type="button" class="link">${icon("chevron-left", 16)}Profile dön</button>${info(app.person.name, app.job.title)}</div>` : ""}
      <div class="flex mailToolbar">
        <p id="mailMode">${icon("info", 16)}<span></span></p>
        <button type="button" id="mailRefresh">${icon("refresh-cw", 16)}Yenile</button>
      </div>
      <div id="mailSummary"></div>
      <div class="mailFilters">
        <label class="search">${icon("search", 16)}<input id="mailSearch" type="search" aria-label="E-postalarda ara" placeholder="Aday, ilan veya alıcı ara"></label>
        ${selectFilter("mailKind", "Tüm bildirimler", mailKinds)}
        ${selectFilter("mailStatus", "Tüm durumlar", mailStates)}
      </div>
      <div class="mailCaption">
        <strong id="mailCount" role="status">Yükleniyor…</strong>
        <small>Türkiye saati</small>
      </div>
      <div id="mailRows"></div>
    </div>`,
    true,
  );
  modal.classList.add("mailDialog");
  if (back) $("mailBack").onclick = back;

  const log = $("mailLog"),
    refresh = $("mailRefresh"),
    rows = $("mailRows"),
    error = $("error"),
    count = $("mailCount"),
    search = $("mailSearch"),
    kind = $("mailKind"),
    state = $("mailStatus");
  const applications = new Map(data.applications.map((a) => [a.id, a]));
  let items = [],
    mode = data.mailMode;
  const showMode = () =>
    ($("mailMode").querySelector("span").textContent = mailModes[mode]);
  showMode();

  function draw() {
    const term = fold(search.value.trim());
    const filtered = items.filter((item) => {
      if (kind.value && item.kind !== kind.value) return false;
      if (state.value && item.status !== state.value) return false;
      const a = applications.get(item.applicationId);
      return fold(
        [item.recipient, a?.person.name, a?.job.title].join(" "),
      ).includes(term);
    });
    count.textContent =
      `${filtered.length} e-posta` +
      (items.length === 250 ? " · Son 250 kayıt" : "");
    rows.innerHTML =
      filtered
        .map((item) =>
          mailRow(item, applications.get(item.applicationId), mode),
        )
        .join("") ||
      blank(items.length ? "Eşleşen e-posta yok." : "Henüz e-posta kaydı yok.");
    rows.scrollTop = 0;
  }
  async function load(retry) {
    if (refresh.disabled) return;
    refresh.disabled = true;
    log.setAttribute("aria-busy", "true");
    error.textContent = "";
    try {
      if (retry) {
        await api("notifications/" + retry + "/retry", {}, "POST");
        if (!log.isConnected || !modal.open) return;
      }
      const response = await api(path);
      if (!log.isConnected || !modal.open) return;
      mode = response.mode;
      items = response.items.filter(
        (item) => !app || item.applicationId === app.id,
      );
      showMode();
      $("mailSummary").innerHTML = Object.entries(mailStates)
        .map(
          ([status, label]) =>
            `<div data-status="${status}"><span>${label}</span><b>${items.filter((i) => i.status === status).length}</b></div>`,
        )
        .join("");
      draw();
    } catch (err) {
      count.textContent = "Kayıtlar güncellenemedi.";
      error.textContent = err.message;
      error.scrollIntoView({ block: "nearest" });
    } finally {
      log.removeAttribute("aria-busy");
      refresh.disabled = false;
    }
  }
  refresh.onclick = () => load();
  search.oninput = kind.onchange = state.onchange = draw;
  rows.onclick = (event) => {
    const retry = event.target.closest("[data-retry]");
    if (!retry || refresh.disabled) return;
    const failed = byId(items, retry.dataset.retry);
    if (!canRetryMail(failed, mode)) return;
    if (confirm(`${failed.recipient} adresine gönderim yeniden denensin mi?`))
      load(failed.id);
  };
  load();
}

function mailRow(item, app, mode) {
  const { kind, audience, status, recipient, sentAt, dueAt, attempts, detail } =
    item;
  const [symbol, color] = {
    received: ["mail", 1],
    invitation: ["calendar-plus", 0],
    reminder24: ["bell", 2],
    reminder1: ["bell", 2],
    cancellation: ["x", 4],
  }[kind];
  const person = app
    ? app.person.name + " · " + app.job.title
    : "Başvuru #" + item.applicationId;
  const timestamp = date(sentAt || dueAt, {
    dateStyle: "medium",
    timeStyle: "short",
  });
  return `<article class="mailRow" data-kind="${esc(kind)}" data-audience="${esc(audience)}" data-status="${esc(status)}">
    <div class="flex mailType"><span class="tile c${color}">${icon(symbol, 18)}</span>${info(mailKinds[kind], person)}</div>
    ${info(recipient, audience === "candidate" ? "Aday" : "Görüşmeci")}
    ${info(timestamp, sentAt ? "Gönderim zamanı" : "Planlanan zaman")}
    <div class="mailResult">
      <span class="mailBadge">${mailStates[status]}</span>
      ${item.mode !== mode ? `<small>${item.mode === "sandbox" ? "Mailpit" : "SMTP"}</small>` : ""}
      ${attempts > 1 ? `<small>${attempts} deneme</small>` : ""}
      ${canRetryMail(item, mode) ? `<button type="button" class="link" data-retry="${item.id}">${icon("send", 14)}Tekrar dene</button>` : ""}
    </div>
    ${detail ? `<p class="mailDetail">${esc(detail)}</p>` : ""}
  </article>`;
}
