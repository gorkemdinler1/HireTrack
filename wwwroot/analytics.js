"use strict";

const hiringAnalytics = (() => {
  const number = new Intl.NumberFormat("tr-TR", { maximumFractionDigits: 1 });
  const fmt = (n) => (n == null ? "—" : number.format(n));
  const pct = (n) => (n == null ? "—" : "%" + fmt(n));
  const days = (n) => (n == null ? "—" : fmt(n) + " gün");
  const label = (day) =>
    date(day + "T12:00:00Z", {
      day: "numeric",
      month: "short",
      year: "numeric",
    });
  const dayMs = 86400000;
  let revision = 0,
    range,
    department,
    step,
    cumulative,
    grouping,
    sort,
    direction;
  function reset() {
    revision++;
    range = { length: 30 };
    department = "";
    step = cumulative = false;
    grouping = "departments";
    sort = "applications";
    direction = -1;
  }
  reset();

  function dates(length) {
    const to = dayKey(Date.now());
    return {
      from: new Date(Date.parse(to) - dayMs * (length - 1))
        .toISOString()
        .slice(0, 10),
      to,
      length,
    };
  }

  function chooseDates() {
    const presets = [7, 30, 90, 365];
    show(
      "Başvuru tarihi",
      `<form id="reportPeriod">
      <div class="presetDays">${presets.map((n) => `<button type="button" data-length="${n}" aria-pressed="${range.length === n}">Son ${n} gün</button>`).join("")}</div>
      <div class="pair"><label>Başlangıç<input type="date" required min="1900-01-01" id="reportFrom" value="${range.from}"></label>
      <label>Bitiş<input type="date" required max="9998-12-31" id="reportTo" value="${range.to}"></label></div>
      <p>İki tarih de dahildir. Türkiye saatine göre en fazla 366 gün seçebilirsiniz.</p>
      <div class="end"><button type="button" data-do="close">Vazgeç</button><button class="primary">Uygula</button></div>
    </form>`,
    );
    const form = $("reportPeriod"),
      from = $("reportFrom"),
      to = $("reportTo");
    let length = range.length;
    function highlight(n) {
      length = n;
      $("error").textContent = "";
      for (const b of form.querySelectorAll("[data-length]"))
        b.setAttribute("aria-pressed", Number(b.dataset.length) === n);
    }
    form.oninput = () => highlight(null);
    form.onclick = (e) => {
      const n = Number(e.target.dataset.length);
      if (!n) return;
      const selected = dates(n);
      from.value = selected.from;
      to.value = selected.to;
      highlight(n);
    };
    form.onsubmit = (e) => {
      e.preventDefault();
      const span = (to.valueAsNumber - from.valueAsNumber) / dayMs;
      if (span < 0 || span >= 366) {
        $("error").textContent =
          span < 0
            ? "Başlangıç tarihi bitişten sonra olamaz."
            : "En fazla 366 gün seçebilirsiniz.";
        return;
      }
      range = { from: from.value, to: to.value, length };
      modal.close();
      render();
    };
  }

  function explain() {
    show(
      "Metrikler nasıl hesaplanır?",
      `<div class="analyticsHelp">
      <h3>Başvuru dönemi</h3>
      <p>Seçili tarihlerde gelen başvuruların bugünkü sonuçları gösterilir. Sonradan işe alınanlar da başvuru gününde görünür. Açık ve kapalı ilanlar dahildir.</p>
      <h3>İşe alım oranı</h3>
      <p>İşe alımları toplam başvuruya böleriz. Aynı kişinin iki ilana başvurması iki başvuru, bir aday sayılır. Devam eden süreçler de paydaya dahildir.</p>
      <h3>Aşama dönüşümü</h3>
      <p>Bir başvurunun aynı aşamaya tekrar gelmesi sayıyı artırmaz. Atlanan aşamalar sayılmaz. Mülakat, başvurunun mülakat aşamasına geçtiğini ifade eder.</p>
      <p>“Önceki aşama” görünümünde iki aşamaya sırayla ulaşanların sayısı, önceki aşamaya ulaşanların sayısına bölünür.</p>
      <h3>İşe alım süresi</h3>
      <p>Başvuru ile ilk işe alım kararı arasındaki süreyi 24 saatlik günlerle ölçeriz. Medyan sıralı sürelerin ortasındaki değerdir. Karar tarihi eksikse o kaydı süre hesabından çıkarırız. Çizgi, hesaplama için veri olmadığını gösterir.</p>
    </div>`,
    );
  }

  async function render() {
    const token = ++revision;
    if (range.length) range = dates(range.length);
    const departments = [...new Set(data.jobs.map((j) => j.department))].sort(
      (a, b) => a.localeCompare(b, "tr"),
    );
    if (!departments.includes(department)) department = "";
    const scope =
      range.from === range.to
        ? label(range.from)
        : label(range.from) + " – " + label(range.to);
    $("sub").innerHTML =
      `<span>${scope} · Başvuru tarihine göre</span><button id="metricHelp" aria-label="Metrikler nasıl hesaplanır?" title="Metrikler nasıl hesaplanır?">${icon("info", 16)}</button>`;
    $("metricHelp").onclick = explain;
    $("actions").innerHTML = `<div class="reportTools">
      <select id="reportDepartment" aria-label="Departman">${options([["", "Tüm departmanlar"], ...departments.map((d) => [d, d])], department)}</select>
      <button id="reportDates" aria-label="Başvuru tarihini seç">${icon("calendar-days", 17)}${range.length ? "Son " + range.length + " gün" : "Özel aralık"}</button>
      <button class="primary" id="reportCsv" disabled>${icon("download", 17)}CSV indir</button></div>`;
    $("reportDepartment").onchange = (e) => {
      department = e.target.value;
      render();
    };
    $("reportDates").onclick = chooseDates;
    const host = $("content");
    host.innerHTML = `<div role="status" class="card empty">Rapor hazırlanıyor…</div>`;
    const query = new URLSearchParams({ from: range.from, to: range.to });
    if (department) query.set("department", department);
    try {
      const report = await api("analytics?" + query);
      if (token !== revision || view !== "analytics") return;
      if (!report.summary.applications) {
        host.innerHTML = `<section class="card reportEmpty">${blank("Bu seçimde başvuru bulunamadı.")}<button id="reportReset">${icon("rotate-ccw", 16)}Filtreleri sıfırla</button></section>`;
        $("reportReset").onclick = () => {
          reset();
          render();
        };
        return;
      }
      host.innerHTML = `<div id="analytics">
        <section class="reportStats" aria-label="İşe alım özeti">${metrics(report)}</section>
        <div class="reportCharts">
          <section class="card reportTrend"><div class="reportTitle"><h2>Başvuru eğilimi</h2>
          <select id="trendMode" aria-label="Grafik görünümü">${options(
            [
              ["daily", "Günlük"],
              ["total", "Birikimli"],
            ],
            cumulative ? "total" : "daily",
          )}</select></div>
          <div class="trendKeys"><span>Başvurular</span><span>İşe alınanlar</span></div><div id="trendPlot"></div></section>
          <section class="card reportFunnel"><div class="reportTitle"><h2>Aşama dönüşümleri</h2>
          <select id="funnelMode" aria-label="Dönüşüm oranı paydası">${options(
            [
              ["all", "Tüm başvurular"],
              ["step", "Önceki aşama"],
            ],
            step ? "step" : "all",
          )}</select></div>
          <div id="reportStages"></div></section>
        </div>
        <section class="card reportDetails"><div class="reportTitle"><h2>Performans raporu</h2>
          <div id="reportGroup" role="group" aria-label="Rapor kırılımı"><button data-group="departments">Departmanlar</button><button data-group="sources">Başvuru kaynakları</button></div></div>
          <div id="reportTable"></div>
        </section></div>`;
      $("trendMode").onchange = (e) => {
        cumulative = e.target.value === "total";
        trend(report.trend);
      };
      $("funnelMode").onchange = (e) => {
        step = e.target.value === "step";
        funnel(report.stages);
      };
      $("reportGroup").onclick = (e) => {
        if (!e.target.dataset.group) return;
        grouping = e.target.dataset.group;
        breakdown(report);
      };
      trend(report.trend);
      funnel(report.stages);
      breakdown(report);
      $("reportCsv").disabled = false;
      $("reportCsv").onclick = () => download(report);
    } catch (err) {
      if (token !== revision || view !== "analytics") return;
      host.innerHTML = `<div class="card reportEmpty" role="alert"><p>${esc(err.message)}</p><button id="reportRetry">Tekrar dene</button></div>`;
      $("reportRetry").onclick = render;
    }
  }

  function metrics({ summary: s, stages: history }) {
    const last = history.at(-1);
    const cols = [
      [
        "applications",
        "Toplam başvuru",
        fmt(s.applications),
        fmt(s.candidates) + " farklı aday",
        "users",
        0,
      ],
      [
        "hires",
        "İşe alım",
        fmt(s.hires),
        fmt(s.active) + " aktif · " + fmt(s.rejected) + " ret",
        "user-round-check",
        3,
      ],
      [
        "hireRate",
        "İşe alım oranı",
        pct(s.hireRate),
        "Tekliften işe alıma " + pct(last.stepRate),
        "target",
        1,
      ],
      [
        "averageDays",
        "Ort. işe alım süresi",
        s.averageDays == null
          ? "—"
          : fmt(s.averageDays) + "<small> gün</small>",
        "Medyan " + days(s.medianDays) + " · " + fmt(s.timedHires) + " kayıt",
        "calendar-clock",
        2,
      ],
    ];
    return cols
      .map(
        ([key, title, value, hint, symbol, c]) =>
          `<div class="card metric" data-metric="${key}"><span class="tile c${c}">${icon(symbol, 21)}</span><h3>${title}</h3><b>${value}</b><small>${hint}</small></div>`,
      )
      .join("");
  }

  function funnel(items) {
    $("reportStages").innerHTML = items
      .map((s, i) => {
        const paired = step && i > 0,
          value = paired ? s.stepRate : s.rate;
        const count = paired
          ? fmt(s.advanced) + " / " + fmt(s.baseCount)
          : fmt(s.count);
        return `<div class="conversion" data-milestone="${s.stage}"><span>${stages[s.stage]}</span><b>${count}</b>
      <strong>${pct(value)}</strong><div aria-hidden="true"><i style="width:${value || 0}%"></i></div></div>`;
      })
      .join("");
  }

  function trend(series) {
    let applications = 0,
      hires = 0;
    const points = series.map((d) => {
      applications += d.applications;
      hires += d.hires;
      return cumulative ? { date: d.date, applications, hires } : d;
    });
    const last = points.length - 1;
    const peak = Math.max(...points.map((d) => d.applications));
    const spacing = Math.max(1, Math.ceil(peak / 4));
    const y = (n) => 100 - (25 * n) / spacing;
    const x = (i) => (last ? (100 * i) / last : 50);
    const axis = Array.from(
      { length: 5 },
      (_, i) =>
        `<span class="trendGrid" style="top:${25 * i}%"><small>${fmt((4 - i) * spacing)}</small></span>`,
    ).join("");
    const ticks = Math.min(last, 6);
    const labels = Array.from({ length: ticks + 1 }, (_, i) => {
      const k = ticks ? Math.round((i * last) / ticks) : 0;
      const edge = !last
        ? ""
        : i === 0
          ? "start"
          : i === ticks
            ? "end"
            : i % 2
              ? "minor"
              : "";
      return `<small class="trendDate ${edge}" style="left:${x(k)}%">${date(points[k].date + "T12:00:00Z")}</small>`;
    }).join("");
    const line = (key, color) => {
      // Control points stay within adjacent data values. No values below zero.
      const path = points
        .map((d, i) => {
          if (!i) return `M 0 ${y(d[key])}`;
          const z = (x(i - 1) + x(i)) / 2;
          return `C ${z} ${y(points[i - 1][key])} ${z} ${y(d[key])} ${x(i)} ${y(d[key])}`;
        })
        .join(" ");
      const dots = points
        .map((d, i) =>
          !last || (d[key] && key === "hires" && !cumulative && last < 45)
            ? `<span class="trendDot" style="left:${x(i)}%;top:${y(d[key])}%"></span>`
            : "",
        )
        .join("");
      if (!last) return `<div style="color:${color}">${dots}</div>`;
      return `<div style="color:${color}"><svg viewBox="0 0 100 100" preserveAspectRatio="none">
      <defs><linearGradient id="fill-${key}" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0%" stop-color="${color}" stop-opacity=".20"/><stop offset="100%" stop-color="${color}" stop-opacity=".025"/></linearGradient></defs>
      <path d="${path} L 100 100 L 0 100 Z" fill="url(#fill-${key})"/>
      <path d="${path}" stroke="${color}" stroke-width="2.6" vector-effect="non-scaling-stroke" fill="none" stroke-linejoin="round" stroke-linecap="round"/></svg>${dots}</div>`;
    };
    const plot = $("trendPlot");
    plot.innerHTML = `<div aria-hidden="true">${axis}${labels}${line("applications", "#694ee7")}${line("hires", "#10a888")}</div>
      <div id="trendCursor" hidden aria-hidden="true"><span class="trendDot"></span><span class="trendDot"></span></div>
      <div id="trendTooltip" hidden aria-hidden="true"></div>`;
    plot.tabIndex = 0;
    plot.setAttribute("role", "slider");
    plot.setAttribute(
      "aria-label",
      cumulative
        ? "Birikimli başvuru ve işe alımlar"
        : "Günlük başvuru ve işe alımlar",
    );
    plot.setAttribute("aria-valuemin", "0");
    plot.setAttribute("aria-valuemax", String(last));
    let index = last;
    const tip = $("trendTooltip"),
      cursor = $("trendCursor");
    function inspect(i) {
      index = Math.max(0, Math.min(last, i));
      const point = points[index],
        stamp = label(point.date);
      plot.setAttribute("aria-valuenow", String(index));
      plot.setAttribute(
        "aria-valuetext",
        `${stamp}, ${point.applications} başvuru, ${point.hires} işe alım`,
      );
      cursor.hidden = tip.hidden = false;
      cursor.style.left = tip.style.left = x(index) + "%";
      cursor.firstElementChild.style.top = y(point.applications) + "%";
      cursor.lastElementChild.style.top = y(point.hires) + "%";
      tip.classList.toggle("flip", x(index) > 50);
      tip.innerHTML = `<b>${stamp}</b><span>Başvuru <b>${fmt(point.applications)}</b></span><span>İşe alım <b>${fmt(point.hires)}</b></span>`;
    }
    const hide = () => {
      cursor.hidden = tip.hidden = true;
    };
    inspect(last);
    hide();
    plot.onpointermove = plot.onpointerdown = (e) => {
      const r = plot.getBoundingClientRect();
      inspect(Math.round(((e.clientX - r.left) / r.width) * last));
    };
    plot.onblur = plot.onpointerleave = hide;
    plot.onfocus = () => inspect(index);
    plot.onkeydown = (e) => {
      const moves = {
        ArrowLeft: index - 1,
        ArrowRight: index + 1,
        ArrowUp: index + 1,
        ArrowDown: index - 1,
        Home: 0,
        End: last,
      };
      if (e.key === "Escape") hide();
      if (Object.hasOwn(moves, e.key)) {
        e.preventDefault();
        inspect(moves[e.key]);
      }
    };
  }

  const fields = [
    ["applications", "Başvuru"],
    ["interviews", "Mülakat"],
    ["offers", "Teklif"],
    ["hires", "İşe alım"],
    ["hireRate", "Dönüşüm"],
    ["averageDays", "Ort. süre"],
    ["medianDays", "Medyan"],
  ];
  function breakdown(report) {
    const byDept = grouping === "departments";
    const heading = byDept ? "Departman" : "Kaynak";
    for (const b of $("reportGroup").children)
      b.setAttribute("aria-pressed", b.dataset.group === grouping);
    const names = (a, b) => a.name.localeCompare(b.name, "tr");
    const colors = new Map(report[grouping].map((row, i) => [row, i % 6]));
    const rows = [...report[grouping]].sort((a, b) => {
      if (sort === "name") return names(a, b) * direction;
      if (a[sort] == null || b[sort] == null)
        return (a[sort] == null) - (b[sort] == null) || names(a, b);
      return (a[sort] - b[sort]) * direction || names(a, b);
    });
    const cols = [["name", heading], ...fields];
    const orderOptions = cols.flatMap(([key, text]) => [
      [key + ":-1", text + " ↓"],
      [key + ":1", text + " ↑"],
    ]);
    const headers = cols
      .map(([key, text]) => {
        const order =
          key === sort
            ? direction === 1
              ? "ascending"
              : "descending"
            : "none";
        const arrow =
          key !== sort
            ? icon("arrow-down-up", 13)
            : direction === 1
              ? "↑"
              : "↓";
        return `<th scope="col" aria-sort="${order}"><button data-sort="${key}">${text}<span aria-hidden="true">${arrow}</span></button></th>`;
      })
      .join("");
    const lines = rows
      .map((row, index) => {
        const title = esc(row.name);
        const name = byDept
          ? `<button data-row="${index}" title="${department === row.name ? "Tüm departmanları göster" : "Bu departmanı filtrele"}">${title}${icon("chevron-right", 14)}</button>`
          : title;
        const cells = fields
          .map(([key, text]) => {
            let value = fmt(row[key]);
            if (key.endsWith("Days")) value = days(row[key]);
            if (key === "hireRate")
              value = `<span class="rateMeter"><span><i style="width:${row[key]}%"></i></span>${pct(row[key])}</span>`;
            return `<td data-field="${key}" data-label="${text}">${value}</td>`;
          })
          .join("");
        return `<tr><th scope="row"><div><span class="reportBadge c${colors.get(row)}">${initials(row.name)}</span>${name}</div></th>${cells}</tr>`;
      })
      .join("");
    const table = $("reportTable");
    table.innerHTML = `<label class="reportSort">Sıralama<select id="mobileSort">${options(orderOptions, sort + ":" + direction)}</select></label><table aria-label="${heading} performansı"><thead><tr>${headers}</tr></thead><tbody>${lines}</tbody></table>`;
    $("mobileSort").onchange = (e) => {
      const [key, order] = e.target.value.split(":");
      sort = key;
      direction = Number(order);
      breakdown(report);
      $("mobileSort").focus({ preventScroll: true });
    };
    table.onclick = (e) => {
      const b = e.target.closest("button");
      if (!b) return;
      if (b.dataset.sort) {
        const key = b.dataset.sort;
        direction = sort === key ? -direction : key === "name" ? 1 : -1;
        sort = key;
        breakdown(report);
        table
          .querySelector(`[data-sort="${key}"]`)
          .focus({ preventScroll: true });
      } else if (b.dataset.row != null) {
        const name = rows[Number(b.dataset.row)].name;
        department = department === name ? "" : name;
        render();
        window.scrollTo(0, 0);
      }
    };
  }

  function download(report) {
    const cols = [
      ["candidates", "Farklı aday"],
      ["active", "Aktif"],
      ["rejected", "Ret"],
      ...fields,
      ["timedHires", "Süresi bilinen işe alım"],
    ];
    const records = [
      [
        "Başlangıç",
        "Bitiş",
        "Departman filtresi",
        "Kırılım",
        "Ad",
        ...cols.map(([key, text]) =>
          key === "hireRate"
            ? text + " (%)"
            : key.endsWith("Days")
              ? text + " (gün)"
              : text,
        ),
      ],
    ];
    for (const [group, rows] of [
      ["Özet", [report.summary]],
      ["Departman", report.departments],
      ["Kaynak", report.sources],
    ]) {
      for (const row of rows)
        records.push([
          report.from,
          report.to,
          report.department || "Tümü",
          group,
          row.name || "Toplam",
          ...cols.map(([key]) => row[key]?.toString().replace(".", ",") ?? ""),
        ]);
    }
    // User-entered labels must remain plain text in spreadsheet applications.
    function encode(value) {
      const safe = /^\s*[=+@-]/u.test(value) ? "'" + value : value;
      return '"' + safe.replaceAll('"', '""') + '"';
    }
    const text = records.map((row) => row.map(encode).join(";")).join("\r\n");
    const link = document.createElement("a");
    link.href = URL.createObjectURL(
      new Blob(["\uFEFF", text], { type: "text/csv;charset=utf-8" }),
    );
    link.download = `HireTrack-${report.from}-${report.to}.csv`;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 1000);
  }

  return { render, reset };
})();
