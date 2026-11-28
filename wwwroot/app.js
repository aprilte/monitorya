const formatOptions = {
  numeric: [["decimal", "10進数"], ["grouped", "10進（桁区切り）"], ["hex", "16進数"]],
  all: [["decimal", "10進数"], ["grouped", "10進（桁区切り）"], ["hex", "16進数"], ["lamp", "ON/OFFランプ"], ["string", "文字列"]]
};
const dataTypes = [["INT16", "INT16"], ["UINT16", "UINT16"], ["INT32", "INT32"], ["UINT32", "UINT32"], ["FLOAT32", "FLOAT32"], ["BIT", "BIT"], ["STRING8", "文字列（8ワード）"]];
const colors = ["#1e88e5", "#f57c00", "#43a047", "#8e24aa", "#00acc1", "#e53935", "#6d4c41", "#546e7a"];
const main = document.querySelector("#main-content");
const sidebar = document.querySelector("#settings-sidebar");
const toast = document.querySelector("#toast");
let config;
let savedConfig;
let live;
let history = [];
let selectedPlcId;
let graphStart = 0;
let followLatest = true;
let toastTimer;
let currentRoute;

function esc(value) {
  return String(value ?? "").replace(/[&<>"']/g, character => ({
    "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;"
  })[character]);
}

function optionList(items, selected) {
  return items.map(([value, label]) => `<option value="${esc(value)}"${value === selected ? " selected" : ""}>${esc(label)}</option>`).join("");
}

async function request(path, options = {}) {
  const response = await fetch(path, {
    headers: { "Content-Type": "application/json", ...(options.headers || {}) },
    ...options
  });
  if (!response.ok) {
    const body = await response.json().catch(() => ({}));
    const messages = body.errors ? Object.values(body.errors).flat() : [body.title || `HTTP ${response.status}`];
    throw new Error(messages.join(" "));
  }
  return response.json();
}

function notify(message, error = false) {
  toast.textContent = message;
  toast.classList.toggle("error", error);
  toast.classList.add("show");
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => toast.classList.remove("show"), 3200);
}

function route() {
  const parts = location.hash.replace(/^#\/?/, "").split("/");
  if (parts[0] === "settings") return { view: "settings", section: parts[1] || "plc" };
  if (parts[0] === "graph") return { view: "graph" };
  return { view: "monitor" };
}

function setNavigation(routeInfo) {
  sidebar.hidden = routeInfo.view !== "settings";
  document.querySelectorAll(".topnav a").forEach(link => link.classList.toggle("active", link.dataset.view === routeInfo.view));
  document.querySelectorAll(".sidebar a").forEach(link => link.classList.toggle("active", link.dataset.section === routeInfo.section));
}

function pageTitle(title, subtitle, extra = "") {
  return `<div class="page-title"><div><h1>${esc(title)}</h1><div class="subtitle">${esc(subtitle)}</div></div>${extra}</div>`;
}

function footer(section) {
  return `<div class="page-footer"><button class="button" data-action="cancel" data-section="${section}">キャンセル</button><button class="button primary" data-action="save" data-section="${section}">保存</button></div>`;
}

function selectedPlc() {
  return config.plcs.find(plc => plc.id === selectedPlcId) || config.plcs[0];
}

function renderPlcSettings() {
  if (!config.plcs.length) selectedPlcId = null;
  const plc = selectedPlc();
  const list = config.plcs.map(item => `
    <button class="plc-select${plc?.id === item.id ? " active" : ""}" data-action="select-plc" data-id="${esc(item.id)}">
      <span><span class="dot"></span><b>${esc(item.name)}</b><span class="plc-secondary">${esc(item.ipAddress)}</span></span>
      <span class="note">${item.readRanges.length}枠</span>
    </button>`).join("");
  const rows = Array.from({ length: 8 }, (_, index) => {
    const range = plc?.readRanges[index];
    const end = range ? endAddress(range.deviceType, range.startAddress, range.wordCount) : "—";
    const disabled = !range;
    return `<tr class="${disabled ? "disabled-row" : ""}" data-range-row="${index}">
      <td>${index + 1}</td>
      <td><input type="checkbox" class="range-enabled" aria-label="${index + 1}枠を有効化"${range ? " checked" : ""}></td>
      <td><select class="cell-select range-type"${disabled ? " disabled" : ""}>${optionList([["D", "D（データ）"], ["W", "W（リンク）"]], range?.deviceType || "D")}</select></td>
      <td><input class="cell-input range-start" value="${esc(range?.startAddress || "")}" placeholder="D1000"${disabled ? " disabled" : ""}></td>
      <td><input class="cell-input range-count" type="number" min="1" max="500" value="${range?.wordCount || ""}" placeholder="1〜500"${disabled ? " disabled" : ""}></td>
      <td><input class="cell-input" value="${esc(end)}" readonly tabindex="-1"></td>
      <td><span class="tag neutral">${range ? `${range.wordCount} / 500` : "—"}</span></td>
      <td><span class="tag ${range ? "ok" : "neutral"}">${range ? "正常" : "未使用"}</span></td>
    </tr>`;
  }).join("");
  main.innerHTML = `<section class="page">
    ${pageTitle("PLC・読取範囲の設定", "PLCごとに読取範囲を最大8枠まで登録します（1枠あたり最大500ワード）。")}
    <div class="settings-layout">
      <div class="card plc-list">
        <div class="card-heading"><h2>登録PLC</h2><button class="button small primary push" data-action="add-plc">＋ 追加</button></div>
        ${list || `<div class="empty">PLCを追加してください。</div>`}
      </div>
      <div class="plc-edit">
        <div class="card">
          <div class="card-heading"><h2>接続設定</h2><span class="tag ok">疑似PLCで動作</span>${plc ? `<button class="button small danger push" data-action="remove-plc">PLCを削除</button>` : ""}</div>
          ${plc ? `<div class="form-row">
            <div class="field"><label for="plc-name">PLC名</label><input id="plc-name" value="${esc(plc.name)}"></div>
            <div class="field"><label for="plc-ip">IPアドレス</label><input id="plc-ip" value="${esc(plc.ipAddress)}"></div>
            <div class="note">実PLCとの通信は未接続です。IPは設定保存用です。</div>
          </div>` : `<div class="empty">登録PLCがありません。</div>`}
        </div>
        <div class="card ranges-card">
          <div class="card-heading"><h2>読取範囲</h2><span class="tag">使用 ${plc?.readRanges.length || 0} / 8枠</span><span class="note">1 PLCあたり最大4,000ワード</span></div>
          ${plc ? `<div class="table-wrap"><table class="range-table">
            <thead><tr><th>枠</th><th>有効</th><th>デバイス種別</th><th>先頭アドレス</th><th>ワード数（1〜500）</th><th>終了アドレス（自動）</th><th>使用量</th><th>状態</th></tr></thead>
            <tbody>${rows}</tbody>
          </table></div>` : `<div class="empty">PLCを追加して読取範囲を登録してください。</div>`}
          <div id="plc-error" class="validation"></div>
        </div>
        ${footer("plc")}
      </div>
    </div>
  </section>`;
}

function renderDisplaySettings() {
  const plcOptions = config.plcs.map(plc => [plc.id, plc.name]);
  const rows = config.displayDevices.map(device => `<tr data-device-id="${esc(device.id)}">
    <td><input class="cell-input" data-field="name" value="${esc(device.name)}"></td>
    <td><select class="cell-select" data-field="plcId">${optionList(plcOptions, device.plcId)}</select></td>
    <td><input class="cell-input" data-field="address" value="${esc(device.address)}" placeholder="D1000"></td>
    <td><select class="cell-select" data-field="dataType">${optionList(dataTypes, device.dataType)}</select></td>
    <td><select class="cell-select" data-field="format">${optionList(formatOptions.all, device.format)}</select></td>
    <td><input class="cell-input" data-field="precision" type="number" min="0" max="6" value="${device.precision}"${["BIT", "STRING8"].includes(device.dataType) ? " disabled" : ""}></td>
    <td><input class="cell-input" data-field="scale" type="number" min="0.000001" step="any" value="${device.scale}"${["BIT", "STRING8"].includes(device.dataType) ? " disabled" : ""}></td>
    <td><input class="cell-input" data-field="unit" value="${esc(device.unit)}"></td>
    <td><button class="button small danger" data-action="remove-device" data-id="${esc(device.id)}">削除</button></td>
  </tr>`).join("");
  main.innerHTML = `<section class="page">
    ${pageTitle("表示デバイスの設定", "モニター画面に表示するデバイスと表示形式を登録します。読取範囲外の設定は保存できません。")}
    <div class="card">
      <div class="card-heading"><h2>登録デバイス</h2><span class="tag">${config.displayDevices.length}件</span><button class="button small primary push" data-action="add-device">＋ 追加</button></div>
      <div class="table-wrap"><table class="config-table"><thead><tr>
        <th>表示名</th><th>PLC</th><th>デバイス</th><th>データ型</th><th>表示形式</th><th>小数桁</th><th>倍率</th><th>単位</th><th>削除</th>
      </tr></thead><tbody>${rows || `<tr><td colspan="10" class="empty">表示デバイスがありません。</td></tr>`}</tbody></table></div>
      <div id="display-error" class="validation"></div>
    </div>
    <div class="card">
      <div class="card-heading"><h2>プレビュー</h2><span class="note">現在値で表示</span></div>
      <div id="display-preview" class="grid-4">${config.displayDevices.slice(0, 4).map(device => deviceTile(device)).join("") || `<div class="empty">表示デバイスを追加してください。</div>`}</div>
    </div>
    ${footer("display")}
  </section>`;
}

function deviceTile(device) {
  const raw = live?.values?.[device.id];
  return `<article class="tile"><div class="tile-title">${esc(device.name)} <span class="note">${esc(plcName(device.plcId))} ${esc(device.address)}</span></div>
    ${device.dataType === "BIT" ? `<div class="lamp${raw ? " on" : ""}"><span class="lamp-dot"></span>${raw ? "ON" : "OFF"}</div>` :
      `<div class="tile-value">${esc(formatValue(raw, device))}${device.unit ? `<span class="tile-unit">${esc(device.unit)}</span>` : ""}</div>`}</article>`;
}

function renderGraphSettings() {
  const rows = config.graphSeries.map(series => `<tr data-series-id="${esc(series.id)}">
    <td><input class="cell-input" data-field="name" value="${esc(series.name)}"></td>
    <td><select class="cell-select" data-field="plcId">${optionList(config.plcs.map(plc => [plc.id, plc.name]), series.plcId)}</select></td>
    <td><input class="cell-input" data-field="address" value="${esc(series.address)}"></td>
    <td><select class="cell-select" data-field="dataType">${optionList(dataTypes.filter(([value]) => value !== "STRING8"), series.dataType)}</select></td>
    <td><input class="cell-input" data-field="precision" type="number" min="0" max="6" value="${series.precision}"${series.dataType === "BIT" ? " disabled" : ""}></td>
    <td><input class="cell-input" data-field="scale" type="number" min="0.000001" step="any" value="${series.scale}"${series.dataType === "BIT" ? " disabled" : ""}></td>
    <td><input class="cell-input" data-field="unit" value="${esc(series.unit)}"></td>
    <td><input class="color-input" data-field="color" type="color" value="${esc(series.color)}" aria-label="線色"></td>
    <td><button class="button small danger" data-action="remove-series" data-id="${esc(series.id)}">削除</button></td>
  </tr>`).join("");
  const durationMs = config.graph.intervalMs * config.graph.displayCount;
  main.innerHTML = `<section class="page">
    ${pageTitle("グラフデバイスの設定", "グラフ系列、収集周期、表示する履歴数を設定します。単位が異なる系列は別パネルで描画します。")}
    <div class="card">
      <h2>収集・表示条件</h2>
      <div class="form-row">
        <div class="field"><label for="graph-interval">収集周期（ms）</label><input id="graph-interval" type="number" min="100" max="60000" step="100" value="${config.graph.intervalMs}"></div>
        <div class="field"><label for="graph-count">表示数（周期数）</label><input id="graph-count" type="number" min="1" max="5000" value="${config.graph.displayCount}"></div>
        <div class="note">初期値1000周期 / 最大5000周期<br>表示幅を超えた過去データは横スクロールで表示します。</div>
        <div class="field push"><label>表示時間（自動計算）</label><input readonly value="${config.graph.displayCount}周期 × ${config.graph.intervalMs}ms ＝ ${durationLabel(durationMs)}"></div>
      </div>
    </div>
    <div class="card">
      <div class="card-heading"><h2>グラフ系列</h2><span class="tag">${config.graphSeries.length}系列</span><button class="button small primary push" data-action="add-series">＋ 追加</button></div>
      <div class="table-wrap"><table class="graph-config-table"><thead><tr>
        <th>系列名</th><th>PLC</th><th>デバイス</th><th>データ型</th><th>小数桁</th><th>倍率</th><th>単位</th><th>線色</th><th>削除</th>
      </tr></thead><tbody>${rows || `<tr><td colspan="9" class="empty">グラフ系列がありません。</td></tr>`}</tbody></table></div>
      <div id="graph-settings-error" class="validation"></div>
    </div>
    ${footer("graph")}
  </section>`;
}

function renderMonitor() {
  const devices = config.displayDevices.map(device => deviceTile(device)).join("");
  const statuses = live?.plcStatuses || [];
  const rows = statuses.map(plc => `<tr><td>${esc(plc.name)}</td><td>${esc(plc.ipAddress)}</td><td><span class="tag ok">${esc(plc.status)}</span></td>
    <td>${plc.activeRanges} / 8</td><td>—</td><td>${new Date(plc.lastUpdated).toLocaleTimeString("ja-JP")}</td></tr>`).join("");
  main.innerHTML = `<section class="page">
    ${pageTitle("モニター", "表示デバイスの現在値をシミュレーターからリアルタイム表示しています。", `<div class="push note">最終更新 ${live ? new Date(live.updatedAt).toLocaleTimeString("ja-JP") : "—"}</div>`)}
    <div class="grid-4">${devices || `<div class="card empty">設定画面から表示デバイスを登録してください。</div>`}</div>
    <div class="card monitor-status">
      <div class="card-heading"><h2>通信状態</h2><span class="tag ok">全PLCは疑似データ</span></div>
      <div class="table-wrap"><table><thead><tr><th>PLC</th><th>IPアドレス</th><th>状態</th><th>読取枠</th><th>応答時間</th><th>最終更新</th></tr></thead>
      <tbody>${rows || `<tr><td colspan="6" class="empty">PLCが登録されていません。</td></tr>`}</tbody></table></div>
    </div>
  </section>`;
}

function renderGraph() {
  const count = config.graph.displayCount;
  const viewport = Math.min(1000, count);
  const recent = history.slice(-count);
  const maxStart = Math.max(0, recent.length - viewport);
  if (followLatest) graphStart = maxStart;
  graphStart = Math.min(graphStart, maxStart);
  const shown = recent.slice(graphStart, graphStart + viewport);
  const legend = config.graphSeries.map(series => {
    const value = shown.length ? shown[shown.length - 1].values[series.id] : undefined;
    return `<span class="legend-item"><i class="legend-swatch" style="background:${esc(series.color)}"></i>${esc(series.name)}${series.unit ? ` [${esc(series.unit)}]` : ""}<b>${Number.isFinite(value) ? formatNumber(value, series.precision) : "—"}</b></span>`;
  }).join("");
  main.innerHTML = `<section class="page">
    <div class="page-title">
      <div><h1>グラフ</h1><div class="subtitle">収集周期 ${config.graph.intervalMs} ms ／ 表示数 ${count} 周期（初期値1000・最大5000）</div></div>
      <div class="graph-toolbar">
        <div class="field"><label for="chart-count">表示数（1〜5000）</label><input id="chart-count" type="number" min="1" max="5000" value="${count}"></div>
        <button class="button${followLatest ? " primary" : ""}" data-action="toggle-follow">${followLatest ? "● 最新に追従" : "最新に追従"}</button>
      </div>
    </div>
    <div class="card chart-card">
      <div class="chart-legend">${legend || `<span class="note">グラフ系列を設定してください。</span>`}</div>
      <canvas id="chart" aria-label="グラフの履歴"></canvas>
      <input id="chart-scroll" class="chart-scroll" type="range" min="0" max="${maxStart}" value="${graphStart}" aria-label="グラフの過去データを横スクロール">
      <div class="chart-meta"><span>過去</span><span>表示 ${shown.length} 周期 / 最大 ${count} 周期 — 横スクロールで履歴を表示</span><span>最新 ${shown.length ? new Date(shown[shown.length - 1].timestamp).toLocaleTimeString("ja-JP") : "—"}</span></div>
    </div>
  </section>`;
  drawChart(shown, config.graphSeries);
}

function drawChart(points, series) {
  const canvas = document.querySelector("#chart");
  if (!canvas) return;
  const groups = new Map();
  for (const item of series) {
    const key = item.dataType === "BIT" ? "状態" : (item.unit || "数値");
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push(item);
  }
  const groupEntries = [...groups.entries()];
  const cssWidth = Math.max(300, canvas.clientWidth);
  const panelHeight = 170;
  const height = Math.max(panelHeight, groupEntries.length * panelHeight);
  const ratio = window.devicePixelRatio || 1;
  canvas.width = cssWidth * ratio;
  canvas.height = height * ratio;
  canvas.style.height = `${height}px`;
  const context = canvas.getContext("2d");
  context.scale(ratio, ratio);
  context.font = "11px 'Yu Gothic UI', Meiryo, sans-serif";
  context.lineWidth = 1;
  groupEntries.forEach(([unit, group], groupIndex) => {
    const top = groupIndex * panelHeight;
    const left = 54, right = cssWidth - 14, plotTop = top + 18, plotBottom = top + 135;
    context.fillStyle = "#56616e";
    context.fillText(unit, 4, top + 12);
    for (let tick = 0; tick <= 4; tick++) {
      const y = plotTop + (plotBottom - plotTop) * tick / 4;
      context.strokeStyle = "#e8ecf1";
      context.beginPath(); context.moveTo(left, y); context.lineTo(right, y); context.stroke();
    }
    context.strokeStyle = "#d5dbe3";
    context.strokeRect(left, plotTop, right - left, plotBottom - plotTop);
    const groupValues = group.flatMap(item => points.map(point => point.values[item.id]).filter(Number.isFinite));
    if (!groupValues.length) return;
    let minimum = groupValues.length ? Math.min(...groupValues) : 0;
    let maximum = groupValues.length ? Math.max(...groupValues) : 1;
    if (group.every(item => item.dataType === "BIT")) { minimum = 0; maximum = 1; }
    if (minimum === maximum) { minimum -= 1; maximum += 1; }
    const padding = group.every(item => item.dataType === "BIT") ? 0 : (maximum - minimum) * 0.08;
    minimum -= padding; maximum += padding;
    context.fillStyle = "#56616e";
    context.fillText(formatNumber(maximum, group[0].precision), 4, plotTop + 4);
    context.fillText(formatNumber(minimum, group[0].precision), 4, plotBottom);
    for (const item of group) {
      const values = points.map(point => point.values[item.id]);
      if (!values.some(Number.isFinite)) continue;
      context.strokeStyle = item.color;
      context.lineWidth = 1.5;
      context.beginPath();
      let started = false;
      points.forEach((point, index) => {
        const value = point.values[item.id];
        if (!Number.isFinite(value)) { started = false; return; }
        const x = left + (right - left) * index / Math.max(1, points.length - 1);
        const y = plotBottom - (value - minimum) / (maximum - minimum) * (plotBottom - plotTop);
        if (!started) { context.moveTo(x, y); started = true; }
        else context.lineTo(x, y);
      });
      context.stroke();
    }
    if (groupIndex === groupEntries.length - 1 && points.length) {
      context.fillStyle = "#56616e";
      context.textAlign = "center";
      for (let tick = 0; tick <= 4; tick++) {
        const index = Math.round((points.length - 1) * tick / 4);
        const x = left + (right - left) * tick / 4;
        const time = new Date(points[index].timestamp).toLocaleTimeString("ja-JP", { hour: "2-digit", minute: "2-digit", second: "2-digit" });
        context.fillText(time, x, top + 157);
      }
      context.textAlign = "left";
    }
  });
  if (!points.length) {
    context.fillStyle = "#6b7785";
    context.textAlign = "center";
    context.fillText("サンプルを収集中です。少し待つとグラフが表示されます。", cssWidth / 2, 85);
    context.textAlign = "left";
  }
}

function endAddress(type, startAddress, count) {
  if (!count || count < 1) return "—";
  const match = /^([DW])([0-9a-f]+)$/i.exec(startAddress || "");
  if (!match) return "—";
  const number = Number.parseInt(match[2], match[1].toUpperCase() === "W" ? 16 : 10);
  if (!Number.isSafeInteger(number)) return "—";
  const end = number + Number(count) - 1;
  return `${match[1].toUpperCase()}${match[1].toUpperCase() === "W" ? end.toString(16).toUpperCase().padStart(4, "0") : end}`;
}

function formatValue(value, device) {
  if (value === undefined || value === null || typeof value === "string") return value ?? "—";
  return formatNumber(Number(value) * Number(device.scale || 1), device.precision || 0, device.format === "grouped", device.format === "hex");
}

function formatNumber(value, precision = 0, grouped = false, hex = false) {
  if (!Number.isFinite(value)) return "—";
  if (hex) return `0x${Math.max(0, Math.round(value)).toString(16).toUpperCase().padStart(4, "0")}`;
  return new Intl.NumberFormat("ja-JP", { minimumFractionDigits: precision, maximumFractionDigits: precision, useGrouping: grouped }).format(value);
}

function plcName(id) {
  return config.plcs.find(plc => plc.id === id)?.name || "未登録PLC";
}

function durationLabel(milliseconds) {
  const seconds = Math.round(milliseconds / 1000);
  if (seconds < 60) return `${seconds}秒`;
  const minutes = Math.floor(seconds / 60);
  return seconds % 60 ? `${minutes}分${seconds % 60}秒` : `${minutes}分`;
}

function render() {
  if (!config) return;
  currentRoute = route();
  setNavigation(currentRoute);
  if (currentRoute.view === "graph") renderGraph();
  else if (currentRoute.view === "settings" && currentRoute.section === "display") renderDisplaySettings();
  else if (currentRoute.view === "settings" && currentRoute.section === "graph") renderGraphSettings();
  else if (currentRoute.view === "settings") renderPlcSettings();
  else renderMonitor();
}

function formConfig(section) {
  const next = structuredClone(config);
  if (section === "plc") {
    const plc = next.plcs.find(item => item.id === selectedPlcId);
    if (plc) {
      plc.name = document.querySelector("#plc-name").value.trim();
      plc.ipAddress = document.querySelector("#plc-ip").value.trim();
      plc.readRanges = [...document.querySelectorAll("[data-range-row]")].flatMap(row => {
        if (!row.querySelector(".range-enabled").checked) return [];
        return [{
          deviceType: row.querySelector(".range-type").value,
          startAddress: row.querySelector(".range-start").value.trim(),
          wordCount: Number(row.querySelector(".range-count").value)
        }];
      });
    }
  } else if (section === "display") {
    for (const row of document.querySelectorAll("[data-device-id]")) {
      const item = next.displayDevices.find(device => device.id === row.dataset.deviceId);
      for (const input of row.querySelectorAll("[data-field]")) {
        if (input.dataset.field === "precision") item.precision = Number(input.value);
        else if (input.dataset.field === "scale") item.scale = Number(input.value);
        else item[input.dataset.field] = input.value;
      }
    }
  } else if (section === "graph") {
    next.graph.intervalMs = Number(document.querySelector("#graph-interval").value);
    next.graph.displayCount = Number(document.querySelector("#graph-count").value);
    for (const row of document.querySelectorAll("[data-series-id]")) {
      const item = next.graphSeries.find(series => series.id === row.dataset.seriesId);
      for (const input of row.querySelectorAll("[data-field]")) {
        if (input.dataset.field === "precision") item.precision = Number(input.value);
        else if (input.dataset.field === "scale") item.scale = Number(input.value);
        else item[input.dataset.field] = input.value;
      }
    }
  }
  return next;
}

async function saveSection(section) {
  const validation = document.querySelector(`#${section === "plc" ? "plc" : section === "display" ? "display" : "graph-settings"}-error`);
  try {
    const next = formConfig(section);
    config = await request("/api/config", { method: "PUT", body: JSON.stringify(next) });
    savedConfig = structuredClone(config);
    if (validation) validation.textContent = "";
    notify("設定を保存しました。");
    await refreshData();
    render();
  } catch (error) {
    if (validation) validation.textContent = error.message;
    notify(error.message, true);
  }
}

async function refreshData() {
  const [nextLive, nextHistory] = await Promise.all([
    request("/api/live"),
    request(`/api/history?limit=${config.graph.displayCount}`)
  ]);
  live = nextLive;
  history = nextHistory;
  document.querySelector("#header-time").textContent = new Date(live.updatedAt).toLocaleTimeString("ja-JP");
}

function newId() {
  return crypto.randomUUID();
}

function addDevice() {
  const plc = config.plcs.find(item => item.readRanges.length) || config.plcs[0];
  if (!plc) return notify("先にPLCと読取範囲を登録してください。", true);
  config.displayDevices.push({ id: newId(), name: "新しい表示項目", plcId: plc.id, address: plc.readRanges[0]?.startAddress || "", dataType: "INT16", format: "decimal", precision: 0, scale: 1, unit: "" });
  render();
}

function addSeries() {
  const plc = config.plcs.find(item => item.readRanges.length) || config.plcs[0];
  if (!plc) return notify("先にPLCと読取範囲を登録してください。", true);
  config.graphSeries.push({ id: newId(), name: "新しい系列", plcId: plc.id, address: plc.readRanges[0]?.startAddress || "", dataType: "INT16", precision: 0, scale: 1, unit: "", color: colors[config.graphSeries.length % colors.length] });
  render();
}

document.addEventListener("click", async event => {
  const actionElement = event.target.closest("[data-action]");
  if (!actionElement) return;
  const { action, id, section } = actionElement.dataset;
  if (action === "save") return saveSection(section);
  if (action === "cancel") {
    config = structuredClone(savedConfig);
    selectedPlcId = config.plcs.some(plc => plc.id === selectedPlcId) ? selectedPlcId : config.plcs[0]?.id;
    render(); return;
  }
  if (action === "select-plc") { selectedPlcId = id; render(); return; }
  if (action === "add-plc") {
    const plc = { id: newId(), name: `PLC-${String(config.plcs.length + 1).padStart(2, "0")}`, ipAddress: "127.0.0.1", readRanges: [] };
    config.plcs.push(plc); selectedPlcId = plc.id; render(); return;
  }
  if (action === "remove-plc") {
    if (config.displayDevices.some(item => item.plcId === selectedPlcId) || config.graphSeries.some(item => item.plcId === selectedPlcId)) {
      notify("このPLCを使用中のデバイスまたはグラフ系列を先に削除してください。", true); return;
    }
    config.plcs = config.plcs.filter(item => item.id !== selectedPlcId);
    selectedPlcId = config.plcs[0]?.id; render(); return;
  }
  if (action === "add-device") { addDevice(); return; }
  if (action === "add-series") { addSeries(); return; }
  if (action === "remove-device") { config.displayDevices = config.displayDevices.filter(item => item.id !== id); render(); return; }
  if (action === "remove-series") { config.graphSeries = config.graphSeries.filter(item => item.id !== id); render(); return; }
  if (action === "toggle-follow") { followLatest = !followLatest; render(); }
});

document.addEventListener("change", event => {
  if (event.target.matches(".range-enabled")) {
    const row = event.target.closest("[data-range-row]");
    row.querySelectorAll(".range-type, .range-start, .range-count").forEach(input => { input.disabled = !event.target.checked; });
    row.classList.toggle("disabled-row", !event.target.checked);
  }
  if (event.target.matches(".range-type, .range-start, .range-count")) {
    const row = event.target.closest("[data-range-row]");
    const endCell = row.querySelector('td:nth-child(6) input');
    endCell.value = endAddress(row.querySelector(".range-type").value, row.querySelector(".range-start").value, row.querySelector(".range-count").value);
  }
  if (event.target.matches('[data-field="dataType"]')) {
    const row = event.target.closest("tr");
    const format = row.querySelector('[data-field="format"]');
    const precision = row.querySelector('[data-field="precision"]');
    const scale = row.querySelector('[data-field="scale"]');
    if (format) {
      if (event.target.value === "BIT") format.value = "lamp";
      else if (event.target.value === "STRING8") format.value = "string";
      else if (format.value === "lamp" || format.value === "string") format.value = "decimal";
    }
    if (precision) precision.disabled = ["BIT", "STRING8"].includes(event.target.value);
    if (scale) scale.disabled = ["BIT", "STRING8"].includes(event.target.value);
  }
  if (event.target.id === "chart-scroll") {
    graphStart = Number(event.target.value);
    followLatest = graphStart >= Number(event.target.max);
    renderGraph();
  }
  if (event.target.id === "chart-count") {
    const count = Math.max(1, Math.min(5000, Number(event.target.value) || 1000));
    const next = structuredClone(config);
    next.graph.displayCount = count;
    request("/api/config", { method: "PUT", body: JSON.stringify(next) })
      .then(async updated => {
        config = updated;
        savedConfig = structuredClone(updated);
        graphStart = 0;
        followLatest = true;
        await refreshData();
        renderGraph();
      })
      .catch(error => { notify(error.message, true); renderGraph(); });
  }
});

window.addEventListener("hashchange", render);
window.addEventListener("resize", () => { if (currentRoute?.view === "graph") drawChart(history.slice(graphStart, graphStart + Math.min(1000, config.graph.displayCount)), config.graphSeries); });

async function start() {
  try {
    config = await request("/api/config");
    savedConfig = structuredClone(config);
    selectedPlcId = config.plcs[0]?.id;
    await refreshData();
    if (!location.hash) location.hash = "#monitor";
    render();
    setInterval(async () => {
      try {
        await refreshData();
        if (currentRoute?.view === "monitor") renderMonitor();
        if (currentRoute?.view === "graph") {
          if (followLatest) graphStart = Math.max(0, history.length - Math.min(1000, config.graph.displayCount));
          renderGraph();
        }
        if (currentRoute?.view === "settings" && currentRoute.section === "display") {
          const preview = document.querySelector("#display-preview");
          if (preview) preview.innerHTML = config.displayDevices.slice(0, 4).map(device => deviceTile(device)).join("");
        }
      } catch (error) {
        notify(`データの更新に失敗しました: ${error.message}`, true);
      }
    }, 1000);
  } catch (error) {
    main.innerHTML = `<section class="page"><div class="card"><h1>アプリを起動できません</h1><p>${esc(error.message)}</p></div></section>`;
  }
}

start();
