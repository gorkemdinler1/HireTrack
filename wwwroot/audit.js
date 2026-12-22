"use strict";

// Filters stay in memory and are discarded on navigation or sign-out.
const auditHistory = (() => {
  const categories = {
    session: ["Oturum", "lock-keyhole", 0],
    account: ["Kullanıcı", "shield-check", 1],
    job: ["İlan", "briefcase-business", 2],
    application: ["Başvuru", "file-text", 0],
    interview: ["Mülakat", "calendar-days", 3],
    candidate: ["Aday", "contact", 5],
    mail: ["E-posta", "mail", 1],
    report: ["Rapor", "chart-no-axes-combined", 4],
  };
  const outcomes = {
    success: "Başarılı",
    denied: "Engellendi",
    failed: "Başarısız",
  };
  let version = 0,
    filters = {};
  function reset() {
    version++;
    filters = {};
  }

  function render() {
    if (!isAdmin()) return;
    const users = data.users.map((u) => [u.id, "@" + u.username]);
    const sections = Object.entries(categories).map(([key, [name]]) => [
      key,
      name,
    ]);
    $("content").innerHTML =
      `<form id="auditFilters" class="card" autocomplete="off" aria-label="İşlem filtreleri">
      <label>İşlem türü<select id="auditCategory" name="category">${options([["", "Tüm işlemler"], ...sections], filters.category)}</select></label>
      <label>Kullanıcı<select id="auditActor" name="actorId">${options([["", "Tüm kullanıcılar"], ...users], filters.actorId)}</select></label>
      <label>Sonuç<select id="auditOutcome" name="outcome">${options([["", "Tüm sonuçlar"], ...Object.entries(outcomes)], filters.outcome)}</select></label>
      <label>Başlangıç<input type="date" name="from" id="auditFrom" value="${esc(filters.from)}"></label>
      <label>Bitiş<input type="date" name="to" id="auditTo" value="${esc(filters.to)}"></label>
      <label>İz kimliği<input type="search" name="traceId" id="auditTrace" spellcheck="false" placeholder="32 karakter" value="${esc(filters.traceId)}"></label>
      <div class="auditButtons">
        <button type="button" id="auditReset" aria-label="Filtreleri temizle" title="Filtreleri temizle">${icon("rotate-ccw", 16)}</button>
        <button type="submit" id="auditApply" class="primary">${icon("list-filter", 16)}Filtrele</button>
      </div>
      <p hidden id="auditWarning" role="alert"></p>
    </form>
    <section class="card" id="auditResults" aria-label="Denetim kayıtları">
      <div class="cardTitle">
        <h2>Denetim kayıtları</h2>
        <small role="status" id="auditStatus"></small>
      </div>
      <div class="auditColumns" aria-hidden="true"><span>İşlem</span><span>İşlemi yapan</span><span>Hedef ve değişiklik</span><span>Sonuç</span><span>Türkiye saati</span></div>
      <div id="auditRows"></div>
      <div id="auditPager">
        <button id="auditPrev" type="button">${icon("chevron-left", 16)}Önceki</button>
        <span id="auditPage"></span>
        <button id="auditNext" type="button">Sonraki${icon("chevron-right", 16)}</button>
      </div>
    </section>`;

    const form = $("auditFilters"),
      warning = $("auditWarning");
    const rows = $("auditRows"),
      prev = $("auditPrev"),
      next = $("auditNext");
    const status = $("auditStatus");
    let pages = [null],
      nextBefore;
    const warn = (text) => {
      warning.textContent = text;
      warning.hidden = !text;
    };

    async function load(cursors) {
      const request = ++version;
      const params = new URLSearchParams({ ...filters, limit: 25 });
      if (cursors.at(-1) != null) params.set("before", cursors.at(-1));
      warn("");
      rows.setAttribute("aria-busy", "true");
      rows.replaceChildren();
      prev.disabled = next.disabled = true;
      $("auditPage").textContent = "";
      status.textContent = "Kayıtlar yükleniyor…";
      try {
        const result = await api("audit?" + params);
        if (request !== version || !rows.isConnected || !isAdmin()) return;
        const { items } = result;
        pages = cursors;
        nextBefore = result.nextBefore;
        status.textContent = items.length + " kayıt · En yeni önce";
        rows.innerHTML =
          items.map(row).join("") || blank("Bu seçimde işlem bulunamadı.");
        rows.onclick = (event) => {
          const selected = event.target.closest("[data-details]");
          if (selected) details(items[Number(selected.dataset.details)]);
        };
        $("auditPage").textContent = "Sayfa " + pages.length;
        prev.disabled = pages.length === 1;
        next.disabled = nextBefore == null;
      } catch (error) {
        if (request !== version || !rows.isConnected) return;
        status.textContent = "Kayıtlar yüklenemedi.";
        warn(error.message);
        rows.innerHTML =
          '<button type="button" id="auditRetry">Tekrar dene</button>';
        $("auditRetry").onclick = () => load(cursors);
      } finally {
        if (request === version) rows.removeAttribute("aria-busy");
      }
    }
    form.onsubmit = (e) => {
      e.preventDefault();
      const input = Object.fromEntries(
        [...new FormData(form)].filter(([, value]) => value.trim()),
      );
      if (input.traceId) {
        input.traceId = input.traceId.trim().toLowerCase();
        if (!/^[0-9a-f]{32}$/.test(input.traceId)) {
          warn(
            "İz kimliği 32 karakter olmalıdır. Yalnızca 0–9 ve a–f kullanın.",
          );
          $("auditTrace").focus();
          return;
        }
      }
      if (input.from && input.to && input.from > input.to) {
        warn("Başlangıç tarihi bitişten sonra olamaz.");
        $("auditFrom").focus();
        return;
      }
      filters = input;
      load([null]);
    };
    $("auditReset").onclick = () => {
      reset();
      render();
    };
    prev.onclick = () => {
      load(pages.slice(0, -1));
      $("auditResults").scrollIntoView();
    };
    next.onclick = () => {
      load([...pages, nextBefore]);
      $("auditResults").scrollIntoView();
    };
    load([null]);
  }

  function actor(item) {
    if (item.role === "System") return ["Sistem", "Arka plan görevi"];
    return [
      item.actorName
        ? "@" + item.actorName
        : item.actorId
          ? "Kullanıcı #" + item.actorId
          : "Anonim",
      item.role || "Oturum yok",
    ];
  }

  function target(item) {
    return (
      (item.targetType || "—") +
      (item.targetId != null ? " #" + item.targetId : "")
    );
  }

  function badge(item) {
    return `<span class="tag auditBadge" data-result="${esc(item.outcome)}">${esc(outcomes[item.outcome])}</span>`;
  }

  function row(item, index) {
    const [category, symbol, color] = categories[item.category] || [
      "Diğer",
      "timeline",
      0,
    ];
    const stamp = date(item.occurredAt, {
      day: "numeric",
      month: "short",
      year: "numeric",
    });
    const clock = date(item.occurredAt, { timeStyle: "medium" });
    return `<button type="button" class="auditRow" data-details="${index}" data-action="${esc(item.action)}" data-outcome="${esc(item.outcome)}" aria-haspopup="dialog">
      <span class="flex auditAction"><span class="tile c${color}">${icon(symbol, 18)}</span>${info(item.label, category)}</span>
      <span class="auditActor">${info(...actor(item))}</span>
      <span class="auditTarget">${info(target(item), item.summary)}</span>
      ${badge(item)}
      <time datetime="${esc(item.occurredAt)}">${info(stamp, clock)}</time>
      ${icon("chevron-right", 16)}
    </button>`;
  }

  function details(item) {
    const [name, role] = actor(item);
    const field = (key, value) =>
      `<div><dt>${key}</dt><dd>${esc(value)}</dd></div>`;
    show(
      "İşlem ayrıntıları",
      `<div id="auditDetails">
      <div class="flex">${info(item.label, item.action)}${badge(item)}</div>
      <dl>
        ${field("Kayıt", "#" + item.id)}
        ${field("Türkiye saati", date(item.occurredAt, { dateStyle: "medium", timeStyle: "medium" }))}
        ${field("İşlemi yapan", name + " · " + role)}
        ${field("Hedef", target(item))}
        ${item.summary ? field("Açıklama", item.summary) : ""}
        ${item.statusCode != null ? field("HTTP kodu", item.statusCode) : ""}
      </dl>
      <label>İz kimliği<input id="auditTraceValue" readonly value="${esc(item.traceId)}"></label>
      <div class="auditButtons">
        <button type="button" id="auditCopy">${icon("copy", 16)}Kopyala</button>
        <button type="button" id="auditTraceFilter" class="primary">${icon("list-filter", 16)}Aynı izdeki işlemler</button>
      </div>
      <p id="auditCopyStatus" role="status"></p>
    </div>`,
    );
    const value = $("auditTraceValue"),
      copyStatus = $("auditCopyStatus");
    value.onclick = () => value.select();
    $("auditCopy").onclick = async () => {
      value.select();
      try {
        await navigator.clipboard.writeText(value.value);
        copyStatus.textContent = "İz kimliği kopyalandı.";
      } catch {
        copyStatus.textContent =
          "İz kimliği seçildi. Cihazınızın kopyalama komutunu kullanın.";
      }
    };
    $("auditTraceFilter").onclick = () => {
      modal.close();
      filters = { traceId: item.traceId };
      render();
      window.scrollTo(0, 0);
    };
  }

  return { render, reset };
})();
