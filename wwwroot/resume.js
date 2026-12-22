"use strict";

function candidateSkills(candidate, readOnly = false) {
  const skills = candidate.skills;
  if (readOnly && !skills.length) return "";
  return `<section class="cvSkills" aria-label="Yetenekler">
    <div class="cvHeading"><h3>${icon("tags", 16)} Yetenekler</h3>
      ${readOnly ? "" : `<button id="editSkills" type="button" class="link">${icon(skills.length ? "pencil" : "plus", 14)}${skills.length ? "Düzenle" : "Yetenek ekle"}</button>`}</div>
    <div class="cvChips">${skills.map((s) => `<span class="candidateSkill">${esc(s)}</span>`).join("") || "<small>Henüz yetenek eklenmedi.</small>"}</div>
  </section>`;
}

function resumeCard(cv) {
  const size = cv
    ? Math.ceil(cv.size / 1024).toLocaleString("tr-TR") + " KB"
    : "";
  return `<section id="cvCard" aria-label="Özgeçmiş">
    <div class="cvFileInfo">
      ${icon(cv ? "file-text" : "upload", 22)}
      ${
        cv
          ? info(
              cv.fileName,
              `${cv.pages} sayfa · ${size} · ${date(cv.uploadedAt, { dateStyle: "medium" })}`,
            )
          : info("Özgeçmiş", "Şifresiz PDF · En fazla 5 MB ve 10 sayfa")
      }
    </div>
    <div class="cvActions">
      <input type="file" id="cvFile" accept=".pdf,application/pdf" aria-label="Özgeçmiş dosyası" hidden />
      ${cv ? `<button type="button" id="cvOpen">${icon("eye", 16)}Görüntüle</button>` : ""}
      <button type="button" id="cvChoose">${cv ? icon("upload", 16) + "Değiştir" : "CV yükle"}</button>
      ${cv ? `<button type="button" id="cvDelete" class="bare" title="CV’yi sil" aria-label="CV’yi sil">${icon("trash-2", 17)}</button>` : ""}
    </div>
    <p id="cvError" role="alert"></p>
  </section>`;
}

// Preserve the unsaved interview note while switching between candidate views.
function returnToProfile(a) {
  const draft = $("note").elements.text.value;
  return () => {
    profileView(a.id);
    $("note").elements.text.value = draft;
  };
}
function bindCandidateProfile(a) {
  const c = a.person,
    cv = c.resume;
  const path = "candidates/" + c.id + "/resume";
  const card = $("cvCard"),
    file = $("cvFile"),
    status = $("cvError");
  const buttons = card.querySelectorAll("button");
  async function update(body) {
    const uploading = !!body;
    const restore = returnToProfile(a);
    buttons.forEach((b) => (b.disabled = true));
    status.textContent = "";
    $("cvChoose").textContent = uploading ? "Yükleniyor…" : "Siliniyor…";
    try {
      if (uploading) await api(path, body, "PUT");
      else await api(path + "/" + cv.id, null, "DELETE");
      await reload();
      if (modal.open && card.isConnected) restore();
    } catch (e) {
      status.textContent = e.message;
    } finally {
      if (card.isConnected) {
        $("cvChoose").textContent = cv ? "Değiştir" : "CV yükle";
        buttons.forEach((b) => (b.disabled = false));
      }
    }
  }
  $("editSkills").onclick = () => editCandidateSkills(c, returnToProfile(a));
  $("cvChoose").onclick = () => file.click();
  file.onchange = () => {
    const pdf = file.files[0];
    if (!pdf) return;
    file.value = "";
    if (
      !/\.pdf$/i.test(pdf.name) ||
      (pdf.type && pdf.type !== "application/pdf") ||
      !pdf.size ||
      pdf.size > 5 * 1024 * 1024
    ) {
      status.textContent =
        "En fazla 5 MB ve 10 sayfalık, şifresiz bir PDF seçin.";
      return;
    }
    if (
      cv &&
      !confirm(
        "Bu adayın tüm başvurularında mevcut CV yeni dosyayla değiştirilsin mi?",
      )
    )
      return;
    const form = new FormData();
    form.append(
      "file",
      pdf.type ? pdf : pdf.slice(0, pdf.size, "application/pdf"),
      pdf.name,
    );
    update(form);
  };
  if (!cv) return;
  $("cvDelete").onclick = () => {
    if (
      confirm("CV bu adayın tüm başvurularından silinecek. Devam edilsin mi?")
    )
      update(null);
  };
  $("cvOpen").onclick = () =>
    previewResume(c, path + "/" + cv.id, returnToProfile(a));
}

function editCandidateSkills(c, back) {
  const skills = [...c.skills];
  const all = [
    ...new Set(data.candidates.flatMap((person) => person.skills)),
  ].sort((a, b) => a.localeCompare(b, "tr"));
  show(
    "Yetenekleri düzenle",
    `
    <p>${esc(c.name)} için kaydettiğiniz etiketler tüm başvurularında görünür.</p>
    <div class="cvHeading"><h3>Yetenekler</h3><small id="skillCount" aria-live="polite"></small></div>
    <div id="chosenSkills" class="cvChips"></div>
    <div class="cvEntry"><input id="skillInput" autocomplete="off" aria-label="Yeni yetenek" placeholder="Örn. C#, SQL, React">
      <button id="addSkill" type="button">${icon("plus", 16)}Ekle</button></div>
    <small>Enter veya virgül ile ekleyin. Her etiket en fazla 40 karakter olabilir.</small>
    <div id="cvSuggestions" class="cvChips"></div>
    <div class="end"><button id="cancelSkills" type="button">Vazgeç</button>
      <button id="saveSkills" type="button" class="primary">Kaydet</button></div>`,
  );
  const input = $("skillInput"),
    error = $("error"),
    saveButton = $("saveSkills");
  const key = (s) => s.normalize().replace(/[İı]/g, "I").toLowerCase();
  function suggest() {
    const q = fold(input.value.trim());
    const suggestions = all
      .filter(
        (skill) =>
          !skills.some((s) => key(s) === key(skill)) && fold(skill).includes(q),
      )
      .slice(0, 6);
    $("cvSuggestions").innerHTML = suggestions
      .map((s) => `<button type="button">${icon("plus", 13)}${esc(s)}</button>`)
      .join("");
    $("cvSuggestions")
      .querySelectorAll("button")
      .forEach((b, i) => (b.onclick = () => add(suggestions[i])));
  }
  function renderSkills() {
    $("skillCount").textContent = skills.length + " / 20";
    $("chosenSkills").innerHTML =
      skills
        .map(
          (s) =>
            `<button type="button" class="cvSkillRemove" aria-label="${esc(s)} etiketini kaldır">${esc(s)}${icon("x", 14)}</button>`,
        )
        .join("") || "<small>Henüz etiket yok.</small>";
    $("chosenSkills")
      .querySelectorAll("button")
      .forEach(
        (b, i) =>
          (b.onclick = () => {
            skills.splice(i, 1);
            error.textContent = "";
            renderSkills();
            input.focus();
          }),
      );
    suggest();
  }
  function add(value) {
    const pending = value
      .split(",")
      .map((part) => part.trim().replace(/\s+/g, " "))
      .filter(Boolean);
    const merged = [...skills];
    for (const s of pending)
      if (!merged.some((tag) => key(tag) === key(s))) merged.push(s);
    if (merged.length > 20 || merged.some((s) => s.length > 40)) {
      error.textContent =
        "En fazla 20 etiket ekleyebilirsiniz. Her etiket 40 karakteri aşmamalı.";
      return false;
    }
    skills.splice(0, skills.length, ...merged);
    error.textContent = input.value = "";
    renderSkills();
    input.focus();
    return true;
  }
  input.oninput = suggest;
  input.onkeydown = (e) => {
    if (!e.isComposing && ["Enter", ","].includes(e.key)) {
      e.preventDefault();
      add(input.value);
    }
  };
  $("addSkill").onclick = () => add(input.value);
  $("cancelSkills").onclick = back;
  saveButton.onclick = async () => {
    if (!add(input.value)) return;
    saveButton.disabled = true;
    try {
      await api("candidates/" + c.id + "/skills", { skills }, "PUT");
      await reload();
      if (modal.open && saveButton.isConnected) back();
    } catch (e) {
      error.textContent = e.message;
    } finally {
      saveButton.disabled = false;
    }
  };
  renderSkills();
}

function previewResume(candidate, path, back) {
  const cv = candidate.resume;
  const tool = (id, text, symbol) =>
    `<button type="button" id="${id}" title="${text}" aria-label="${text}">${icon(symbol, 18)}</button>`;
  show(
    candidate.name + " · Özgeçmiş",
    `<div id="cvToolbar">
    <button type="button" id="cvBack" class="link">${icon("chevron-left", 16)}Profile dön</button>
    <div>${tool("cvPrevious", "Önceki sayfa", "chevron-left")}<span id="cvPosition" aria-live="polite"></span>${tool("cvNext", "Sonraki sayfa", "chevron-right")}</div>
    <div>${tool("cvZoomOut", "Uzaklaştır", "minus")}<span id="cvScale"></span>${tool("cvZoomIn", "Yakınlaştır", "plus")}</div>
    <button type="button" id="cvDownload" class="primary">${icon("download", 16)}İndir</button>
    </div>
    <div id="cvSheet"><p id="cvLoading" role="status">Sayfa yükleniyor…</p><img id="cvPage" hidden></div>`,
  );
  modal.classList.add("cvPreview");
  const sheet = $("cvSheet"),
    img = $("cvPage"),
    error = $("error"),
    loading = $("cvLoading");
  const down = $("cvDownload"),
    prev = $("cvPrevious"),
    next = $("cvNext");
  let page = 1,
    requestId = 0,
    scale = 100,
    url;
  const release = () => {
    if (url) URL.revokeObjectURL(url);
    url = null;
  };
  modal.addEventListener("close", release, { once: true });
  $("cvBack").onclick = () => {
    modal.removeEventListener("close", release);
    release();
    back();
  };
  function zoom(target) {
    scale = target;
    img.style.width = scale + "%";
    $("cvScale").textContent = "%" + scale;
    $("cvZoomIn").disabled = scale >= 250;
    $("cvZoomOut").disabled = scale <= 50;
  }
  $("cvZoomIn").onclick = () => zoom(scale + 25);
  $("cvZoomOut").onclick = () => zoom(scale - 25);
  async function load(number) {
    const current = ++requestId;
    page = number;
    prev.disabled = number === 1;
    next.disabled = number === cv.pages;
    $("cvPosition").textContent = number + " / " + cv.pages;
    release();
    loading.hidden = false;
    img.hidden = true;
    error.textContent = "";
    try {
      const blob = await apiBlob(path + "/pages/" + number);
      if (!modal.open || !sheet.isConnected || current !== requestId) return;
      url = URL.createObjectURL(blob);
      img.src = url;
      await img.decode();
      if (current !== requestId) return;
      img.alt = `${cv.fileName} · Sayfa ${number}`;
      img.dataset.page = number;
      img.hidden = false;
      sheet.scrollTo(0, 0);
    } catch (e) {
      if (current === requestId) error.textContent = e.message;
    } finally {
      if (current === requestId) loading.hidden = true;
    }
  }
  next.onclick = () => load(page + 1);
  prev.onclick = () => load(page - 1);
  down.onclick = async () => {
    down.disabled = true;
    try {
      const blob = await apiBlob(path);
      if (!modal.open || !sheet.isConnected) return;
      const a = document.createElement("a");
      a.href = URL.createObjectURL(blob);
      a.download = cv.fileName;
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    } catch (e) {
      error.textContent = e.message;
    } finally {
      down.disabled = false;
    }
  };
  zoom(scale);
  load(1);
}
