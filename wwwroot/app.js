const state = {
  sessionId: null,
  layout: null,
  cutouts: [],
  selectedId: null,
  imageEl: null,
  draggingEyeletId: null,
  hoveredEyeletId: null,
  placeEyeletMode: false,
  scalePercent: 100,
  viewZoom: 1,
  viewPanX: 0,
  viewPanY: 0,
  panning: false,
  panStartX: 0,
  panStartY: 0,
  panOriginX: 0,
  panOriginY: 0,
  calibration: {
    targetSizeMm: 150,
    measured2dXMm: 150,
    measured2dYMm: 150,
    measured3dXMm: 150,
    measured3dYMm: 150
  }
};

// DOM refs
const dropZone = document.getElementById("dropZone");
const canvasWrap = document.getElementById("canvasWrap");
const canvasStage = document.querySelector(".canvas-stage");
const canvas = document.getElementById("previewCanvas");
const ctx = canvas.getContext("2d");
const statusText = document.getElementById("statusText");
const zoomReadout = document.getElementById("zoomReadout");
const btnZoomReset = document.getElementById("btnZoomReset");
const cutoutList = document.getElementById("cutoutList");
const cutoutCount = document.getElementById("cutoutCount");

const btnExportPdf = document.getElementById("btnExportPdf");
const btnExportStls = document.getElementById("btnExportStls");
const btnExport3mf = document.getElementById("btnExport3mf");
const btnRedetect = document.getElementById("btnRedetect");
const btnAllEyeletsOn = document.getElementById("btnAllEyeletsOn");
const btnAllEyeletsOff = document.getElementById("btnAllEyeletsOff");
const btnResnapAllEyelets = document.getElementById("btnResnapAllEyelets");
const selectedEyeletCard = document.getElementById("selectedEyeletCard");
const selCutoutName = document.getElementById("selCutoutName");
const selEyeletX = document.getElementById("selEyeletX");
const selEyeletY = document.getElementById("selEyeletY");
const btnPlaceEyeletMode = document.getElementById("btnPlaceEyeletMode");
const btnResetSelectedEyelet = document.getElementById("btnResetSelectedEyelet");

// Tabs
document.querySelectorAll(".tab").forEach(btn => {
  btn.addEventListener("click", () => {
    document.querySelectorAll(".tab").forEach(t => t.classList.remove("active"));
    document.querySelectorAll(".tab-panel").forEach(p => p.classList.remove("active"));
    btn.classList.add("active");
    document.getElementById(`tab-${btn.dataset.tab}`).classList.add("active");
  });
});

// Sliders readout
const bindSlider = (id, valId) => {
  const el = document.getElementById(id);
  const val = document.getElementById(valId);
  el.addEventListener("input", () => { val.textContent = el.value; });
};
bindSlider("whiteThreshold", "valWhiteThreshold");
bindSlider("bridgeGapMm", "valBridgeGap");
bindSlider("pageMarginMm", "valPageMargin");
bindSlider("smoothIterations", "valSmooth");

// Sync thickness slider and numeric input (default 0.6 mm)
const thicknessSlider = document.getElementById("thicknessSlider");
const thicknessMm = document.getElementById("thicknessMm");
const valThickness = document.getElementById("valThickness");
thicknessSlider.addEventListener("input", () => {
  thicknessMm.value = thicknessSlider.value;
  valThickness.textContent = parseFloat(thicknessSlider.value).toFixed(1);
});
thicknessMm.addEventListener("input", () => {
  const v = parseFloat(thicknessMm.value);
  if (!isNaN(v)) {
    thicknessSlider.value = Math.min(15, Math.max(0.2, v));
    valThickness.textContent = v.toFixed(1);
  }
});

// Sync output scale (2D & 3D locked)
const scaleSlider = document.getElementById("scaleSlider");
const scalePercentInput = document.getElementById("scalePercent");
const valScalePercent = document.getElementById("valScalePercent");
const btnApplyTargetHeight = document.getElementById("btnApplyTargetHeight");

function setScalePercent(pct) {
  const clamped = Math.min(300, Math.max(10, Math.round(pct * 10) / 10));
  state.scalePercent = clamped;
  scalePercentInput.value = clamped;
  scaleSlider.value = Math.min(200, Math.max(15, clamped));
  valScalePercent.textContent = `${clamped}%`;
  // Keep unmodified default eyelets cleanly outside the top edge at the new scale
  state.cutouts.forEach(c => {
    if (!c._eyeletMoved) snapEyeletToTop(c);
  });
  updateStatusAndScaleWarning();
  renderCutoutList();
  updateSelectedEyeletPanel();
  renderCanvas();
}

scaleSlider.addEventListener("input", () => setScalePercent(parseFloat(scaleSlider.value)));
scalePercentInput.addEventListener("input", () => {
  const v = parseFloat(scalePercentInput.value);
  if (!isNaN(v) && v >= 10) setScalePercent(v);
});
document.querySelectorAll(".scale-preset").forEach(btn => {
  btn.addEventListener("click", () => setScalePercent(parseFloat(btn.dataset.scale)));
});
btnApplyTargetHeight.addEventListener("click", () => {
  const targetH = parseFloat(document.getElementById("targetCutoutHeightMm").value);
  const sel = state.cutouts.find(c => c.id === state.selectedId) || state.cutouts[0];
  if (!sel || isNaN(targetH) || targetH <= 0) return;
  const newPct = (targetH / sel.boundsMm.height) * 100;
  setScalePercent(newPct);
});

function updateStatusAndScaleWarning() {
  if (!state.layout) return;
  const s = state.scalePercent / 100;
  const w = state.layout.imageWidthMm * s;
  const h = state.layout.imageHeightMm * s;
  statusText.textContent = `Detected ${state.cutouts.length} cutouts  •  ${w.toFixed(1)} × ${h.toFixed(1)} mm (${state.scalePercent}%)`;

  const warn = document.getElementById("scaleWarning");
  if (w > state.layout.paperWidthMm - 8 || h > state.layout.paperHeightMm - 8) {
    warn.style.color = "#f87171";
    warn.textContent = `⚠ At ${state.scalePercent}%, the sheet (${w.toFixed(0)} × ${h.toFixed(0)} mm) exceeds A4 printable margins — edges may clip on A4.`;
  } else {
    warn.style.color = "";
    warn.textContent = "Scales both the A4 PDF and 3D prints identically; thickness, glue margin & eyelet hole stay exact mm.";
  }
}

// Live canvas redraw on visual toggles
["chkMaskBg", "chkShowContours", "chkShowMargin", "glueMarginMm"].forEach(id => {
  document.getElementById(id).addEventListener("input", renderCanvas);
});

// Global eyelet size sync
["globalHoleMm", "globalWallMm"].forEach(id => {
  document.getElementById(id).addEventListener("change", () => {
    const hole = parseFloat(document.getElementById("globalHoleMm").value) || 3.2;
    const wall = parseFloat(document.getElementById("globalWallMm").value) || 2.0;
    state.cutouts.forEach(c => {
      c.eyelet.holeDiameterMm = hole;
      c.eyelet.wallThicknessMm = wall;
    });
    renderCanvas();
  });
});

// Upload handlers
function handleFile(file) {
  if (!file) return;
  uploadImage(file);
}

document.getElementById("fileInput").addEventListener("change", e => handleFile(e.target.files[0]));
document.getElementById("fileInputReplace").addEventListener("change", e => handleFile(e.target.files[0]));
document.getElementById("btnLoadExample").addEventListener("click", () => loadExampleImage());

async function loadExampleImage(enableEyelets = false) {
  const res = await fetch("/api/example");
  if (!res.ok) return;
  const blob = await res.blob();
  const file = new File([blob], "christmas_cutouts.png", { type: "image/png" });
  await uploadImage(file);
  if (enableEyelets) {
    state.cutouts.forEach(c => { c.eyelet.enabled = true; });
    renderCutoutList();
    updateSelectedEyeletPanel();
    renderCanvas();
  }
}

["dragenter", "dragover"].forEach(ev => {
  dropZone.addEventListener(ev, e => { e.preventDefault(); dropZone.classList.add("dragover"); });
});
["dragleave", "drop"].forEach(ev => {
  dropZone.addEventListener(ev, e => { e.preventDefault(); dropZone.classList.remove("dragover"); });
});
dropZone.addEventListener("drop", e => {
  const file = e.dataTransfer.files[0];
  if (file) handleFile(file);
});

async function uploadImage(file) {
  statusText.textContent = "Detecting cutouts...";
  const fd = new FormData();
  fd.append("file", file);
  fd.append("whiteThreshold", document.getElementById("whiteThreshold").value);
  fd.append("autoBridgeGap", document.getElementById("chkAutoBridge").checked);
  fd.append("bridgeGapMm", document.getElementById("bridgeGapMm").value);
  fd.append("pageMarginMm", document.getElementById("pageMarginMm").value);
  fd.append("smoothIterations", document.getElementById("smoothIterations").value);

  const res = await fetch("/api/upload", { method: "POST", body: fd });
  if (!res.ok) {
    alert("Upload failed: " + await res.text());
    return;
  }
  const data = await res.json();
  applyDetectionResult(data);

  // Load image into Image element for crisp canvas drawing
  const img = new Image();
  img.onload = () => {
    state.imageEl = img;
    dropZone.classList.add("hidden");
    canvasWrap.classList.remove("hidden");
    renderCanvas();
  };
  img.src = `/api/image/${data.sessionId}?t=${Date.now()}`;
}

btnRedetect.addEventListener("click", async () => {
  if (!state.sessionId) return;
  statusText.textContent = "Re-detecting cutouts...";
  const body = {
    whiteThreshold: parseInt(document.getElementById("whiteThreshold").value, 10),
    autoBridgeGap: document.getElementById("chkAutoBridge").checked,
    bridgeGapMm: parseFloat(document.getElementById("bridgeGapMm").value),
    pageMarginMm: parseFloat(document.getElementById("pageMarginMm").value),
    smoothIterations: parseInt(document.getElementById("smoothIterations").value, 10),
    defaultEyeletHoleMm: parseFloat(document.getElementById("globalHoleMm").value) || 3.2,
    defaultEyeletWallMm: parseFloat(document.getElementById("globalWallMm").value) || 2.0
  };
  const res = await fetch(`/api/redetect/${state.sessionId}`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body)
  });
  if (!res.ok) {
    alert("Re-detect failed: " + await res.text());
    return;
  }
  const data = await res.json();
  applyDetectionResult(data);
  renderCanvas();
});

function applyDetectionResult(data) {
  state.sessionId = data.sessionId;
  state.layout = data.layout;
  state.cutouts = data.cutouts;
  state.selectedId = data.cutouts[0]?.id ?? null;

  btnExportPdf.disabled = false;
  btnExportStls.disabled = false;
  btnExport3mf.disabled = false;
  btnRedetect.disabled = false;
  btnAllEyeletsOn.disabled = false;
  btnAllEyeletsOff.disabled = false;
  btnResnapAllEyelets.disabled = false;
  btnApplyTargetHeight.disabled = false;

  // Snap default eyelets cleanly to current scale
  state.cutouts.forEach(c => {
    c._eyeletMoved = false;
    snapEyeletToTop(c);
  });

  updateStatusAndScaleWarning();
  renderCutoutList();
  updateSelectedEyeletPanel();
}

// Eyelet placement & nudge helpers
function findTopSurfaceYAtX(poly, targetX, s, cx, cy) {
  let bestY = Infinity;
  const n = poly.length;
  for (let i = 0; i < n; i++) {
    const a = poly[i];
    const b = poly[(i + 1) % n];
    const ax = cx + (a.x - cx) * s;
    const ay = cy + (a.y - cy) * s;
    const bx = cx + (b.x - cx) * s;
    const by = cy + (b.y - cy) * s;

    if ((ax <= targetX && bx >= targetX) || (bx <= targetX && ax >= targetX)) {
      const dx = bx - ax;
      const y = Math.abs(dx) < 1e-6 ? Math.min(ay, by) : ay + ((targetX - ax) / dx) * (by - ay);
      if (y < bestY) bestY = y;
    }
  }
  return bestY;
}

function snapEyeletToTop(c) {
  if (!state.layout || !c?.polygonMm?.length) return;
  const s = state.scalePercent / 100;
  const cx = state.layout.paperWidthMm / 2;
  const cy = state.layout.paperHeightMm / 2;

  // Find topmost points in current scaled coordinates
  let minY = Infinity;
  c.polygonMm.forEach(p => {
    const sy = cy + (p.y - cy) * s;
    if (sy < minY) minY = sy;
  });
  let sumX = 0, count = 0;
  c.polygonMm.forEach(p => {
    const sy = cy + (p.y - cy) * s;
    if (sy <= minY + 1.5) {
      sumX += cx + (p.x - cx) * s;
      count++;
    }
  });
  const topXScaled = count > 0 ? sumX / count : cx + ((c.boundsMm.minX + c.boundsMm.maxX) / 2 - cx) * s;

  // Intersect vertical ray at topXScaled with the actual contour so V-notches (e.g. bells, antlers)
  // place the eyelet firmly touching the real surface instead of floating above the notch!
  const surfaceY = findTopSurfaceYAtX(c.polygonMm, topXScaled, s, cx, cy);
  const attachY = Number.isFinite(surfaceY) ? surfaceY : minY;

  const holeR = (c.eyelet.holeDiameterMm || 3.2) / 2;
  const wall = c.eyelet.wallThicknessMm || 2.0;
  // Hole stays cleanly outside attachY while outer ring overlaps firmly into the cutout by ~0.65 * wall
  const topYScaled = attachY - holeR - Math.max(0.4, wall * 0.35);

  // Convert back to base 100% coordinates
  c.eyelet.x = Math.round((cx + (topXScaled - cx) / s) * 100) / 100;
  c.eyelet.y = Math.round((cy + (topYScaled - cy) / s) * 100) / 100;
}

function getSelectedCutout() {
  return state.cutouts.find(c => c.id === state.selectedId) || null;
}

function setPlaceEyeletMode(active) {
  state.placeEyeletMode = active;
  btnPlaceEyeletMode.classList.toggle("btn-active-mode", active);
  btnPlaceEyeletMode.textContent = active ? "🎯 Click Canvas Now..." : "🎯 Click to Place";
  canvas.style.cursor = active ? "crosshair" : "default";
}

function updateSelectedEyeletPanel() {
  const c = getSelectedCutout();
  if (!c || !state.layout) {
    selectedEyeletCard.classList.add("hidden");
    return;
  }
  selectedEyeletCard.classList.remove("hidden");
  selCutoutName.textContent = c.name;

  const s = state.scalePercent / 100;
  const cx = state.layout.paperWidthMm / 2;
  const cy = state.layout.paperHeightMm / 2;
  selEyeletX.value = (cx + (c.eyelet.x - cx) * s).toFixed(1);
  selEyeletY.value = (cy + (c.eyelet.y - cy) * s).toFixed(1);
}

// Enable / disable / auto-snap all eyelets
btnAllEyeletsOn.addEventListener("click", () => {
  state.cutouts.forEach(c => { c.eyelet.enabled = true; });
  renderCutoutList();
  updateSelectedEyeletPanel();
  renderCanvas();
});

btnAllEyeletsOff.addEventListener("click", () => {
  state.cutouts.forEach(c => { c.eyelet.enabled = false; });
  setPlaceEyeletMode(false);
  renderCutoutList();
  updateSelectedEyeletPanel();
  renderCanvas();
});

btnResnapAllEyelets.addEventListener("click", () => {
  state.cutouts.forEach(c => {
    c._eyeletMoved = false;
    snapEyeletToTop(c);
  });
  updateSelectedEyeletPanel();
  renderCanvas();
});

btnPlaceEyeletMode.addEventListener("click", () => {
  const c = getSelectedCutout();
  if (!c) return;
  if (!c.eyelet.enabled) {
    c.eyelet.enabled = true;
    renderCutoutList();
    renderCanvas();
  }
  setPlaceEyeletMode(!state.placeEyeletMode);
});

btnResetSelectedEyelet.addEventListener("click", () => {
  const c = getSelectedCutout();
  if (!c) return;
  c.eyelet.enabled = true;
  c._eyeletMoved = false;
  snapEyeletToTop(c);
  renderCutoutList();
  updateSelectedEyeletPanel();
  renderCanvas();
});

document.querySelectorAll(".nudge-btn").forEach(btn => {
  btn.addEventListener("click", () => {
    const c = getSelectedCutout();
    if (!c || !state.layout) return;
    c.eyelet.enabled = true;
    c._eyeletMoved = true;
    const s = state.scalePercent / 100;
    const dxMm = parseFloat(btn.dataset.dx);
    const dyMm = parseFloat(btn.dataset.dy);
    c.eyelet.x = Math.round((c.eyelet.x + dxMm / s) * 100) / 100;
    c.eyelet.y = Math.round((c.eyelet.y + dyMm / s) * 100) / 100;
    renderCutoutList();
    updateSelectedEyeletPanel();
    renderCanvas();
  });
});

[selEyeletX, selEyeletY].forEach(inp => {
  inp.addEventListener("change", () => {
    const c = getSelectedCutout();
    if (!c || !state.layout) return;
    const xVal = parseFloat(selEyeletX.value);
    const yVal = parseFloat(selEyeletY.value);
    if (isNaN(xVal) || isNaN(yVal)) return;
    const s = state.scalePercent / 100;
    const cx = state.layout.paperWidthMm / 2;
    const cy = state.layout.paperHeightMm / 2;
    c.eyelet.enabled = true;
    c._eyeletMoved = true;
    c.eyelet.x = Math.round((cx + (xVal - cx) / s) * 100) / 100;
    c.eyelet.y = Math.round((cy + (yVal - cy) / s) * 100) / 100;
    renderCutoutList();
    renderCanvas();
  });
});

function renderCutoutList() {
  cutoutCount.textContent = state.cutouts.length;
  cutoutList.innerHTML = "";

  const s = state.scalePercent / 100;
  state.cutouts.forEach(c => {
    const row = document.createElement("div");
    row.className = "cutout-item" +
      (c.id === state.selectedId ? " selected" : "") +
      (!c.enabled ? " disabled" : "");

    row.innerHTML = `
      <div class="cutout-meta">
        <strong>${c.name}</strong>
        <small>${(c.boundsMm.width * s).toFixed(1)} × ${(c.boundsMm.height * s).toFixed(1)} mm</small>
      </div>
      <div class="cutout-actions">
        <button class="pill-toggle ${c.eyelet.enabled ? "on" : ""}" data-action="eyelet" title="Toggle top hanging eyelet">
          ⭕ Eyelet
        </button>
        <input type="checkbox" ${c.enabled ? "checked" : ""} data-action="enable" title="Include in 3D export" />
      </div>
    `;

    row.addEventListener("click", e => {
      const action = e.target.dataset?.action;
      if (action === "eyelet") {
        e.stopPropagation();
        c.eyelet.enabled = !c.eyelet.enabled;
        state.selectedId = c.id;
        renderCutoutList();
        updateSelectedEyeletPanel();
        renderCanvas();
        return;
      }
      if (action === "enable") {
        e.stopPropagation();
        c.enabled = e.target.checked;
        renderCutoutList();
        updateSelectedEyeletPanel();
        renderCanvas();
        return;
      }
      state.selectedId = c.id;
      renderCutoutList();
      updateSelectedEyeletPanel();
      renderCanvas();
    });

    cutoutList.appendChild(row);
  });
}

// Canvas coordinate helpers (A4 mm <-> Canvas px)
const CANVAS_SCALE = 4; // 4 px per mm => 840 x 1188 internal resolution
function mmToPx(mm) { return mm * CANVAS_SCALE; }
function getCanvasMmFromEvent(e) {
  const rect = canvas.getBoundingClientRect();
  const xPx = (e.clientX - rect.left) * (canvas.width / rect.width);
  const yPx = (e.clientY - rect.top) * (canvas.height / rect.height);
  return { x: xPx / CANVAS_SCALE, y: yPx / CANVAS_SCALE };
}

let checkerPattern = null;
function getCheckerPattern() {
  if (checkerPattern) return checkerPattern;
  const tile = document.createElement("canvas");
  const sz = 12;
  tile.width = sz * 2;
  tile.height = sz * 2;
  const tctx = tile.getContext("2d");
  tctx.fillStyle = "#f1f3f5";
  tctx.fillRect(0, 0, sz * 2, sz * 2);
  tctx.fillStyle = "#cbd2dc";
  tctx.fillRect(0, 0, sz, sz);
  tctx.fillRect(sz, sz, sz, sz);
  checkerPattern = ctx.createPattern(tile, "repeat");
  return checkerPattern;
}

function renderCanvas() {
  if (!state.layout || !state.imageEl) return;

  const L = state.layout;
  const s = state.scalePercent / 100;
  const cx = L.paperWidthMm / 2;
  const cy = L.paperHeightMm / 2;
  const sx = x => cx + (x - cx) * s;
  const sy = y => cy + (y - cy) * s;

  canvas.width = Math.round(L.paperWidthMm * CANVAS_SCALE);
  canvas.height = Math.round(L.paperHeightMm * CANVAS_SCALE);

  // Fill A4 canvas with gray checkerboard so transparent/cutout areas are clearly visible
  ctx.fillStyle = getCheckerPattern();
  ctx.fillRect(0, 0, canvas.width, canvas.height);

  const drawW = L.imageWidthMm * s;
  const drawH = L.imageHeightMm * s;
  const drawX = (L.paperWidthMm - drawW) / 2;
  const drawY = (L.paperHeightMm - drawH) / 2;

  const maskBg = document.getElementById("chkMaskBg").checked;
  const enabledCutouts = state.cutouts.filter(c => c.enabled && c.polygonMm.length >= 3);

  if (maskBg && enabledCutouts.length > 0) {
    // Draw faint ghost of full image outside cutouts, then crisp full-opacity image clipped to detected cutouts
    ctx.save();
    ctx.globalAlpha = 0.22;
    ctx.drawImage(state.imageEl, mmToPx(drawX), mmToPx(drawY), mmToPx(drawW), mmToPx(drawH));
    ctx.restore();

    ctx.save();
    ctx.beginPath();
    enabledCutouts.forEach(c => {
      c.polygonMm.forEach((p, idx) => {
        if (idx === 0) ctx.moveTo(mmToPx(sx(p.x)), mmToPx(sy(p.y)));
        else ctx.lineTo(mmToPx(sx(p.x)), mmToPx(sy(p.y)));
      });
      ctx.closePath();
    });
    ctx.clip();
    ctx.drawImage(state.imageEl, mmToPx(drawX), mmToPx(drawY), mmToPx(drawW), mmToPx(drawH));
    ctx.restore();
  } else {
    // Unmasked image over checkerboard (still shows true PNG transparency as gray squares)
    ctx.drawImage(state.imageEl, mmToPx(drawX), mmToPx(drawY), mmToPx(drawW), mmToPx(drawH));
  }

  // Subtle printable margin guide (red if artwork exceeds A4 margins)
  const clips = drawW > L.paperWidthMm - 8 || drawH > L.paperHeightMm - 8;
  ctx.strokeStyle = clips ? "rgba(239, 68, 68, 0.7)" : "rgba(0,0,0,0.12)";
  ctx.lineWidth = clips ? 2 : 1;
  ctx.setLineDash([6, 6]);
  ctx.strokeRect(
    mmToPx(drawX),
    mmToPx(drawY),
    mmToPx(drawW),
    mmToPx(drawH)
  );
  ctx.setLineDash([]);

  const showContours = document.getElementById("chkShowContours").checked;
  const showMargin = document.getElementById("chkShowMargin").checked;
  const glueMarginMm = parseFloat(document.getElementById("glueMarginMm").value) || 0;

  // Draw cutouts & Phase 2 eyelets
  state.cutouts.forEach(c => {
    const isSel = c.id === state.selectedId;

    if (showContours && c.polygonMm.length >= 3) {
      ctx.beginPath();
      c.polygonMm.forEach((p, idx) => {
        if (idx === 0) ctx.moveTo(mmToPx(sx(p.x)), mmToPx(sy(p.y)));
        else ctx.lineTo(mmToPx(sx(p.x)), mmToPx(sy(p.y)));
      });
      ctx.closePath();

      if (showMargin && Math.abs(glueMarginMm) > 0.05 && c.enabled) {
        ctx.save();
        ctx.strokeStyle = "rgba(34, 197, 94, 0.35)";
        ctx.lineWidth = Math.max(2, Math.abs(glueMarginMm) * 2 * CANVAS_SCALE);
        ctx.stroke();
        ctx.restore();
      }

      ctx.lineWidth = isSel ? 3.5 : 2.0;
      ctx.strokeStyle = !c.enabled ? "rgba(148,163,184,0.6)" : (isSel ? "#06b6d4" : "#16a34a");
      ctx.setLineDash(c.enabled ? [] : [6, 4]);
      ctx.stroke();
      ctx.setLineDash([]);

      // Small badge with cutout number
      const bx = mmToPx(sx(c.boundsMm.minX) + 3);
      const by = mmToPx(sy(c.boundsMm.minY) + 3);
      ctx.fillStyle = isSel ? "#06b6d4" : (c.enabled ? "#16a34a" : "#64748b");
      ctx.beginPath();
      ctx.arc(bx, by, 10, 0, Math.PI * 2);
      ctx.fill();
      ctx.fillStyle = "#fff";
      ctx.font = "bold 11px sans-serif";
      ctx.textAlign = "center";
      ctx.textBaseline = "middle";
      ctx.fillText(String(c.id), bx, by);
    }

    // Draw Phase 2 Eyelet (center scales with cutout, physical hole & wall stay exact mm)
    if (c.enabled && c.eyelet && c.eyelet.enabled) {
      const ex = mmToPx(sx(c.eyelet.x));
      const ey = mmToPx(sy(c.eyelet.y));
      const holeR = mmToPx(c.eyelet.holeDiameterMm / 2);
      const outerR = mmToPx(c.eyelet.holeDiameterMm / 2 + c.eyelet.wallThicknessMm);
      const isHovered = c.id === state.hoveredEyeletId || c.id === state.draggingEyeletId;

      ctx.save();
      ctx.beginPath();
      ctx.arc(ex, ey, outerR, 0, Math.PI * 2);
      ctx.arc(ex, ey, holeR, 0, Math.PI * 2, true);
      ctx.fillStyle = isHovered ? "rgba(6, 182, 212, 0.92)" : (isSel ? "rgba(59, 130, 246, 0.85)" : "rgba(59, 130, 246, 0.6)");
      ctx.fill("evenodd");

      ctx.beginPath();
      ctx.arc(ex, ey, outerR, 0, Math.PI * 2);
      ctx.strokeStyle = isHovered ? "#ffffff" : "#1d4ed8";
      ctx.lineWidth = isHovered ? 3 : 2;
      ctx.stroke();

      // Subtle crosshair grab handle when selected or hovered
      if (isSel || isHovered) {
        ctx.beginPath();
        ctx.strokeStyle = "rgba(255,255,255,0.9)";
        ctx.lineWidth = 1.5;
        ctx.moveTo(ex - 6, ey); ctx.lineTo(ex + 6, ey);
        ctx.moveTo(ex, ey - 6); ctx.lineTo(ex, ey + 6);
        ctx.stroke();
      }
      ctx.restore();
    }
  });
}

// Interactive canvas view zoom (scrollwheel) & pan (right/middle drag)
function applyViewTransform() {
  canvas.style.transform = `translate(${state.viewPanX}px, ${state.viewPanY}px) scale(${state.viewZoom})`;
  zoomReadout.textContent = `${Math.round(state.viewZoom * 100)}%`;
}

function resetViewZoom() {
  state.viewZoom = 1;
  state.viewPanX = 0;
  state.viewPanY = 0;
  applyViewTransform();
}

btnZoomReset.addEventListener("click", resetViewZoom);

canvasStage.addEventListener("wheel", e => {
  if (!state.layout) return;
  e.preventDefault();

  const oldZoom = state.viewZoom;
  const factor = e.deltaY < 0 ? 1.15 : 1 / 1.15;
  const newZoom = Math.min(8, Math.max(0.5, oldZoom * factor));
  if (Math.abs(newZoom - oldZoom) < 1e-4) return;

  // Zoom toward mouse cursor relative to canvas center
  const rect = canvas.getBoundingClientRect();
  const cx = rect.left + rect.width / 2;
  const cy = rect.top + rect.height / 2;
  const dx = e.clientX - cx;
  const dy = e.clientY - cy;
  const ratio = newZoom / oldZoom;

  state.viewPanX -= dx * (ratio - 1);
  state.viewPanY -= dy * (ratio - 1);
  state.viewZoom = newZoom;
  applyViewTransform();
}, { passive: false });

canvasStage.addEventListener("contextmenu", e => {
  if (state.layout) e.preventDefault();
});

canvasStage.addEventListener("mousedown", e => {
  // Middle-click (1) or Right-click (2) starts panning
  if ((e.button === 1 || e.button === 2) && state.layout) {
    e.preventDefault();
    state.panning = true;
    state.panStartX = e.clientX;
    state.panStartY = e.clientY;
    state.panOriginX = state.viewPanX;
    state.panOriginY = state.viewPanY;
    canvasStage.style.cursor = "grabbing";
  }
});

window.addEventListener("mousemove", e => {
  if (!state.panning) return;
  state.viewPanX = state.panOriginX + (e.clientX - state.panStartX);
  state.viewPanY = state.panOriginY + (e.clientY - state.panStartY);
  applyViewTransform();
});

window.addEventListener("mouseup", () => {
  if (state.panning) {
    state.panning = false;
    canvasStage.style.cursor = "default";
  }
});

// Interactive canvas mouse events (click-to-place / select cutout / drag eyelet)
canvas.addEventListener("mousedown", e => {
  if (e.button !== 0) return; // Left-click only; right/middle click pans
  if (!state.cutouts.length || !state.layout) return;
  const pt = getCanvasMmFromEvent(e);
  const s = state.scalePercent / 100;
  const cx = state.layout.paperWidthMm / 2;
  const cy = state.layout.paperHeightMm / 2;

  // 0. Click-to-place mode for selected cutout
  if (state.placeEyeletMode) {
    const sel = getSelectedCutout();
    if (sel) {
      sel.eyelet.enabled = true;
      sel._eyeletMoved = true;
      sel.eyelet.x = Math.round((cx + (pt.x - cx) / s) * 100) / 100;
      sel.eyelet.y = Math.round((cy + (pt.y - cy) / s) * 100) / 100;
      setPlaceEyeletMode(false);
      renderCutoutList();
      updateSelectedEyeletPanel();
      renderCanvas();
    }
    return;
  }

  // 1. Check if clicking an enabled eyelet ring (generous +4.5 mm hit radius)
  for (const c of state.cutouts) {
    if (!c.enabled || !c.eyelet?.enabled) continue;
    const ex = cx + (c.eyelet.x - cx) * s;
    const ey = cy + (c.eyelet.y - cy) * s;
    const hitR = c.eyelet.holeDiameterMm / 2 + c.eyelet.wallThicknessMm + 4.5;
    const d = Math.hypot(pt.x - ex, pt.y - ey);
    if (d <= hitR) {
      state.selectedId = c.id;
      state.draggingEyeletId = c.id;
      canvas.style.cursor = "grabbing";
      renderCutoutList();
      updateSelectedEyeletPanel();
      renderCanvas();
      return;
    }
  }

  // 2. Otherwise select cutout whose scaled bounding box contains click
  for (const c of state.cutouts) {
    const b = c.boundsMm;
    const minX = cx + (b.minX - cx) * s;
    const maxX = cx + (b.maxX - cx) * s;
    const minY = cy + (b.minY - cy) * s;
    const maxY = cy + (b.maxY - cy) * s;
    if (pt.x >= minX && pt.x <= maxX && pt.y >= minY && pt.y <= maxY) {
      state.selectedId = c.id;
      renderCutoutList();
      updateSelectedEyeletPanel();
      renderCanvas();
      return;
    }
  }
});

canvas.addEventListener("mousemove", e => {
  if (state.draggingEyeletId || state.placeEyeletMode || !state.layout) return;
  const pt = getCanvasMmFromEvent(e);
  const s = state.scalePercent / 100;
  const cx = state.layout.paperWidthMm / 2;
  const cy = state.layout.paperHeightMm / 2;

  let found = null;
  for (const c of state.cutouts) {
    if (!c.enabled || !c.eyelet?.enabled) continue;
    const ex = cx + (c.eyelet.x - cx) * s;
    const ey = cy + (c.eyelet.y - cy) * s;
    const hitR = c.eyelet.holeDiameterMm / 2 + c.eyelet.wallThicknessMm + 4.5;
    if (Math.hypot(pt.x - ex, pt.y - ey) <= hitR) {
      found = c.id;
      break;
    }
  }
  if (found !== state.hoveredEyeletId) {
    state.hoveredEyeletId = found;
    canvas.style.cursor = found ? "grab" : "default";
    renderCanvas();
  }
});

window.addEventListener("mousemove", e => {
  if (!state.draggingEyeletId || !state.layout) return;
  const c = state.cutouts.find(x => x.id === state.draggingEyeletId);
  if (!c) return;
  const pt = getCanvasMmFromEvent(e);
  const s = state.scalePercent / 100;
  const cx = state.layout.paperWidthMm / 2;
  const cy = state.layout.paperHeightMm / 2;
  // Store in base 100% coordinates so scaling remains locked 1:1
  c._eyeletMoved = true;
  c.eyelet.x = Math.round((cx + (pt.x - cx) / s) * 100) / 100;
  c.eyelet.y = Math.round((cy + (pt.y - cy) / s) * 100) / 100;
  updateSelectedEyeletPanel();
  renderCanvas();
});

window.addEventListener("mouseup", () => {
  if (state.draggingEyeletId) {
    state.draggingEyeletId = null;
    canvas.style.cursor = "default";
  }
});

// Export helpers
function buildExport3DRequest() {
  const [pw, pd] = document.getElementById("platePreset").value.split("x").map(Number);
  return {
    sessionId: state.sessionId,
    scalePercent: state.scalePercent,
    thicknessMm: parseFloat(document.getElementById("thicknessMm").value) || 0.6,
    glueMarginMm: parseFloat(document.getElementById("glueMarginMm").value) || 0,
    bevelMm: parseFloat(document.getElementById("bevelMm").value) || 0,
    plateWidthMm: pw,
    plateDepthMm: pd,
    partSpacingMm: parseFloat(document.getElementById("partSpacingMm").value) || 4.0,
    autoPack: document.getElementById("chkAutoPack").checked,
    cutouts: state.cutouts.map(c => ({
      id: c.id,
      name: c.name,
      enabled: c.enabled,
      eyelet: c.eyelet
    }))
  };
}

async function downloadPost(url, payload, fallbackName) {
  const res = await fetch(url, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(payload)
  });
  if (!res.ok) {
    alert("Export failed: " + await res.text());
    return;
  }
  const blob = await res.blob();
  const disp = res.headers.get("Content-Disposition") || "";
  const match = disp.match(/filename="?([^";]+)"?/i);
  const fileName = match ? match[1] : fallbackName;

  const a = document.createElement("a");
  a.href = URL.createObjectURL(blob);
  a.download = fileName;
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 5000);
}

btnExport3mf.addEventListener("click", () => {
  if (!state.sessionId) return;
  downloadPost("/api/export/3mf", buildExport3DRequest(), "cutouts_bambu.3mf");
});

btnExportStls.addEventListener("click", () => {
  if (!state.sessionId) return;
  downloadPost("/api/export/stls", buildExport3DRequest(), "cutouts_stls.zip");
});

btnExportPdf.addEventListener("click", () => {
  if (!state.sessionId) return;
  const payload = {
    sessionId: state.sessionId,
    scalePercent: state.scalePercent,
    drawCutoutOutlines: document.getElementById("chkPdfOutlines").checked,
    drawVerificationRuler: document.getElementById("chkPdfRuler").checked,
    calibration: readCalibrationInputs(),
    cutouts: state.cutouts.map(c => ({ id: c.id, enabled: c.enabled }))
  };
  downloadPost("/api/export/pdf", payload, "cutouts_A4_exact.pdf");
});

// Calibration logic
function readCalibrationInputs() {
  return {
    targetSizeMm: 150.0,
    measured2dXMm: parseFloat(document.getElementById("cal2dX").value) || 150.0,
    measured2dYMm: parseFloat(document.getElementById("cal2dY").value) || 150.0,
    measured3dXMm: parseFloat(document.getElementById("cal3dX").value) || 150.0,
    measured3dYMm: parseFloat(document.getElementById("cal3dY").value) || 150.0
  };
}

function updateCalReadout() {
  const c = readCalibrationInputs();
  const sx = (c.measured3dXMm / c.measured2dXMm) * 100;
  const sy = (c.measured3dYMm / c.measured2dYMm) * 100;
  document.getElementById("calReadout").innerHTML =
    `PDF Compensation: <strong>X = ${sx.toFixed(2)}%</strong>, <strong>Y = ${sy.toFixed(2)}%</strong>`;
}

["cal2dX", "cal2dY", "cal3dX", "cal3dY"].forEach(id => {
  document.getElementById(id).addEventListener("input", updateCalReadout);
});

document.getElementById("btnSaveCal").addEventListener("click", async () => {
  const cal = readCalibrationInputs();
  const res = await fetch("/api/calibration", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(cal)
  });
  if (res.ok) {
    state.calibration = await res.json();
    document.getElementById("calSavedMsg").textContent = "✓ Calibration saved to calibration.json";
  }
});

document.getElementById("btnResetCal").addEventListener("click", async () => {
  ["cal2dX", "cal2dY", "cal3dX", "cal3dY"].forEach(id => {
    document.getElementById(id).value = "150.0";
  });
  updateCalReadout();
  document.getElementById("btnSaveCal").click();
});

async function loadCalibration() {
  try {
    const res = await fetch("/api/calibration");
    if (!res.ok) return;
    const cal = await res.json();
    state.calibration = cal;
    document.getElementById("cal2dX").value = cal.measured2dXMm;
    document.getElementById("cal2dY").value = cal.measured2dYMm;
    document.getElementById("cal3dX").value = cal.measured3dXMm;
    document.getElementById("cal3dY").value = cal.measured3dYMm;
    updateCalReadout();
  } catch { }
}

loadCalibration();

// Optional URL query params (e.g. ?example=1&tab=3d&eyelets=1)
(() => {
  const params = new URLSearchParams(window.location.search);
  const tab = params.get("tab");
  if (tab) {
    const btn = document.querySelector(`.tab[data-tab="${tab}"]`);
    if (btn) btn.click();
  }
  if (params.get("example") === "1") {
    loadExampleImage(params.get("eyelets") === "1");
  }
})();
