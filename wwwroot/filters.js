"use strict";

// Filters apply to application rows. Skills and the CV are shared by the person's applications.
const candidateFilters = (() => {
  const defaults = () => ({
    sourceFilter: "",
    cvFilter: "",
    skillMode: "all",
    applyFrom: "",
    applyTo: "",
    sortPeople: "newest",
    skills: new Map(),
    expanded: false,
  });
  let state = defaults();
  function reset() {
    state = defaults();
  }

  const source = (c) => c.source || "Doğrudan";
  const byName = new Intl.Collator("tr-TR", {
    sensitivity: "base",
    numeric: true,
  });
  const orders = {
    newest: (a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt),
    oldest: (a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt),
    name: (a, b) => byName.compare(a.person.name, b.person.name),
    updated: (a, b) => Date.parse(b.updatedAt) - Date.parse(a.updatedAt),
  };
  const sorts = [
    ["newest", "En yeni başvuru"],
    ["oldest", "En eski başvuru"],
    ["name", "Ad soyad (A–Z)"],
    ["updated", "Son güncelleme"],
  ];
  function mount() {
    const sources = [...new Set(data.candidates.map(source))].sort(
      byName.compare,
    );
    const skills = new Map(state.skills);
    for (const c of data.candidates)
      for (const s of c.skills)
        if (!skills.has(fold(s))) skills.set(fold(s), s);
    const choices = [...skills.values()].sort(byName.compare);
    const selectField = (id, items) =>
      `<select id="${id}">${options(items, state[id])}</select>`;

    $("results").insertAdjacentHTML(
      "beforebegin",
      `
      <section id="advancedFilters" class="card" aria-label="Gelişmiş filtreler">
        <div class="filterFields">
          <label>Başvuru kaynağı${selectField("sourceFilter", [["", "Tüm kaynaklar"], ...sources.map((s) => [s, s])])}</label>
          <label>CV durumu${selectField("cvFilter", [
            ["", "Tümü"],
            ["yes", "CV var"],
            ["no", "CV yok"],
          ])}</label>
          <label>Başvuru başlangıcı<input type="date" id="applyFrom" value="${state.applyFrom}"></label>
          <label>Başvuru bitişi<input type="date" id="applyTo" value="${state.applyTo}"></label>
        </div>
        <p id="dateError" hidden role="alert">Bitiş tarihi başlangıç tarihinden önce olamaz.</p>
        <div class="skillTools">
          <h3>Yetenekler</h3>
          <label class="search">${icon("search", 15)}<input id="skillSearch" type="search" placeholder="Yetenek ara" aria-label="Yetenek ara"></label>
          <label>Eşleşme${selectField("skillMode", [
            ["all", "Tümü"],
            ["any", "En az biri"],
          ])}</label>
        </div>
        <div id="skillChoices" role="group" aria-label="Yetenek seçimi">
          ${choices.map((s) => `<button type="button" aria-pressed="${state.skills.has(fold(s))}">${icon("check", 14)}<span>${esc(s)}</span></button>`).join("")}
          <p id="noSkills" ${choices.length ? "hidden" : ""}>${choices.length ? "Eşleşen yetenek yok." : "Aday profillerine henüz yetenek eklenmemiş."}</p>
        </div>
      </section>
      <div class="peopleSummary">
        <span id="peopleCount" aria-live="polite"></span>
        <div id="chosenFilters"></div>
        <button id="resetPeople" type="button" class="link">Temizle</button>
        <label>${icon("arrow-down-up", 15)}<span>Sıralama</span>${selectField("sortPeople", sorts)}</label>
      </div>`,
    );

    function expand(open) {
      state.expanded = open;
      $("advancedFilters").hidden = !open;
      $("advancedToggle").setAttribute("aria-expanded", String(open));
    }
    expand(state.expanded);
    $("advancedToggle").onclick = () => {
      expand(!state.expanded);
      results();
    };
    for (const id of [
      "sourceFilter",
      "cvFilter",
      "skillMode",
      "applyFrom",
      "applyTo",
      "sortPeople",
    ]) {
      $(id).onchange = (e) => {
        state[id] = e.target.value;
        results();
      };
    }
    const buttons = $("skillChoices").querySelectorAll("button");
    $("skillSearch").oninput = (e) => {
      const term = fold(e.target.value.trim());
      let found = false;
      for (const b of buttons) {
        b.hidden = !fold(b.textContent).includes(term);
        if (!b.hidden) found = true;
      }
      $("noSkills").hidden = found;
      updateReset();
    };
    for (const b of buttons)
      b.onclick = () => {
        const key = fold(b.textContent);
        if (state.skills.has(key)) state.skills.delete(key);
        else state.skills.set(key, b.textContent);
        b.setAttribute("aria-pressed", String(state.skills.has(key)));
        results();
      };
    $("resetPeople").onclick = () => {
      const open = state.expanded;
      reset();
      state.expanded = open;
      jobFilter = stateFilter = search = "";
      render();
      $("query").focus({ preventScroll: true });
    };
  }

  function updateReset() {
    $("resetPeople").hidden = !(
      jobFilter ||
      stateFilter ||
      search ||
      !$("filterBadge").hidden ||
      state.sortPeople !== "newest" ||
      state.skillMode !== "all" ||
      $("skillSearch").value
    );
  }

  function summarize(count) {
    const { sourceFilter, cvFilter, applyFrom, applyTo, skills, expanded } =
      state;
    const labels = [
      sourceFilter,
      cvFilter === "yes" ? "CV var" : cvFilter === "no" ? "CV yok" : "",
      applyFrom && "En erken " + date(applyFrom, { dateStyle: "short" }),
      applyTo && "En geç " + date(applyTo, { dateStyle: "short" }),
      ...skills.values(),
    ].filter(Boolean);
    $("filterBadge").hidden = !labels.length;
    $("filterBadge").textContent = labels.length;
    $("peopleCount").textContent = count + " başvuru";
    updateReset();
    $("chosenFilters").innerHTML = expanded
      ? ""
      : labels.map((t) => `<span>${esc(t)}</span>`).join("");
  }

  function apply(rows, query, stage) {
    const { sourceFilter, cvFilter, applyFrom, applyTo, skills, skillMode } =
      state;
    const invalid = applyFrom && applyTo && applyFrom > applyTo;
    $("dateError").hidden = !invalid;
    const wanted = [...skills.keys()];
    const found = rows.filter((a) => {
      if (invalid || (jobFilter && a.jobId !== Number(jobFilter))) return false;
      if (stage && (stage === "active" ? !active(a) : a.stage !== stage))
        return false;
      const c = a.person;
      if (sourceFilter && source(c) !== sourceFilter) return false;
      if (cvFilter && Boolean(c.resume) !== (cvFilter === "yes")) return false;
      if (applyFrom || applyTo) {
        const day = dayKey(a.createdAt);
        if ((applyFrom && day < applyFrom) || (applyTo && day > applyTo))
          return false;
      }
      if (
        query &&
        !fold(
          [c.name, c.email, c.currentRole, a.job.title, ...c.skills].join(" "),
        ).includes(query)
      )
        return false;
      if (!wanted.length) return true;
      const tags = new Set(c.skills.map(fold));
      return skillMode === "all"
        ? wanted.every((s) => tags.has(s))
        : wanted.some((s) => tags.has(s));
    });
    summarize(found.length);
    return found.sort(orders[state.sortPeople]);
  }

  function badges(c, limit) {
    const skills = [...c.skills];
    const selected = (s) => state.skills.has(fold(s));
    // Keep matching skills visible on compact cards even when a profile has many tags.
    if (state.skills.size)
      skills.sort((a, b) => Number(selected(b)) - Number(selected(a)));
    const visible = skills.slice(0, limit);
    return `<span class="skillBadges" title="${esc(skills.join(", "))}">
      ${c.resume ? `<span class="cvBadge">${icon("file-text", 12)}CV</span>` : ""}
      ${visible.map((s) => `<span class="skillPill${selected(s) ? " matching" : ""}">${esc(s)}</span>`).join("")}
      ${skills.length > limit ? `<span class="remainingSkills">+${skills.length - limit}</span>` : ""}
    </span>`;
  }
  return { mount, apply, badges, reset };
})();
