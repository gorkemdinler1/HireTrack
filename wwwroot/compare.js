"use strict";

// Local selections contain application IDs, never candidate IDs. One person can
// have different interviews and results for two separate openings.
const candidateComparison = (() => {
  const limit = 4;
  const number = new Intl.NumberFormat("tr-TR", {
    minimumFractionDigits: 1,
    maximumFractionDigits: 2,
  });
  let jobId,
    selected,
    revision = 0;

  function reset() {
    jobId = null;
    selected = [];
    revision++;
  }
  reset();

  function start(job, application) {
    go("compare", String(job || ""), String(application || ""));
  }

  // Pick a populated opening on first visit. Never select or sort by score.
  function initialJob(graded) {
    const counts = new Map(
      data.jobs.map((j) => [j.id, { job: j.id, total: 0, evaluated: 0 }]),
    );
    for (const a of data.applications) {
      const count = counts.get(a.jobId);
      count.total++;
      if (graded.has(a.id)) count.evaluated++;
    }
    return [...counts.values()].sort(
      (a, b) => b.evaluated - a.evaluated || b.total - a.total,
    )[0].job;
  }

  function render() {
    revision++;
    const host = $("content");
    if (!data.jobs.length) {
      host.innerHTML = blank("Karşılaştırma için önce bir ilan açın.");
      return;
    }
    const interviewApps = new Map(
      data.interviews.map((i) => [i.id, i.applicationId]),
    );
    const graded = new Set(
      data.evaluations.map((e) => interviewApps.get(e.interviewId)),
    );
    const first = !byId(data.jobs, jobId);
    if (first) jobId = byId(data.jobs, jobFilter)?.id ?? initialJob(graded);
    const rows = data.applications.filter((a) => a.jobId === jobId);
    const direct = first && byId(rows, stateFilter);
    if (direct) selected = [direct.id];
    else if (first)
      selected = rows
        .filter((a) => graded.has(a.id))
        .map((a) => a.id)
        .sort((a, b) => a - b)
        .slice(0, 3);
    else selected = selected.filter((id) => byId(rows, id));

    rows.sort(
      (a, b) =>
        Number(graded.has(b.id)) - Number(graded.has(a.id)) ||
        a.person.name.localeCompare(b.person.name, "tr"),
    );

    host.innerHTML = `<div id="comparison">
      <aside class="card compareSidebar">
        <label>İlan<select id="compareJob">${options(
          data.jobs.map((j) => [j.id, j.title + (j.isOpen ? "" : " (Kapalı)")]),
          jobId,
        )}</select></label>
        <details id="comparePicker" ${selected.length < 2 || !matchMedia("(max-width: 960px)").matches ? "open" : ""}>
          <summary>Aday seçimi <span id="compareCount"></span>${icon("chevron-right", 16)}</summary>
          <label class="search">${icon("search", 16)}<input id="compareSearch" type="search" placeholder="Aday veya yetenek ara" aria-label="Aday veya yetenek ara"></label>
          <div id="compareChoices">${rows
            .map(
              (a) => `<label>
            ${avatar(a.person)}${info(a.person.name, graded.has(a.id) ? "Değerlendirildi" : "Puan yok")}
            <input type="checkbox" value="${a.id}" ${selected.includes(a.id) ? "checked" : ""}>
          </label>`,
            )
            .join("")}
          <p id="compareNone" ${rows.length ? "hidden" : ""}>${rows.length ? "Eşleşen aday yok." : "Bu ilana henüz başvuru yok."}</p></div>
          <div class="compareFooter"><small id="compareHint"></small><button type="button" class="link" id="compareClear">Temizle</button></div>
        </details>
      </aside>
      <section id="compareResults" aria-label="Aday karşılaştırması" aria-live="polite"></section>
    </div>`;
    $("compareJob").onchange = (e) => {
      jobId = null;
      jobFilter = e.target.value;
      stateFilter = "";
      render();
      $("compareJob").focus();
    };
    const choices = [...$("compareChoices").querySelectorAll("label")];
    const rendered = $("compareResults");
    function update() {
      $("compareCount").textContent = selected.length + " / " + limit;
      $("compareHint").textContent =
        selected.length === limit
          ? "Seçim sınırına ulaştınız."
          : "2–4 aday seçin.";
      $("compareClear").hidden = !selected.length;
      for (const label of choices) {
        const input = label.querySelector("input");
        input.disabled = !input.checked && selected.length === limit;
      }
      compare(
        rendered,
        selected.map((id) => byId(rows, id)),
      );
    }
    const search = $("compareSearch");
    search.oninput = () => {
      const term = fold(search.value.trim());
      choices.forEach((label, i) => {
        const c = rows[i].person;
        label.hidden = !fold([c.name, ...c.skills].join(" ")).includes(term);
      });
      $("compareNone").hidden = choices.some((label) => !label.hidden);
    };
    $("compareChoices").onchange = (e) => {
      const id = Number(e.target.value);
      if (e.target.checked) selected.push(id);
      else selected = selected.filter((s) => s !== id);
      update();
    };
    $("compareClear").onclick = () => {
      selected = [];
      for (const label of choices) label.querySelector("input").checked = false;
      search.value = "";
      search.oninput();
      search.focus();
      update();
    };
    update();
  }

  async function compare(container, apps) {
    const current = ++revision;
    if (apps.length < 2) {
      container.innerHTML = `<div class="card compareEmpty"><span class="tile c0">${icon("columns-2", 24)}</span>
        <h2>${apps.length ? "Bir aday daha seçin" : "Adayları yan yana inceleyin"}</h2>
        <p>${apps.length ? esc(apps[0].person.name) + " seçildi." : "Aynı ilana başvuran en az iki aday seçin."}</p></div>`;
      return;
    }
    container.innerHTML =
      '<p class="card compareEmpty">Puanlar yükleniyor…</p>';
    try {
      const response = await api(
        "comparisons?ids=" + apps.map((a) => a.id).join(","),
      );
      if (revision !== current || !container.isConnected) return;
      container.innerHTML = matrix(apps, response.applications);
    } catch (error) {
      if (revision !== current || !container.isConnected) return;
      container.innerHTML = `<div class="card compareEmpty"><p role="alert">${esc(error.message)}</p>
        <button type="button">Yeniden dene</button></div>`;
      container.querySelector("button").onclick = () =>
        compare(container, apps);
    }
  }

  function matrix(apps, results) {
    const skills = new Map();
    for (const row of results)
      for (const s of row.skillScores) {
        const key = skillKey(s.skill);
        if (!skills.has(key)) skills.set(key, s.skill);
      }
    const missing =
      '<span class="compareMissing" aria-label="Puan yok">—</span>';
    const bar = (value, count) =>
      value == null
        ? missing
        : `<div class="compareBar" title="${count} değerlendirme"><span aria-hidden="true"><i style="width:${value * 20}%"></i></span><b>${number.format(value)}</b></div>`;
    const row = (name, cell, css = "") =>
      `<tr class="${css}"><th scope="row">${name}</th>${results.map((r, i) => `<td>${cell(r, apps[i].person)}</td>`).join("")}</tr>`;
    const section = (symbol, text) =>
      `<tr class="compareSection"><th colspan="${apps.length + 1}"><span class="flex">${icon(symbol, 16)}${text}</span></th></tr>`;
    return `<div class="card compareGrid">
      <table id="compareTable" aria-label="Adayların mülakat puanları" style="--people:${apps.length}">
        <thead><tr><th scope="col"><h2>Değerlendirmeler</h2><small>5 üzerinden ortalama</small></th>
          ${apps.map((a) => `<th scope="col">${button("profile:" + a.id, avatar(a.person) + `<span class="compareName">${esc(a.person.name)}</span>` + icon("arrow-up-right", 14), "bare", a.person.name + " · Başvuru detayı")}${tag(a.stage)}</th>`).join("")}
        </tr></thead>
        <tbody>
          ${
            results.some((r) => !r.count)
              ? row("Mevcut pozisyon", (_, c) => esc(c.currentRole) || "—") +
                row(
                  "Profil etiketleri",
                  (_, c) => c.skills.map(esc).join(", ") || "—",
                )
              : ""
          }
          ${row(
            "Teknik puan",
            (r) =>
              r.count
                ? `<div class="compareSummary"><span style="--score:${r.technical * 20}%"></span><div><b>${number.format(r.technical)}</b> / 5<small>${r.count} değerlendirme</small></div></div>`
                : "<small>Puan yok</small>",
            "compareTechnical",
          )}
          ${Object.entries(scoreLabels)
            .map(([key, label]) => row(label, (r) => bar(r[key], r.count)))
            .join("")}
          ${skills.size ? section("tags", "Yetenek puanları") : ""}
          ${[...skills]
            .map(([key, skill]) =>
              row(
                esc(skill),
                (r) => {
                  const rating = r.skillScores.find(
                    (s) => skillKey(s.skill) === key,
                  );
                  return bar(rating?.score, rating?.count);
                },
                "compareSkill",
              ),
            )
            .join("")}
          ${
            results.some((r) => r.latest)
              ? section("clipboard-pen-line", "Son değerlendirme notları") +
                row(
                  "Güçlü yönler",
                  (r) => esc(r.latest?.strengths) || "—",
                  "compareText",
                ) +
                row(
                  "Gelişim alanları",
                  (r) => esc(r.latest?.improvements) || "—",
                  "compareText",
                ) +
                row(
                  "Değerlendiren",
                  (r) =>
                    r.latest
                      ? info(
                          r.latest.authorName,
                          date(r.latest.updatedAt, { dateStyle: "medium" }),
                        )
                      : "—",
                  "compareText",
                )
              : ""
          }
        </tbody>
      </table>
      <p class="compareLegend">${icon("info", 16)}Teknik puan, teknik bilgi, problem çözme ve uygulama puanlarının ortalamasıdır. İletişim ve yetenek puanları ayrı gösterilir. Çizgi, puan verilmediği anlamına gelir.</p>
    </div>`;
  }
  return { render, reset, start };
})();
