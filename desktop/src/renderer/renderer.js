'use strict';

(function () {
  const api = window.blackboxApi;
  if (api && api.platform === 'darwin') {
    document.body.classList.add('is-mac');
  }

  const state = {
    theme: 'light',
    history: [],
    latestReport: null,
    activeScenario: 'live',
    gpuStressActive: false
  };

  // =========================================================================
  // Real WebGL2 Hardware-Accelerated GPU Shader Stress Engine (FR-03.3)
  // =========================================================================
  const gpuEngine = (() => {
    const canvas = document.getElementById('gpuStressCanvas');
    let gl = null;
    let program = null;
    let uTimeLoc = null;
    let rafId = null;
    let dispatches = 0;
    let startMs = 0;
    let errors = 0;
    let rendererInfo = 'WebGL2 Hardware GPU';

    function init() {
      if (gl) return true;
      gl = canvas.getContext('webgl2', { powerPreference: 'high-performance', antialias: false });
      if (!gl) return false;

      canvas.addEventListener('webglcontextlost', (e) => {
        e.preventDefault();
        errors++;
        report();
      });

      const dbg = gl.getExtension('WEBGL_debug_renderer_info');
      if (dbg) {
        rendererInfo = gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL) || rendererInfo;
      }

      const vsSrc = `#version 300 es
        const vec2 pos[4] = vec2[](vec2(-1,-1), vec2(1,-1), vec2(-1,1), vec2(1,1));
        void main() { gl_Position = vec4(pos[gl_VertexID], 0.0, 1.0); }`;

      const fsSrc = `#version 300 es
        precision highp float;
        uniform float uTime;
        out vec4 fragColor;
        void main() {
          vec4 v = vec4(gl_FragCoord.xy * 0.001, uTime * 0.01, 1.0);
          vec4 c = vec4(1.00013, 0.99987, 1.00029, 0.99971);
          for (int i = 0; i < 220; i++) {
            v = v * c + vec4(0.001, -0.001, 0.002, -0.002);
            v = sin(v) * cos(v) + v * 0.5;
          }
          fragColor = vec4(abs(v.xyz), 1.0);
        }`;

      const compile = (type, src) => {
        const s = gl.createShader(type);
        gl.shaderSource(s, src);
        gl.compileShader(s);
        return s;
      };
      program = gl.createProgram();
      gl.attachShader(program, compile(gl.VERTEX_SHADER, vsSrc));
      gl.attachShader(program, compile(gl.FRAGMENT_SHADER, fsSrc));
      gl.linkProgram(program);
      uTimeLoc = gl.getUniformLocation(program, 'uTime');
      return true;
    }

    function report() {
      const sec = Math.max(0.2, (Date.now() - startMs) / 1000);
      api.reportGpuMetrics({
        dispatchesPerSec: state.gpuStressActive ? dispatches / sec : 0,
        errors,
        rendererInfo
      });
    }

    function loop(t) {
      if (!state.gpuStressActive || !gl) return;
      gl.viewport(0, 0, canvas.width, canvas.height);
      gl.useProgram(program);
      gl.uniform1f(uTimeLoc, t * 0.001);
      // 4 heavy fullscreen compute draws per frame
      for (let i = 0; i < 4; i++) {
        gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
        dispatches++;
      }
      gl.flush();
      if (dispatches % 12 === 0) report();
      rafId = requestAnimationFrame(loop);
    }

    return {
      sync(running) {
        if (running && !state.gpuStressActive) {
          state.gpuStressActive = true;
          dispatches = 0;
          startMs = Date.now();
          if (init()) {
            report();
            rafId = requestAnimationFrame(loop);
          } else {
            errors++;
            report();
          }
        } else if (!running && state.gpuStressActive) {
          state.gpuStressActive = false;
          if (rafId) cancelAnimationFrame(rafId);
          rafId = null;
          report();
        }
      }
    };
  })();

  // =========================================================================
  // Built-in SRS Heuristics Scenario Simulator (for Verification/Training)
  // =========================================================================
  const DEMO_SCENARIOS = {
    thermal: {
      severity: 'critical',
      badge: 'THERMAL PROTECTION TRIGGERED',
      titleTh: 'Thermal Protection Triggered — ระบบตัดไฟฉุกเฉินจากความร้อนสูง',
      summaryTh: 'เครื่องดับวูบทันที (Event ID 41) โดยข้อมูล Blackbox วินาทีสุดท้ายพบอุณหภูมิ CPU สูงถึง 98.4°C (เกินเกณฑ์วิกฤต ≥ 95.0°C)',
      recommendationTh: 'ระบบตัดไฟฉุกเฉินเพื่อป้องกันฮาร์ดแวร์เสียหาย ให้ตรวจสอบซิลิโคนระบายความร้อน พัดลม หรือปั๊มน้ำ AIO',
      latestDump: null,
      lastSnapshot: { timestampUtc: new Date().toISOString(), cpuTempC: 98.4, gpuTempC: 74.1, rail12VVolts: 11.96, vCoreVolts: 1.348, ramBitFlipErrors: 0 },
      evidence: ['Blackbox Last Telemetry: CPU 98.4°C (เกินเกณฑ์ ≥ 95.0°C)', 'OS Event ID 41 (Kernel-Power) — เครื่องตัดไฟฉุกเฉิน', 'ราง +12V ปกติที่ 11.96V'],
      events: [{ eventId: 41, provider: 'Microsoft-Windows-Kernel-Power', timeUtc: new Date().toISOString(), message: 'The system has rebooted without cleanly shutting down first (Thermal Cutoff).' }]
    },
    psu: {
      severity: 'critical',
      badge: 'POWER SUPPLY FAILURE',
      titleTh: 'Power Supply Failure / Transient Drop — แรงดันไฟราง +12V ตกต่ำ',
      summaryTh: 'เครื่องดับวูบทันที (Event ID 41) แม้อุณหภูมิปกติ (CPU 69.2°C / GPU 67.5°C) แต่ราง +12V ตกต่ำเหลือ 11.18V (< 11.40V)',
      recommendationTh: 'PSU จ่ายกระแสไม่ไหวเมื่อมีการดึงโหลดสูง หรือสายไฟหลวม แนะนำตรวจสอบสายไฟ 24-pin/8-pin และทดสอบเปลี่ยน PSU',
      latestDump: null,
      lastSnapshot: { timestampUtc: new Date().toISOString(), cpuTempC: 69.2, gpuTempC: 67.5, rail12VVolts: 11.18, vCoreVolts: 1.24, ramBitFlipErrors: 0 },
      evidence: ['Blackbox Last Telemetry: ราง +12V ตกลงเหลือ 11.18V (< 11.40V)', 'อุณหภูมิ CPU/GPU ปกติ (< 70°C)', 'OS Event ID 41 (Kernel-Power)'],
      events: [{ eventId: 41, provider: 'Microsoft-Windows-Kernel-Power', timeUtc: new Date().toISOString(), message: 'Sudden power loss during transient load spike (+12V rail drop).' }]
    },
    ram: {
      severity: 'critical',
      badge: 'RAM / MEMORY CONTROLLER FAULT',
      titleTh: 'RAM / Memory Controller Fault — ความผิดปกติของแรมหรือคอนโทรลเลอร์',
      summaryTh: 'ตรวจพบข้อผิดพลาดบิตพลิก (Bit-Flip) ใน Worker Buffer จำนวน 4 ครั้ง ร่วมกับ WHEA Event ID 18/19',
      recommendationTh: 'มีอาการบิตพลิก (Bit-Flip) ตรวจสอบความเข้ากันได้ของ XMP/EXPO หรือลดความเร็วบัสแรมกลับค่า JEDEC มาตรฐาน',
      latestDump: { filePath: 'C:\\Windows\\Minidump\\112926-09112-01.dmp', bugCheckHex: '0x0000001A', bugCheckName: 'MEMORY_MANAGEMENT', offendingDriver: null, engine: 'Minidump Parser' },
      lastSnapshot: { timestampUtc: new Date().toISOString(), cpuTempC: 63.1, gpuTempC: 48.0, rail12VVolts: 12.01, vCoreVolts: 1.18, ramBitFlipErrors: 4 },
      evidence: ['RAM Pattern Inversion Worker ตรวจพบ Bit-Flip 4 ครั้ง', 'OS Event ID 18 & 19 (WHEA-Logger Hardware Error)'],
      events: [
        { eventId: 18, provider: 'Microsoft-Windows-WHEA-Logger', timeUtc: new Date().toISOString(), message: 'Fatal hardware error reported by Memory Controller.' },
        { eventId: 19, provider: 'Microsoft-Windows-WHEA-Logger', timeUtc: new Date().toISOString(), message: 'Corrected hardware error in Cache/Memory hierarchy.' }
      ]
    },
    driver: {
      severity: 'critical',
      badge: 'DRIVER CONFLICT / CORRUPTION',
      titleTh: 'Driver Conflict / Corruption — ไดรเวอร์ขัดแย้งหรือเสียหาย',
      summaryTh: 'ตรวจพบจอฟ้า BSOD (Event ID 1001) ร่วมกับ Minidump ที่ชี้เป้าไปยังไดรเวอร์ nvlddmkm.sys (0x00000116 — VIDEO_TDR_FAILURE)',
      recommendationTh: 'ตัวไดรเวอร์ nvlddmkm.sys ประมวลผลผิดพลาด แนะนำให้ใช้ DDU คลีนไดรเวอร์ใน Safe Mode แล้วติดตั้งเวอร์ชันเสถียรใหม่',
      latestDump: { filePath: 'C:\\Windows\\Minidump\\112926-10234-01.dmp', bugCheckHex: '0x00000116', bugCheckName: 'VIDEO_TDR_FAILURE', offendingDriver: 'nvlddmkm.sys', engine: 'WinDbg SDK / Minidump Parser' },
      lastSnapshot: { timestampUtc: new Date().toISOString(), cpuTempC: 61.8, gpuTempC: 71.2, rail12VVolts: 11.99, vCoreVolts: 1.15, ramBitFlipErrors: 0 },
      evidence: ['Minidump ชี้เป้า Offending Driver: nvlddmkm.sys (0x00000116)', 'OS Event ID 1001 (BugCheck / WER)', 'อุณหภูมิและไฟ +12V ปกติ'],
      events: [{ eventId: 1001, provider: 'Microsoft-Windows-WER-SystemErrorReporting', timeUtc: new Date().toISOString(), message: 'The computer has rebooted from a bugcheck: 0x00000116 (nvlddmkm.sys).' }]
    }
  };

  function formatLocalTime(iso) {
    try {
      return new Date(iso).toTimeString().slice(0, 8);
    } catch {
      return '--:--:--';
    }
  }

  function updateTelemetryUi(payload) {
    const { snapshot: s, blackbox: bb, stress, overhead } = payload;

    state.history.push(s);
    if (state.history.length > 60) state.history.shift();

    if (s.meta) {
      document.getElementById('providerBadge').textContent = s.meta.providerMode;
      document.getElementById('cpuModelSub').textContent =
        `${s.meta.cpuModel} (${s.meta.cpuCores} threads) • อัปเดตทุก 1,000 ms แบบ Non-blocking`;
      document.getElementById('osTag').textContent = `${s.meta.platform === 'darwin' ? 'macOS' : 'Windows'} ${s.meta.arch}`;
    }

    document.getElementById('cpuTempVal').textContent = s.cpuTempC.toFixed(1);
    document.getElementById('gpuTempVal').textContent = s.gpuTempC.toFixed(1);
    document.getElementById('vcorePill').textContent = `VCore ${s.vCoreVolts.toFixed(3)}V`;
    document.getElementById('cpuLoadBar').style.width = `${Math.min(100, s.cpuLoadPercent)}%`;
    document.getElementById('cpuLoadText').textContent = `โหลดประมวลผล ${s.cpuLoadPercent.toFixed(1)}%`;
    document.getElementById('cpuFanText').textContent = s.cpuFanRpm > 0 ? `${s.cpuFanRpm.toLocaleString()} RPM` : 'Silent / Passive';

    document.getElementById('gpuFanPill').textContent = s.gpuFanRpm > 0 ? `${s.gpuFanRpm.toLocaleString()} RPM` : 'Unified / Quiet';
    document.getElementById('gpuLoadBar').style.width = `${Math.min(100, s.gpuLoadPercent)}%`;
    document.getElementById('gpuLoadText').textContent = `โหลดการ์ดจอ ${s.gpuLoadPercent.toFixed(1)}%`;

    document.getElementById('rail12Val').textContent = s.rail12VVolts.toFixed(2);
    document.getElementById('rail5Text').textContent = `+5V: ${s.rail5VVolts.toFixed(2)}V`;
    document.getElementById('rail33Text').textContent = `+3.3V: ${s.rail33VVolts.toFixed(2)}V`;
    const psuLow = s.rail12VVolts > 0.5 && s.rail12VVolts < 11.4;
    const psuPill = document.getElementById('psuStatusPill');
    psuPill.textContent = psuLow ? 'แรงดันตก!' : 'เสถียร';
    psuPill.className = `pill ${psuLow ? 'pill-crit' : 'pill-ok'}`;
    const railPct = Math.max(10, Math.min(100, ((s.rail12VVolts - 11.0) / 1.4) * 100));
    const railBar = document.getElementById('rail12Bar');
    railBar.style.width = `${railPct}%`;
    railBar.className = `progress-fill ${psuLow ? 'crit' : ''}`;

    document.getElementById('ramPctVal').textContent = s.memoryUsagePercent.toFixed(1);
    document.getElementById('ramBar').style.width = `${Math.min(100, s.memoryUsagePercent)}%`;
    document.getElementById('ramUsedText').textContent = `ใช้งาน ${s.memoryUsedGb.toFixed(1)} / ${s.memoryTotalGb.toFixed(0)} GB`;
    const bfPill = document.getElementById('bitFlipPill');
    bfPill.textContent = `Bit-Flip: ${s.ramBitFlipErrors}`;
    bfPill.className = `pill tabular ${s.ramBitFlipErrors > 0 ? 'pill-crit' : 'pill-ok'}`;

    if (bb) {
      const mb = bb.currentFileSizeBytes / (1024 * 1024);
      const maxMb = bb.maxFileSizeBytes / (1024 * 1024);
      document.getElementById('topCsvSize').textContent = `${mb.toFixed(2)} / ${maxMb.toFixed(0)} MB CSV`;
      document.getElementById('csvFilePathText').textContent = bb.activeFilePath;
      document.getElementById('csvSizeDetail').textContent = `${mb.toFixed(2)} / ${maxMb.toFixed(0)} MB`;
      document.getElementById('csvSizeBar').style.width = `${Math.max(1, (mb / maxMb) * 100)}%`;
      document.getElementById('csvRowsCount').textContent = `${bb.totalLinesWritten.toLocaleString()} แถว • O_SYNC + fsync`;
      document.getElementById('flushBadge').textContent = `WriteThrough • Flushed ${formatLocalTime(bb.lastFlushUtc)}`;
    }

    if (overhead) {
      document.getElementById('appCpuOverhead').textContent = `${overhead.cpuPercent.toFixed(2)}%`;
      document.getElementById('appRamOverhead').textContent = `${overhead.ramMb.toFixed(1)} MB`;
    }

    if (stress) {
      syncStressUi(stress);
      gpuEngine.sync(stress.gpu.running);
    }

    renderBlackboxTable();
    drawChart();
  }

  function syncStressUi(stress) {
    const master = document.getElementById('masterStressBtn');
    master.textContent = stress.isAnyRunning ? 'หยุด Stress Test ทั้งหมด' : 'เริ่ม Stress Test ทั้งหมด';
    master.className = stress.isAnyRunning ? 'btn btn-danger' : 'btn btn-primary';

    const map = {
      cpu: stress.cpu.running ? `${stress.cpu.value} ${stress.cpu.unit} • ${stress.cpu.threads} threads` : 'Standby',
      ram: stress.ram.running ? `${stress.ram.value} ${stress.ram.unit} • ${stress.ram.passes} passes (${stress.ram.errors} err)` : 'Standby',
      gpu: stress.gpu.running ? `${stress.gpu.value} ${stress.gpu.unit}` : 'Standby',
      storage: stress.storage.running ? `${stress.storage.value} ${stress.storage.unit} • 4 threads` : 'Standby'
    };

    for (const key of ['cpu', 'ram', 'gpu', 'storage']) {
      const running = stress[key].running;
      const card = document.querySelector(`.stress-card[data-stress="${key}"]`);
      if (card) card.classList.toggle('running', running);
      document.getElementById(`metric-${key}`).textContent = map[key];
      document.getElementById(`hint-${key}`).textContent = running ? 'กำลังทำงาน • กดเพื่อหยุด' : 'พร้อมเริ่ม • กดเพื่อทดสอบ';
    }
  }

  function renderBlackboxTable() {
    const tbody = document.getElementById('blackboxTableBody');
    const rows = state.history.slice(-14).reverse();
    tbody.innerHTML = rows.map((r) => `
      <tr>
        <td class="strong">${formatLocalTime(r.timestampUtc)}</td>
        <td style="color:${r.cpuTempC >= 85 ? 'var(--crit)' : 'var(--text)'}; font-weight:600;">${r.cpuTempC.toFixed(1)}°C</td>
        <td>${r.gpuTempC.toFixed(1)}°C</td>
        <td>${r.cpuLoadPercent.toFixed(0)}%</td>
        <td style="color:${r.rail12VVolts < 11.4 ? 'var(--crit)' : 'var(--ok)'}; font-weight:600;">${r.rail12VVolts.toFixed(2)}V</td>
        <td>${r.vCoreVolts.toFixed(3)}V</td>
        <td>${r.memoryUsagePercent.toFixed(1)}%</td>
        <td><span class="pill ${r.activeStressModules !== 'None' ? 'pill-blue' : ''}">${r.activeStressModules}</span></td>
      </tr>
    `).join('');
  }

  function drawChart() {
    const canvas = document.getElementById('tempChart');
    const rect = canvas.parentElement.getBoundingClientRect();
    if (!rect.width || !rect.height || state.history.length < 2) return;

    const dpr = window.devicePixelRatio || 1;
    canvas.width = Math.round(rect.width * dpr);
    canvas.height = Math.round(rect.height * dpr);
    const ctx = canvas.getContext('2d');
    ctx.scale(dpr, dpr);

    const W = rect.width;
    const H = rect.height;
    const pad = { top: 14, right: 14, bottom: 24, left: 42 };
    const plotW = W - pad.left - pad.right;
    const plotH = H - pad.top - pad.bottom;

    const cs = getComputedStyle(document.documentElement);
    const borderCol = cs.getPropertyValue('--border').trim();
    const textMuted = cs.getPropertyValue('--text-muted').trim();
    const blueCol = cs.getPropertyValue('--accent').trim();
    const tealCol = cs.getPropertyValue('--teal').trim();
    const critCol = cs.getPropertyValue('--crit').trim();

    const minY = 20, maxY = 110;
    const count = state.history.length;
    const mapX = (i) => pad.left + (i / Math.max(1, count - 1)) * plotW;
    const mapY = (v) => pad.top + (1 - (Math.max(minY, Math.min(maxY, v)) - minY) / (maxY - minY)) * plotH;

    ctx.font = '11px -apple-system, BlinkMacSystemFont, sans-serif';
    ctx.fillStyle = textMuted;
    ctx.strokeStyle = borderCol;
    ctx.lineWidth = 1;

    [20, 40, 60, 80, 100].forEach((val) => {
      const y = Math.round(mapY(val)) + 0.5;
      ctx.beginPath();
      ctx.moveTo(pad.left, y);
      ctx.lineTo(W - pad.right, y);
      ctx.stroke();
      ctx.fillText(`${val}°C`, 4, y + 4);
    });

    // 95°C Thermal Threshold
    const y95 = mapY(95);
    ctx.save();
    ctx.strokeStyle = critCol;
    ctx.globalAlpha = 0.65;
    ctx.setLineDash([6, 5]);
    ctx.lineWidth = 1.5;
    ctx.beginPath();
    ctx.moveTo(pad.left, y95);
    ctx.lineTo(W - pad.right, y95);
    ctx.stroke();
    ctx.restore();

    const step = Math.max(1, Math.floor((count - 1) / 4));
    for (let i = 0; i < count; i += step) {
      const x = mapX(i);
      ctx.fillText(formatLocalTime(state.history[i].timestampUtc), Math.min(W - 56, Math.max(pad.left, x - 20)), H - 5);
    }

    function drawSeries(key, color, alpha) {
      const pts = state.history.map((d, i) => ({ x: mapX(i), y: mapY(d[key]) }));
      const grad = ctx.createLinearGradient(0, pad.top, 0, pad.top + plotH);
      grad.addColorStop(0, color);
      grad.addColorStop(1, 'transparent');

      ctx.save();
      ctx.beginPath();
      ctx.moveTo(pts[0].x, pts[0].y);
      for (let i = 1; i < pts.length; i++) {
        const xc = (pts[i - 1].x + pts[i].x) / 2;
        const yc = (pts[i - 1].y + pts[i].y) / 2;
        ctx.quadraticCurveTo(pts[i - 1].x, pts[i - 1].y, xc, yc);
      }
      ctx.lineTo(pts[pts.length - 1].x, pts[pts.length - 1].y);
      ctx.strokeStyle = color;
      ctx.lineWidth = 2.4;
      ctx.stroke();

      ctx.lineTo(pts[pts.length - 1].x, pad.top + plotH);
      ctx.lineTo(pts[0].x, pad.top + plotH);
      ctx.closePath();
      ctx.globalAlpha = alpha;
      ctx.fillStyle = grad;
      ctx.fill();
      ctx.restore();
    }

    drawSeries('gpuTempC', tealCol, 0.14);
    drawSeries('cpuTempC', blueCol, 0.18);
  }

  function renderReport(report) {
    if (!report) return;
    state.latestReport = report;

    const card = document.getElementById('verdictCard');
    card.className = `card verdict-card ${report.severity || 'normal'}`;

    const badge = document.getElementById('verdictBadge');
    badge.textContent = report.badge || 'SYSTEM STABLE';
    badge.className = `pill ${report.severity === 'critical' ? 'pill-crit' : report.severity === 'warning' ? 'pill-warn' : 'pill-ok'}`;

    document.getElementById('verdictTitle').textContent = report.titleTh;
    document.getElementById('verdictSummary').textContent = report.summaryTh;
    document.getElementById('verdictRec').textContent = report.recommendationTh;

    document.getElementById('pmMinidump').textContent = report.latestDump
      ? `${report.latestDump.filePath} • ${report.latestDump.bugCheckHex} (${report.latestDump.bugCheckName}) • Driver: ${report.latestDump.offendingDriver || 'Unknown'} [${report.latestDump.engine}]`
      : 'ไม่พบไฟล์ Minidump (.dmp) หรือ Kernel Panic ใหม่ในช่วง 7 วันที่ผ่านมา';

    const s = report.lastSnapshot;
    document.getElementById('pmLastTelemetry').textContent = s
      ? `เวลา ${formatLocalTime(s.timestampUtc)} • CPU ${s.cpuTempC.toFixed(1)}°C • GPU ${s.gpuTempC.toFixed(1)}°C • +12V ${s.rail12VVolts.toFixed(2)}V • VCore ${s.vCoreVolts.toFixed(3)}V • Bit-Flips: ${s.ramBitFlipErrors || 0}`
      : 'ยังไม่มีข้อมูล Telemetry วินาทีสุดท้าย';

    document.getElementById('pmEvidenceList').innerHTML = (report.evidence || []).map((e) => `<li>${e}</li>`).join('');

    const evEl = document.getElementById('pmEventsList');
    if (!report.events || report.events.length === 0) {
      evEl.innerHTML = `<div class="evidence-block" style="color:var(--ok);">ไม่พบเหตุการณ์ Critical Event ID 41, 1001, 18 หรือ 19 ในรอบ 7 วันที่ผ่านมา</div>`;
    } else {
      evEl.innerHTML = report.events.map((ev) => `
        <div class="event-item">
          <div class="event-item-head">
            <span style="color:var(--crit);">Event ID ${ev.eventId}</span>
            <span style="color:var(--text-muted); font-weight:500;">${ev.provider} • ${formatLocalTime(ev.timeUtc)}</span>
          </div>
          <div class="event-item-msg">${ev.message}</div>
        </div>
      `).join('');
    }
  }

  async function refreshLivePostMortem() {
    const report = await api.scanPostMortem();
    if (state.activeScenario === 'live') renderReport(report);
  }

  async function refreshReadiness() {
    const r = await api.getSystemReadiness();
    if (!r) return;
    document.getElementById('sysPlatform').textContent = r.platform;
    document.getElementById('sysDumpMode').textContent = r.crashDumpLabel;
  }

  // Event Bindings
  document.querySelectorAll('.nav-tab').forEach((btn) => {
    btn.addEventListener('click', () => {
      document.querySelectorAll('.nav-tab').forEach((b) => b.classList.remove('active'));
      document.querySelectorAll('.view').forEach((v) => v.classList.remove('active'));
      btn.classList.add('active');
      document.getElementById(`view-${btn.dataset.view}`).classList.add('active');
      if (btn.dataset.view === 'overview') setTimeout(drawChart, 20);
      if (btn.dataset.view === 'postmortem' && state.activeScenario === 'live') refreshLivePostMortem();
      if (btn.dataset.view === 'blackbox') refreshReadiness();
    });
  });

  document.getElementById('themeToggleBtn').addEventListener('click', () => {
    state.theme = state.theme === 'light' ? 'dark' : 'light';
    document.documentElement.setAttribute('data-theme', state.theme);
    document.getElementById('themeToggleBtn').textContent = state.theme === 'light' ? 'โหมดมืด' : 'โหมดสว่าง';
    drawChart();
  });

  document.querySelectorAll('.stress-card').forEach((card) => {
    card.addEventListener('click', async () => {
      const m = await api.toggleStress(card.dataset.stress);
      if (m) {
        syncStressUi(m);
        gpuEngine.sync(m.gpu.running);
      }
    });
  });

  document.getElementById('masterStressBtn').addEventListener('click', async () => {
    const m = await api.toggleAllStress();
    if (m) {
      syncStressUi(m);
      gpuEngine.sync(m.gpu.running);
    }
  });

  document.querySelectorAll('.scenario-chip').forEach((chip) => {
    chip.addEventListener('click', () => {
      document.querySelectorAll('.scenario-chip').forEach((c) => c.classList.remove('active'));
      chip.classList.add('active');
      state.activeScenario = chip.dataset.scenario;
      if (state.activeScenario === 'live') refreshLivePostMortem();
      else renderReport(DEMO_SCENARIOS[state.activeScenario]);
    });
  });

  document.getElementById('rescanBtn').addEventListener('click', () => {
    state.activeScenario = 'live';
    document.querySelectorAll('.scenario-chip').forEach((c) => c.classList.toggle('active', c.dataset.scenario === 'live'));
    refreshLivePostMortem();
  });

  document.getElementById('exportReportBtn').addEventListener('click', async () => {
    await api.exportReport({
      exportedAtUtc: new Date().toISOString(),
      report: state.latestReport,
      recentTelemetry: state.history.slice(-10)
    });
  });

  document.getElementById('openFolderBtn').addEventListener('click', () => api.openBlackboxFolder());

  document.getElementById('applyCrashControlBtn').addEventListener('click', async () => {
    const res = await api.applyCrashControl();
    document.getElementById('crashControlFeedback').textContent = res ? res.message : '';
    refreshReadiness();
  });

  window.addEventListener('resize', drawChart);

  // Initialize
  (async function boot() {
    const hist = await api.getHistory();
    if (hist && Array.isArray(hist.rows)) {
      state.history = hist.rows.slice(-60);
    }
    api.onTelemetryTick(updateTelemetryUi);
    refreshLivePostMortem();
    refreshReadiness();
  })();
})();
