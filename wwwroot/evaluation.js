"use strict";

const scoreLabels = {
  knowledge: "Teknik bilgi",
  problemSolving: "Problem çözme",
  practical: "Uygulama",
  communication: "İletişim",
};
const technicalCriteria = ["knowledge", "problemSolving", "practical"];
const formatScore = (n) =>
  n.toLocaleString("tr-TR", { maximumFractionDigits: 2 });
const evaluationOf = (i) =>
  data.evaluations.find((e) => e.interviewId === i.id);

function canEvaluate(i, entry) {
  return (
    i.status === "completed" &&
    (isInterviewer()
      ? i.interviewerId === data.user.id
      : i.interviewerId == null) &&
    (!entry || entry.authorId === data.user.id)
  );
}

function evaluationAction(i) {
  if (i.status !== "completed") return "";
  const entry = evaluationOf(i);
  if (!entry && !canEvaluate(i, entry)) return "";
  return button(
    "evaluate:" + i.id,
    entry
      ? icon("chart-no-axes-combined", 16) +
          formatScore(entry.technical) +
          " / 5"
      : icon("target", 16) + "Değerlendir",
    "evaluationAction",
    entry ? "Değerlendirmeyi aç" : "Değerlendir",
  );
}

function evaluationSummary(a) {
  const interviews = data.interviews.filter(
    (i) => i.applicationId === a.id && i.status === "completed",
  );
  if (!interviews.length) return "";
  return `<section class="evaluationSummary">
    <h3>Mülakat değerlendirmeleri</h3>
    ${interviews
      .map((i) => {
        const entry = evaluationOf(i);
        return `<div class="evaluationRow">
        ${info(i.interviewer, date(i.startsAt, { dateStyle: "medium", timeStyle: "short" }))}
        ${entry ? `<small>Teknik puan</small>` : ""}
        ${evaluationAction(i) || "<small>Görüşmecinin değerlendirmesi bekleniyor.</small>"}
      </div>`;
      })
      .join("")}
  </section>`;
}

function scoreRow(key, title, value, editable, optional = false) {
  if (!editable)
    return `<div class="ratingRow"><span>${esc(title)}</span>
    <meter min="0" max="5" value="${value}"></meter><b>${value} / 5</b></div>`;
  return `<div class="ratingRow" role="radiogroup" aria-label="${esc(title)}">
    <span>${esc(title)}</span>
    <div class="ratingButtons">${[1, 2, 3, 4, 5]
      .map(
        (n) => `
      <label><input type="radio" name="${key}" value="${n}" ${optional ? "" : "required"} ${n === value ? "checked" : ""}><span>${n}</span></label>`,
      )
      .join("")}
      ${optional ? `<button class="bare" type="button" data-clear="${key}" title="Puanı temizle" aria-label="${esc(title)} puanını temizle">${icon("x", 15)}</button>` : ""}
    </div>
  </div>`;
}

function openEvaluation(id) {
  const i = byId(data.interviews, id);
  if (!i || i.status !== "completed") return;
  const entry = evaluationOf(i);
  const editable = canEvaluate(i, entry);
  if (!editable && !entry) return;
  const person = i.app.person;
  const inProfile = modal.open;
  const draft = inProfile ? $("note")?.elements.text.value : null;
  function back() {
    if (!inProfile) return modal.close();
    profileView(i.applicationId);
    if (draft && $("note")) $("note").elements.text.value = draft;
  }

  // A profile edit does not erase the skill ratings of a previous interview.
  const skills = new Map(
    (entry?.skillScores ?? []).map((s) => [skillKey(s.skill), s]),
  );
  if (editable)
    for (const skill of person.skills)
      if (!skills.has(skillKey(skill))) skills.set(skillKey(skill), { skill });
  const ratings = [...skills.values()];
  const note = (name, label, hint) =>
    editable
      ? `<label>${label}<textarea name="${name}" rows="3" required maxlength="1000" placeholder="${hint}">${esc(entry?.[name])}</textarea></label>`
      : `<div><h3>${label}</h3><p class="reviewNote">${esc(entry[name])}</p></div>`;
  show(
    "Mülakat değerlendirmesi",
    `<form id="evaluationForm">
      <div class="reviewHeading">
        <div class="flex">${avatar(person)}${info(person.name, i.app.job.title)}</div>
        <small>${icon("calendar-clock", 15)} ${date(i.startsAt, { dateStyle: "medium", timeStyle: "short" })} · ${esc(i.interviewer)}</small>
        <div class="technicalResult"><span>Teknik puan</span>
          <b><output id="technicalScore">${entry ? formatScore(entry.technical) : "—"}</output> / 5</b>
        </div>
      </div>
      <div class="reviewRatings">
        <section>
          <h3>${icon("target", 17)} Yetkinlikler</h3>
          <p>Teknik puan ilk üç ölçütün ortalamasıdır.</p>
          ${Object.entries(scoreLabels)
            .map(([k, title]) => scoreRow(k, title, entry?.[k], editable))
            .join("")}
        </section>
        ${
          ratings.length
            ? `<section>
          <h3>${icon("tags", 17)} Yetenekler</h3>
          <p>${editable ? "Yalnızca gözlemlediğiniz yetenekleri puanlayın." : "Bu mülakatta puanlanan yetenekler."}</p>
          ${ratings.map(({ skill, score }, j) => scoreRow("skill" + j, skill, score, editable, true)).join("")}
        </section>`
            : ""
        }
      </div>
      <p class="reviewLegend">1 · Başlangıç &nbsp; 2 · Temel &nbsp; 3 · Orta &nbsp; 4 · İleri &nbsp; 5 · Uzman</p>
      <div class="pair">
        ${note("strengths", "Güçlü yönler", "Aday hangi becerilerini gösterdi?")}
        ${note("improvements", "Gelişim alanları", "Hangi konularda gelişebilir?")}
      </div>
      <div class="end">
        <small>${entry ? `${esc(entry.authorName)} · ${date(entry.updatedAt, { dateStyle: "medium", timeStyle: "short" })}` : "Değerlendirmeyi işe alım ekibi görebilir."}</small>
        <button type="button" id="evaluationBack">${inProfile ? "Profile dön" : "Kapat"}</button>
        ${editable ? `<button id="saveEvaluation" class="primary">${icon("check", 16)}${entry ? "Güncelle" : "Kaydet"}</button>` : ""}
      </div>
    </form>`,
    true,
  );
  modal.classList.add("evaluationDialog");
  $("evaluationBack").onclick = back;
  if (!editable) return;
  const form = $("evaluationForm");
  form.onchange = () => {
    const values = technicalCriteria.map((k) => +form.elements[k].value);
    $("technicalScore").textContent = values.every(Boolean)
      ? formatScore(values.reduce((a, b) => a + b) / values.length)
      : "—";
  };
  for (const clear of form.querySelectorAll("[data-clear]")) {
    clear.onclick = () => {
      const radios = form.elements[clear.dataset.clear];
      for (const radio of radios) radio.checked = false;
      radios[0].focus();
    };
  }
  const saveButton = $("saveEvaluation");
  form.onsubmit = async (event) => {
    event.preventDefault();
    if (saveButton.disabled) return;
    const values = new FormData(form);
    const payload = {
      revision: entry?.revision ?? 0,
      skillScores: ratings
        .map(({ skill }, j) => ({ skill, score: +values.get("skill" + j) }))
        .filter((s) => s.score),
      strengths: values.get("strengths").trim(),
      improvements: values.get("improvements").trim(),
    };
    for (const k of Object.keys(scoreLabels)) payload[k] = +values.get(k);
    const err = $("error");
    if (payload.skillScores.length > 20) {
      err.textContent =
        "Bir mülakatta en fazla 20 yeteneği puanlayabilirsiniz.";
      err.scrollIntoView({ block: "nearest" });
      return;
    }
    saveButton.disabled = true;
    err.textContent = "";
    try {
      await api("interviews/" + i.id + "/evaluation", payload, "PUT");
      await reload();
      if (modal.open && form.isConnected) back();
      toast("Değerlendirme kaydedildi.");
    } catch (e) {
      err.textContent = e.message;
      err.scrollIntoView({ block: "nearest" });
    } finally {
      saveButton.disabled = false;
    }
  };
}
