const IS_HOST = !!(window.chrome && window.chrome.webview);
const root = document.documentElement;
if (IS_HOST) root.setAttribute('data-host', '1');
const win = document.getElementById('win');

let hostState = null;
let reqSeq = 0;
const pendingReqs = new Map();

function callHost(action, payload) {
  if (!IS_HOST) return Promise.reject(new Error('no host'));
  return new Promise((resolve, reject) => {
    const id = ++reqSeq;
    pendingReqs.set(id, { resolve, reject });
    try {
      window.chrome.webview.postMessage({ id, action, payload: payload || {} });
    } catch (e) {
      pendingReqs.delete(id);
      reject(e);
    }
  });
}

if (IS_HOST) {
  window.chrome.webview.addEventListener('message', e => {
    let msg = e.data;
    if (typeof msg === 'string') {
      try { msg = JSON.parse(msg); } catch (_) { return; }
    }
    if (!msg) return;
    if (msg.id != null && pendingReqs.has(msg.id)) {
      const p = pendingReqs.get(msg.id);
      pendingReqs.delete(msg.id);
      if (msg.ok) p.resolve(msg.data);
      else p.reject(new Error(msg.error || '操作失败'));
      return;
    }
    if (msg.event) handleHostEvent(msg.event, msg.data);
  });
}

const pages = [...document.querySelectorAll('.page')];
const navs = [...document.querySelectorAll('.nav')];
const pill = document.getElementById('pill');
const pageIds = { tasks: 0, analyze: 1, env: 2, wiki: 3, nav: 4, settings: 5 };

let currentPage = 'tasks';
function go(name) {
  currentPage = name;
  pages.forEach(p => p.classList.toggle('active', p.id === 'page-' + name));
  navs.forEach(n => n.classList.toggle('active', n.dataset.page === name));
  pill.style.transform = 'translateY(' + (pageIds[name] * 66) + 'px)';
  if (name === 'nav') loadNav();
}
navs.forEach(n => n.addEventListener('click', () => go(n.dataset.page)));
document.getElementById('gearBtn').addEventListener('click', () => go('settings'));

function toast(text) {
  const t = document.createElement('div');
  t.className = 'toast';
  t.textContent = text;
  document.getElementById('toasts').appendChild(t);
  setTimeout(() => { t.classList.add('out'); setTimeout(() => t.remove(), 240); }, 2400);
}
function openMask(id) { document.getElementById(id).classList.add('show'); }
function closeMask(id) { document.getElementById(id).classList.remove('show'); }

document.getElementById('helpBtn').addEventListener('click', () => openMask('helpMask'));
document.getElementById('joinGroupBtn').addEventListener('click', e => { e.stopPropagation(); closeMask('helpMask'); openMask('groupMask'); });
document.getElementById('groupMask').addEventListener('click', e => { if (e.target.id === 'groupMask') closeMask('groupMask'); });
document.getElementById('helpMask').addEventListener('click', e => { if (e.target.id === 'helpMask') closeMask('helpMask'); });

const updPop = document.getElementById('updatePop');
let updateInfo = null;
let updateChecked = false;

document.getElementById('updateBtn').addEventListener('click', async e => {
  e.stopPropagation();
  if (!updateChecked && IS_HOST) {
    await runUpdateCheck(true);
    if (!updateInfo) return;
  }
  updPop.classList.toggle('show');
});
document.addEventListener('click', e => { if (!updPop.contains(e.target)) updPop.classList.remove('show'); });
document.getElementById('laterBtn').addEventListener('click', () => updPop.classList.remove('show'));
document.getElementById('nowBtn').addEventListener('click', () => {
  updPop.classList.remove('show');
  if (IS_HOST) {
    if (updateInfo && updateInfo.url) callHost('update.download', { url: updateInfo.url }).catch(() => {});
    else toast('没有可用的更新地址');
  } else {
    toast('已开始下载 v0.2.0（演示）');
  }
});
document.getElementById('checkBtn').addEventListener('click', async () => {
  if (IS_HOST) { await runUpdateCheck(false); return; }
  toast('正在检查更新…');
  setTimeout(() => updPop.classList.add('show'), 600);
});

async function runUpdateCheck(silent) {
  try {
    const r = await callHost('update.check');
    updateChecked = true;
    const dot = document.getElementById('udot');
    if (r && r.latest) {
      updateInfo = r;
      if (dot) dot.style.display = 'block';
      updPop.querySelector('.ver-tag').textContent = r.latest;
      updPop.querySelector('p').textContent = (r.notes || '发现新版本').split('\n').slice(0, 2).join(' ');
      updPop.classList.add('show');
    } else {
      updateInfo = null;
      if (dot) dot.style.display = 'none';
      if (!silent) toast(r && r.error ? '检查更新失败：' + r.error : '当前已是最新版本');
    }
  } catch (e) {
    if (!silent) toast('检查更新失败：' + e.message);
  }
}

document.querySelectorAll('[data-toggle]').forEach(t => t.addEventListener('click', () => t.classList.toggle('on')));

const customBg = { url: '', fx: 0, fy: 0, zoom: 1 };
const customImg = document.getElementById('customImg');
const customSw = document.getElementById('customSw');
const themeCards = [...document.querySelectorAll('.theme-card')];

function positionCustom() {
  if (!customBg.url) return;
  const W = win.clientWidth, H = win.clientHeight;
  const maxX = Math.max(0, (W * customBg.zoom - W) / 2);
  const maxY = Math.max(0, (H * customBg.zoom - H) / 2);
  const px = Math.max(-maxX, Math.min(maxX, customBg.fx * W));
  const py = Math.max(-maxY, Math.min(maxY, customBg.fy * H));
  customImg.style.transform = 'translate(' + px + 'px,' + py + 'px) scale(' + customBg.zoom + ')';
}
function setTheme(name) {
  root.setAttribute('data-theme', name);
  themeCards.forEach(c => c.classList.toggle('active', c.dataset.theme === name));
  if (name === 'custom') {
    customImg.src = customBg.url;
    requestAnimationFrame(positionCustom);
  }
}
themeCards.forEach(c => {
  if (c.dataset.theme && c.dataset.theme !== 'custom') c.addEventListener('click', () => {
    if (root.getAttribute('data-theme') !== c.dataset.theme) {
      setTheme(c.dataset.theme);
      if (IS_HOST) callHost('settings.save', { theme: c.dataset.theme }).catch(() => {});
      const names = { night: '夜色 · 提亮', yin: '合月紫', day: '昼白' };
      toast('已切换风格：' + names[c.dataset.theme]);
    }
  });
});
window.addEventListener('resize', () => { if (root.getAttribute('data-theme') === 'custom') positionCustom(); });

document.getElementById('customCard').addEventListener('click', e => {
  if (e.target.id === 'swChange' || !customBg.url) { document.getElementById('filePick').click(); return; }
  setTheme('custom');
  if (IS_HOST) callHost('settings.save', { theme: 'custom' }).catch(() => {});
  toast('已应用自定义背景');
});
document.getElementById('filePick').addEventListener('change', e => {
  const f = e.target.files && e.target.files[0];
  if (!f) return;
  openCrop(f);
  e.target.value = '';
});

const cropMask = document.getElementById('cropMask');
const cropFrame = document.getElementById('cropFrame');
const cropImg = document.getElementById('cropImg');
const cropZoom = document.getElementById('cropZoom');
let cropState = { tx: 0, ty: 0, zoom: 1, url: '' };

function clampCrop() {
  const W = cropFrame.clientWidth, H = cropFrame.clientHeight;
  const maxX = Math.max(0, (W * cropState.zoom - W) / 2);
  const maxY = Math.max(0, (H * cropState.zoom - H) / 2);
  cropState.tx = Math.max(-maxX, Math.min(maxX, cropState.tx));
  cropState.ty = Math.max(-maxY, Math.min(maxY, cropState.ty));
  cropImg.style.transform = 'translate(' + cropState.tx + 'px,' + cropState.ty + 'px) scale(' + cropState.zoom + ')';
}
function openCrop(file) {
  const reader = new FileReader();
  reader.onload = () => {
    const url = reader.result;
    cropState = { tx: 0, ty: 0, zoom: 1, url };
    cropImg.src = url;
    cropZoom.value = 1;
    cropImg.style.transform = 'none';
    openMask('cropMask');
  };
  reader.readAsDataURL(file);
}
cropZoom.addEventListener('input', () => {
  cropState.zoom = parseFloat(cropZoom.value);
  clampCrop();
});
document.getElementById('cropReset').addEventListener('click', () => {
  cropState.tx = 0; cropState.ty = 0; cropState.zoom = 1;
  cropZoom.value = 1; clampCrop();
});
let dragOn = false, dragX = 0, dragY = 0;
cropFrame.addEventListener('pointerdown', e => {
  dragOn = true; dragX = e.clientX; dragY = e.clientY;
  cropFrame.setPointerCapture(e.pointerId);
});
cropFrame.addEventListener('pointermove', e => {
  if (!dragOn) return;
  cropState.tx += e.clientX - dragX;
  cropState.ty += e.clientY - dragY;
  dragX = e.clientX; dragY = e.clientY;
  clampCrop();
});
['pointerup', 'pointercancel'].forEach(ev => cropFrame.addEventListener(ev, () => { dragOn = false; }));
document.getElementById('cropCancel').addEventListener('click', () => closeMask('cropMask'));
document.getElementById('cropApply').addEventListener('click', () => {
  customBg.url = cropState.url;
  customBg.fx = cropState.tx / cropFrame.clientWidth;
  customBg.fy = cropState.ty / cropFrame.clientHeight;
  customBg.zoom = cropState.zoom;
  customSw.classList.add('has');
  customSw.style.backgroundImage = 'url("' + cropState.url + '")';
  closeMask('cropMask');
  setTheme('custom');
  if (IS_HOST) callHost('settings.save', { theme: 'custom', customBg: cropState.url }).catch(() => {});
  toast('已应用自定义背景');
});
cropMask.addEventListener('click', e => { if (e.target.id === 'cropMask') closeMask('cropMask'); });

const lookBg = document.getElementById('lookBg');
const lookCard = document.getElementById('lookCard');
const lookBlur = document.getElementById('lookBlur');
function applyLookSettings(bg, card, blur) {
  bg = Math.max(0, Math.min(100, Number.isFinite(+bg) ? Math.round(+bg) : 38));
  card = Math.max(0, Math.min(100, Number.isFinite(+card) ? Math.round(+card) : 38));
  blur = Math.max(0, Math.min(100, Number.isFinite(+blur) ? Math.round(+blur) : 70));
  root.style.setProperty('--bg-dim', ((100 - bg) / 100).toFixed(2));
  root.style.setProperty('--card-tint', (100 - card) + '%');
  root.style.setProperty('--card-blur', (blur * 0.2) + 'px');
  lookBg.value = bg; lookCard.value = card; lookBlur.value = blur;
  document.getElementById('lookBgVal').textContent = bg + '%';
  document.getElementById('lookCardVal').textContent = card + '%';
  document.getElementById('lookBlurVal').textContent = blur + '%';
}
function pushLookLive() { applyLookSettings(lookBg.value, lookCard.value, lookBlur.value); }
function saveLook() {
  if (IS_HOST) callHost('settings.save', { bgBrightness: +lookBg.value, cardBrightness: +lookCard.value, cardBlur: +lookBlur.value }).catch(() => {});
}
[lookBg, lookCard, lookBlur].forEach(el => { el.addEventListener('input', pushLookLive); el.addEventListener('change', saveLook); });
applyLookSettings(38, 38, 70);

document.getElementById('lockToggle').addEventListener('click', function () {
  this.classList.toggle('on');
  const locked = this.classList.contains('on');
  if (IS_HOST) {
    callHost('settings.save', { aspectLocked: locked }).catch(() => {});
  } else {
    win.classList.toggle('free', !locked);
    setTimeout(() => { if (root.getAttribute('data-theme') === 'custom') positionCustom(); }, 360);
  }
});

let outputDir = '';
const dirVal = document.getElementById('dirVal');
let dirResolve = null;

function updateDirUI() {
  if (outputDir && IS_HOST) {
    dirVal.textContent = outputDir;
    dirVal.classList.remove('missing');
  } else {
    dirVal.textContent = '未设置';
    dirVal.classList.add('missing');
  }
}
function openDirModal() {
  return new Promise(resolve => {
    dirResolve = resolve;
    const input = document.getElementById('dirInput');
    const hint = document.getElementById('dirHint');
    input.value = outputDir || '';
    hint.textContent = '';
    openMask('dirMask');
    setTimeout(() => input.focus(), 120);
  });
}
function finishDir(val) {
  closeMask('dirMask');
  const r = dirResolve; dirResolve = null;
  if (val) {
    outputDir = val;
    updateDirUI();
    if (IS_HOST) callHost('settings.save', { outputDir: val }).catch(() => {});
    if (r) r(val);
  } else {
    if (r) r(null);
  }
}
document.getElementById('dirPick').addEventListener('click', async () => {
  if (IS_HOST) {
    const p = await callHost('pickFolder').catch(() => null);
    if (p) finishDir(p);
    return;
  }
  openDirModal();
});
document.getElementById('dirCancel').addEventListener('click', () => finishDir(null));
document.getElementById('dirOk').addEventListener('click', () => {
  const v = document.getElementById('dirInput').value.trim();
  if (!v) { document.getElementById('dirHint').textContent = '请选择或输入输出目录'; return; }
  finishDir(v);
});
document.querySelectorAll('.dir-opt').forEach(b => b.addEventListener('click', async () => {
  if (IS_HOST) {
    const p = await callHost('pickFolder').catch(() => null);
    if (p) document.getElementById('dirInput').value = p;
    return;
  }
  document.getElementById('dirInput').value = b.dataset.dir;
  document.getElementById('dirHint').textContent = '';
}));
document.getElementById('dirMask').addEventListener('click', e => { if (e.target.id === 'dirMask') finishDir(null); });

const drop = document.getElementById('drop');
const demoCard = document.getElementById('demoCard');
const nodes = [0, 1, 2, 3].map(i => document.getElementById('n' + i));
const links = [0, 1, 2].map(i => document.getElementById('l' + i));
const bar = document.getElementById('demoBar');
const logEl = document.getElementById('demoLog');
const meta = document.getElementById('demoMeta');
let running = false;

function resetDemo() {
  demoCard.classList.add('show');
  nodes.forEach(n => { n.className = 'node'; n.querySelector('.ns').textContent = ''; });
  links.forEach(l => l.className = 'link');
  bar.style.width = '0%';
  meta.textContent = '0%';
  logEl.textContent = '等待开始…';
  document.getElementById('demoOpen').style.display = 'none';
  document.getElementById('demoRetry').style.display = 'none';
}
function wait(ms) { return new Promise(r => setTimeout(r, ms)); }
function setStage(i, state, text, pct, log) {
  nodes[i].className = 'node ' + state;
  if (text) nodes[i].querySelector('.ns').textContent = text;
  bar.style.width = pct + '%';
  meta.textContent = pct === 100 ? '4 层 · 已完成' : pct + '%';
  if (log) logEl.textContent = log;
}

let hostPwPending = false;

function askPasswordBrowser() {
  return new Promise(resolve => {
    const modal = document.getElementById('pwModal');
    const input = document.getElementById('pwInput');
    const hint = document.getElementById('pwHint');
    document.getElementById('attempts').style.display = '';
    updPwSub('CLANNAD_FULL.7z → 第 1 层 / 共 4 层 · 优先解密');
    input.value = ''; hint.textContent = '';
    openMask('pwMask');
    setTimeout(() => input.focus(), 120);
    function cleanup() {
      document.getElementById('pwOk').removeEventListener('click', onOk);
      document.getElementById('pwCancel').removeEventListener('click', onCancel);
      input.removeEventListener('keydown', onKey);
      document.removeEventListener('keydown', onEsc);
    }
    function finish(v) { closeMask('pwMask'); cleanup(); resolve(v); }
    function onOk() {
      if (!input.value.trim()) {
        modal.classList.remove('shake'); void modal.offsetWidth; modal.classList.add('shake');
        hint.textContent = '密码不正确，请重新输入（演示：非空即可）';
        return;
      }
      finish(true);
    }
    function onCancel() { finish(false); }
    function onKey(e) { if (e.key === 'Enter') onOk(); }
    function onEsc(e) { if (e.key === 'Escape') onCancel(); }
    document.getElementById('pwOk').addEventListener('click', onOk);
    document.getElementById('pwCancel').addEventListener('click', onCancel);
    input.addEventListener('keydown', onKey);
    document.addEventListener('keydown', onEsc);
  });
}

function updPwSub(text) {
  const el = document.querySelector('#pwModal .msub');
  if (el) el.textContent = text;
}

document.getElementById('pwOk').addEventListener('click', () => {
  if (!hostPwPending) return;
  const input = document.getElementById('pwInput');
  const hint = document.getElementById('pwHint');
  const modal = document.getElementById('pwModal');
  if (!input.value.trim()) {
    modal.classList.remove('shake'); void modal.offsetWidth; modal.classList.add('shake');
    hint.textContent = '密码不能为空';
    return;
  }
  const v = input.value;
  hostPwPending = false;
  closeMask('pwMask');
  callHost('password.answer', { value: v }).catch(() => {});
});
document.getElementById('pwCancel').addEventListener('click', () => {
  if (!hostPwPending) return;
  hostPwPending = false;
  closeMask('pwMask');
  callHost('password.answer', { value: null }).catch(() => {});
});
document.getElementById('pwInput').addEventListener('keydown', e => {
  if (e.key === 'Enter' && hostPwPending) document.getElementById('pwOk').click();
});

let hostPwPath = '';
let recBusy = false;
let recWLPath = '';
let recMode = 'dict';
let recTab = 'dict';
function syncRecMode() {
  if (recTab === 'dict') recMode = 'dict';
  else if (recTab === 'length') recMode = 'brute';
  else if (recTab === 'range') recMode = document.getElementById('recMaskInput').value.trim() ? 'mask' : 'brute';
}
document.getElementById('recoverBtn').addEventListener('click', () => {
  if (!IS_HOST || !hostPwPath) return;
  document.getElementById('recFile').textContent = hostPwPath;
  document.getElementById('recHint').style.color = 'var(--muted)';
  document.getElementById('recHint').textContent = '设置参数后点击「开始破解」';
  selectRecTab(recMode === 'dict' ? 'dict' : 'range');
  openMask('recMask');
});
function selectRecTab(name) {
  document.querySelectorAll('#recTabs .rec-tab').forEach(t => t.classList.toggle('on', t.dataset.rtab === name));
  document.querySelectorAll('#recMask .rec-pane').forEach(p => p.classList.toggle('on', p.dataset.rpane === name));
  recTab = name;
  syncRecMode();
}
document.querySelectorAll('#recTabs .rec-tab').forEach(t => t.addEventListener('click', () => { if (!recBusy) selectRecTab(t.dataset.rtab); }));
document.getElementById('recMaskInput').addEventListener('input', () => { if (!recBusy) syncRecMode(); });
document.querySelectorAll('#recMask .chk').forEach(el => el.addEventListener('click', e => {
  if (recBusy) return;
  const box = el.querySelector('i') || el;
  if (box && box.tagName === 'I') { e.preventDefault(); box.classList.toggle('on'); }
}));
document.getElementById('recPickWL').addEventListener('click', async () => {
  if (recBusy) return;
  try {
    const picked = await callHost('pickFile');
    if (picked && picked.length) {
      recWLPath = picked[0];
      document.getElementById('recWL').value = recWLPath;
    }
  } catch (e) { toast(e.message); }
});
document.getElementById('gpuStart').addEventListener('click', async () => {
  if (recBusy || !hostPwPath) return;
  recBusy = true;
  const hint = document.getElementById('recHint');
  hint.style.color = 'var(--muted)';
  hint.textContent = 'GPU 引擎运行中…';
  document.getElementById('recStart').disabled = true;
  document.getElementById('recStop').style.display = '';
  try {
    const res = await callHost('pw.recover', { path: hostPwPath, options: { mode: 'gpu', wordlistPath: recWLPath } });
    if (res && res.found) {
      hint.style.color = 'var(--ok)';
      hint.textContent = '已找到密码：' + res.password + '（' + res.message + '）';
      document.getElementById('pwInput').value = res.password;
      toast('已找到密码：' + res.password);
      hostPwPending = false;
      closeMask('pwMask');
      closeMask('recMask');
      callHost('password.answer', { value: res.password }).catch(() => { });
    } else {
      hint.style.color = 'var(--err)';
      hint.textContent = (res && res.message) || '未找到密码';
    }
  } catch (e) {
    hint.style.color = 'var(--err)';
    hint.textContent = 'GPU 破解失败：' + e.message;
  } finally {
    recBusy = false;
    document.getElementById('recStart').disabled = false;
    document.getElementById('recStop').style.display = 'none';
  }
});
const doneActions = ['仅通知', '完成后打开输出目录', '完成后无动作'];
document.getElementById('doneActionBtn').addEventListener('click', () => {
  const el = document.getElementById('doneActionVal');
  let i = doneActions.indexOf(el.textContent);
  if (i < 0) i = 0;
  i = (i + 1) % doneActions.length;
  el.textContent = doneActions[i];
  if (IS_HOST) callHost('settings.save', { afterAction: doneActions[i] }).catch(() => { });
});
document.getElementById('recClose').addEventListener('click', () => {
  if (recBusy) callHost('pw.recoverCancel').catch(() => { });
  closeMask('recMask');
});
document.getElementById('recStop').addEventListener('click', () => {
  if (recBusy) callHost('pw.recoverCancel').catch(() => { });
});
document.getElementById('recStart').addEventListener('click', async () => {
  if (recBusy || !hostPwPath) return;
  let charset = '';
  document.querySelectorAll('#recMask [data-cbset]').forEach(i => {
    if (i.classList.contains('on') || (i.parentElement && i.parentElement.classList.contains('on'))) charset += i.dataset.cbset || '';
  });
  const options = {
    mode: recMode,
    wordlistPath: recWLPath,
    dictStartLine: parseInt(document.getElementById('recLine').value, 10) || 0,
    smartMutations: document.getElementById('recSmart').classList.contains('on'),
    rules: document.getElementById('recSmart').classList.contains('on'),
    casePerms: document.getElementById('recCaseAll').classList.contains('on'),
    oem: document.getElementById('recOem').classList.contains('on'),
    mask: document.getElementById('recMaskInput').value.trim(),
    startFrom: document.getElementById('recStartPw').value.trim(),
    endAt: document.getElementById('recEndPw').value.trim(),
    charset: charset || '0123456789',
    rulesText: document.getElementById('recRules').value,
    autoSave: document.getElementById('recAutoSave').classList.contains('on'),
    minLen: parseInt(document.getElementById('recMin').value, 10) || 1,
    maxLen: parseInt(document.getElementById('recMax').value, 10) || 6,
    threads: parseInt(document.getElementById('recThreads').value, 10) || 8
  };
  if (recMode === 'mask' && !options.mask) { document.getElementById('recHint').textContent = '请先在「范围」页填写掩码，例如 ?d?d?d?d'; selectRecTab('range'); return; }
  recBusy = true;
  const hint = document.getElementById('recHint');
  hint.style.color = 'var(--muted)';
  hint.textContent = '破解中…';
  document.getElementById('recStart').disabled = true;
  document.getElementById('recStop').style.display = '';
  try {
    const res = await callHost('pw.recover', { path: hostPwPath, options });
    if (res && res.found) {
      hint.style.color = 'var(--ok)';
      hint.textContent = '已找到密码：' + res.password + '（' + res.message + '）';
      document.getElementById('pwInput').value = res.password;
      toast('已找到密码：' + res.password);
      hostPwPending = false;
      closeMask('pwMask');
      closeMask('recMask');
      callHost('password.answer', { value: res.password }).catch(() => { });
    } else {
      hint.style.color = 'var(--err)';
      hint.textContent = (res && res.message) || '未找到密码';
    }
  } catch (e) {
    hint.style.color = 'var(--err)';
    hint.textContent = '破解失败：' + e.message;
  } finally {
    recBusy = false;
    document.getElementById('recStart').disabled = false;
    document.getElementById('recStop').style.display = 'none';
  }
});
function handleHostAskPassword(d) {
  hostPwPending = true;
  hostPwPath = d.path || '';
  const rb = document.getElementById('recoverBtn');
  if (rb) rb.style.display = d.path ? '' : 'none';
  const ph = document.getElementById('pwHint');
  if (ph) { ph.textContent = ''; ph.style.color = 'var(--err)'; }
  document.getElementById('attempts').style.display = 'none';
  const chip = document.querySelector('#pwModal .layer-chip');
  if (chip) chip.textContent = (d.layer || 'ENC') + ' · 加密层';
  updPwSub(d.file + ' → 需要输入密码');
  document.getElementById('pwInput').value = '';
  document.getElementById('pwHint').textContent = '';
  openMask('pwMask');
  setTimeout(() => document.getElementById('pwInput').focus(), 120);
}

function renderTaskCard(t) {
  const card = document.createElement('div');
  card.className = 'card';
  const cancelled = t.status === 'failed' && t.error === '已取消';
  const statusText = t.status === 'done' ? '已完成' : cancelled ? '已取消' : t.status === 'failed' ? '失败' : '进行中';
  const chipCls = t.status === 'done' ? 'done-chip' : 'done-chip warn';
  const head = document.createElement('div');
  head.className = 'card-head';
  head.innerHTML = '<div class="fname"></div><span class="' + chipCls + '">' + statusText + '</span>' +
    '<div class="fmeta">' + (t.layers ? t.layers.length : 0) + ' 层 · ' + (t.progress || 0) + '%</div>';
  head.querySelector('.fname').textContent = t.file;
  const actions = document.createElement('div');
  actions.className = 'card-actions';
  actions.style.marginLeft = '12px';
  if (t.status === 'done') {
    const b = document.createElement('button');
    b.className = 'btn sm ghost'; b.textContent = '打开目录';
    b.addEventListener('click', () => callHost('task.open', { path: t.outputDir }).catch(() => {}));
    actions.appendChild(b);
  }
  if (t.status === 'failed' && t.sourcePath) {
    const b = document.createElement('button');
    b.className = 'btn sm ghost'; b.textContent = '重试';
    b.addEventListener('click', () => callHost('task.start', { path: t.sourcePath }).catch(e => toast(e.message)));
    actions.appendChild(b);
  }
  if (t.status === 'running') {
    const b = document.createElement('button');
    b.className = 'btn sm ghost'; b.textContent = '取消任务';
    b.addEventListener('click', () => {
      b.disabled = true;
      b.textContent = '取消中…';
      callHost('task.cancel', { id: t.id }).catch(e => { b.disabled = false; b.textContent = '取消任务'; toast(e.message); });
    });
    actions.appendChild(b);
  }
  head.appendChild(actions);
  card.appendChild(head);

  const pipe = document.createElement('div');
  pipe.className = 'pipe';
  const layers = t.layers || [];
  if (layers.length === 0) {
    const node = document.createElement('div');
    node.className = 'node run';
    node.innerHTML = '<div class="dot"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"><circle cx="12" cy="12" r="8"/><path d="M12 8v4l2.5 2"/></svg></div><div class="nl">识别中</div><div class="ns">分析文件头</div>';
    pipe.appendChild(node);
  } else {
    layers.forEach((l, i) => {
      if (i > 0) {
        const lk = document.createElement('div');
        const prevOk = layers[i - 1].state === 'done';
        lk.className = 'link' + (prevOk ? ' done' : '');
        pipe.appendChild(lk);
      }
      const node = document.createElement('div');
      node.className = 'node ' + (l.state === 'done' ? 'done' : l.state === 'fail' ? 'fail' : 'run');
      node.innerHTML = '<div class="dot"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><rect x="5" y="10.5" width="14" height="9.5" rx="2.2"/><path d="M8 10.5V8a4 4 0 0 1 8 0v2.5"/></svg></div><div class="nl"></div><div class="ns"></div>';
      node.querySelector('.nl').textContent = l.label;
      node.querySelector('.ns').textContent = l.detail || '';
      pipe.appendChild(node);
    });
  }
  card.appendChild(pipe);

  if (t.status === 'running') {
    const pr = document.createElement('div');
    pr.className = 'progress';
    pr.innerHTML = '<i style="width:' + (t.progress || 0) + '%"></i>';
    card.appendChild(pr);
  }
  const log = document.createElement('div');
  log.className = 'log-line';
  log.textContent = t.log || '等待处理…';
  card.appendChild(log);
  return card;
}

const hostTasks = new Map();
function applyTaskSnapshot(t) {
  hostTasks.set(t.id, t);
  const box = document.getElementById('taskList');
  box.innerHTML = '';
  [...hostTasks.values()].reverse().forEach(item => box.appendChild(renderTaskCard(item)));
}

async function startTasks(paths) {
  if (!paths || !paths.length) return;
  for (const p of paths) {
    if (!outputDir) {
      const chosen = await openDirModal();
      if (!chosen) { toast('未设置输出目录，任务未开始'); return; }
    }
    try {
      await callHost('task.start', { path: p });
      go('tasks');
    } catch (e) {
      toast('无法启动任务：' + e.message);
    }
  }
}

async function runDemo() {
  if (running) return;
  if (!outputDir) {
    const chosen = await openDirModal();
    if (!chosen) { toast('未设置输出目录，任务未开始'); return; }
  }
  running = true;
  resetDemo();
  await wait(60);
  setStage(0, 'run', '优先解密', 8, '识别到 ENC 加密流（伪装后缀 .7z），优先执行解密…');
  await wait(900);
  setStage(0, 'run', '等待密码', 25, '等待输入密码…');
  const ok = await askPasswordBrowser();
  if (!ok) {
    setStage(0, 'fail', '等待密码', 25, '已取消输入，任务暂停在 ENC 层');
    running = false;
    document.getElementById('demoRetry').style.display = 'inline-flex';
    logEl.textContent = '已取消输入，任务暂停在 ENC 层';
    toast('已暂停：等待密码');
    return;
  }
  setStage(0, 'done', '已解密', 30, 'ENC 解密完成 → 露出 7z 归档（3 个分卷）');
  links[0].className = 'link done';
  setStage(1, 'run', '解包中', 42, '解压内核解包中…');
  await wait(1200);
  setStage(1, 'done', '已解包', 55, '解压内核解包完成');
  links[1].className = 'link done';
  setStage(2, 'run', '解压中', 66, '识别到 LZ4 压缩流，解压中…');
  await wait(1000);
  setStage(2, 'done', '已解压', 82, 'LZ4 解压完成');
  links[2].className = 'link done';
  setStage(3, 'run', '写出中', 88, '写出落底文件…');
  await wait(800);
  setStage(3, 'done', '12 个文件', 100, '已输出至 ' + outputDir);
  document.getElementById('demoOpen').style.display = 'inline-flex';
  running = false;
  toast('任务完成 · 共 4 层');
}

['dragover', 'dragenter'].forEach(ev => drop.addEventListener(ev, e => { e.preventDefault(); drop.classList.add('over'); }));
['dragleave', 'drop'].forEach(ev => drop.addEventListener(ev, e => { e.preventDefault(); drop.classList.remove('over'); }));
drop.addEventListener('drop', e => {
  if (IS_HOST) return;
  runDemo();
});
async function pickFilesForTask() {
  if (!IS_HOST) { runDemo(); return; }
  try {
    const files = await callHost('pickFile');
    if (files && files.length) await startTasks(files);
  } catch (e) {
    toast('选择文件失败：' + e.message);
  }
}
document.getElementById('pickBtn').addEventListener('click', e => { e.stopPropagation(); pickFilesForTask(); });
drop.addEventListener('click', pickFilesForTask);
document.getElementById('demoRetry').addEventListener('click', runDemo);
document.getElementById('demoOpen').addEventListener('click', () => {
  if (IS_HOST) callHost('task.open', { path: outputDir }).catch(() => {});
  else toast('已在资源管理器中打开（演示）');
});

const anFilesData = {
  cover: {
    name: 'cover_2048.png', sub: 'PNG 图片 · 6.8 MB',
    steps: [
      { st: '正在分析文件头…', b: 'head', leaf: '读取前 16 字节：89 50 4E 47 0D 0A 1A 0A → 可能是 PNG 图片', wait: 800 },
      { st: '校验后缀与文件体积…', b: 'ext', leaf: '后缀 .png 与文件头一致；体积 6.8 MB 明显偏大', wait: 700 },
      { st: '计算整体熵值…', b: 'ext', leaf: '熵值 7.81 / 8.00（高熵）→ 可能含压缩或加密数据', wait: 700, deep: true },
      { st: '检查文件尾部结构…', b: 'tail', leaf: '末尾发现 ZIP 结束记录 50 4B 05 06 → 可能是图种', wait: 800 },
      { ask: '当前分析结果为「图种（PNG + ZIP）」，是否继续分析？', stop: '图种（PNG + ZIP）· 未继续深入' },
      { st: '提取尾部 ZIP 目录…', b: 'rule', leaf: 'ZIP 内含 2 个条目：data.bin、readme.txt', wait: 800 },
      { st: '检查内层文件头…', b: 'head', leaf: 'data.bin 头部为 "ENC1" 标识 → 可能是 ENC（Paranoia Works）加密文件', wait: 800 },
      { st: '比对字符串特征…', b: 'rule', leaf: '命中字符串 "Paranoia Works" → 支持 ENC 判断', wait: 700, deep: true }
    ],
    final: '图种（PNG + ZIP）→ 内嵌 ENC 加密文件 → 建议流程：图种拆分 → ENC 解密 → 再按实际内容分析'
  },
  lz4: {
    name: 'patch.lz4', sub: '1.2 MB',
    steps: [
      { st: '正在分析文件头…', b: 'head', leaf: '读取前 16 字节：45 4E 43 31 00 00 … → 命中 "ENC1" 魔数，而不是 LZ4 头 04 22 4D 18', wait: 850 },
      { st: '比对后缀与文件头…', b: 'ext', leaf: '后缀 .lz4 与实际格式不符 → 后缀不可信', wait: 700 },
      { st: '计算整体熵值…', b: 'ext', leaf: '熵值 7.83 / 8.00 → 符合加密数据特征', wait: 700, deep: true },
      { ask: '当前分析结果为「ENC 加密文件（后缀伪装为 .lz4）」，是否继续分析？', stop: 'ENC 加密文件（后缀伪装为 .lz4）· 未继续深入' },
      { st: '匹配内置规则库…', b: 'rule', leaf: '命中规则：ENC 魔数 + 改后缀伪装（对应 Wiki 疑难杂症条目）', wait: 700 },
      { st: '检查文件尾部…', b: 'tail', leaf: '无 ZIP 结束记录、无分卷标记 → 不是图种或分卷', wait: 700 }
    ],
    final: 'ENC 加密文件（后缀 .lz4 为伪装）→ 建议流程：直接 ENC 解密，解密后重新分析'
  },
  sfx: {
    name: 'setup.exe', sub: '24.6 MB',
    steps: [
      { st: '正在分析文件头…', b: 'head', leaf: 'MZ / PE 头 → 可能是 Windows 可执行文件', wait: 800 },
      { st: '扫描资源段…', b: 'rule', leaf: '资源段命中 RAR 签名 52 61 72 21 1A 07 → 可能是自解压程序（SFX）', wait: 800 },
      { st: '检查文件尾部…', b: 'tail', leaf: '结尾存在 RAR 结束标记 → 归档结构完整', wait: 700 },
      { ask: '当前分析结果为「自解压 exe（SFX）」→ 内含 RAR 归档，是否继续分析？', stop: '自解压 exe（SFX）· 未继续深入' },
      { st: '匹配内置规则库…', b: 'rule', leaf: '命中规则：SFX → 建议按归档解析，不直接运行', wait: 700 }
    ],
    final: '自解压 exe（SFX）→ 建议流程：按 RAR 归档解包（不执行 exe）'
  }
};

const bMeta = {
  head: { label: '文件头', icon: '<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"><path d="M8 6 3 12l5 6"/><path d="m16 6 5 6-5 6"/><path d="m13.5 5-3 14"/></svg>' },
  ext: { label: '后缀与体积', icon: '<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M6 3h8l4 4v14H6z"/><path d="M14 3v4h4"/></svg>' },
  tail: { label: '尾部结构', icon: '<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"><path d="M4 7h16M4 12h10M4 17h16"/></svg>' },
  rule: { label: '规则匹配', icon: '<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M4 5h16v14H4z"/><path d="m8 12 2.5 2.5L16 9"/></svg>' },
  concl: { label: '结论', icon: '<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="m5 12.5 4.5 4.5L19 7.5"/></svg>' }
};

const anState = { key: null, path: null, mode: 'auto', runId: 0, running: false, resolver: null };
const anRoot = document.getElementById('mroot');
const anBranches = document.getElementById('mbranches');
const anMapCard = document.getElementById('anMapCard');
const anManual = document.getElementById('anManual');
const anResult = document.getElementById('anResult');
const anAsk = document.getElementById('anAsk');
const anAskTxt = document.getElementById('anAskTxt');
const anRunBtn = document.getElementById('anRun');
const asDot = document.getElementById('asDot');
const anStatusTxt = document.getElementById('anStatusTxt');

function setAnStatus(text, cls) {
  asDot.className = 'as-dot' + (cls ? ' ' + cls : '');
  anStatusTxt.textContent = text;
}
function resetAnView() {
  anBranches.innerHTML = '';
  anResult.classList.remove('show');
  anAsk.classList.remove('show');
  anState.resolver = null;
}
function selectAnFile(key) {
  cancelAnalysis();
  anState.key = key;
  const f = anFilesData[key];
  document.getElementById('anName').textContent = f.name;
  document.getElementById('anSub').textContent = f.sub;
  document.querySelectorAll('.fchip').forEach(c => c.classList.toggle('on', c.dataset.f === key));
  anRoot.classList.remove('ghost');
  anRoot.innerHTML = '<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M6 3h8l4 4v14H6z"/><path d="M14 3v4h4"/></svg>' + f.name;
  resetAnView();
  setAnStatus('已选择文件，点击「开始分析」', '');
}
function cancelAnalysis() {
  anState.runId++;
  anState.running = false;
  anRunBtn.disabled = false;
  anRunBtn.textContent = '开始分析';
  anAsk.classList.remove('show');
  anState.resolver = null;
  if (IS_HOST) callHost('analyze.cancel').catch(() => {});
}
function addLeaf(key, text) {
  let br = anBranches.querySelector('[data-b="' + key + '"]');
  if (!br) {
    br = document.createElement('div');
    br.className = 'mbranch';
    br.dataset.b = key;
    br.innerHTML = '<div class="mb-node">' + bMeta[key].icon + bMeta[key].label + '</div><div class="mleaves"></div>';
    anBranches.appendChild(br);
  }
  const leaf = document.createElement('div');
  leaf.className = 'mleaf';
  leaf.textContent = text;
  br.querySelector('.mleaves').appendChild(leaf);
  const mind = document.getElementById('mind');
  mind.scrollTop = mind.scrollHeight;
  mind.scrollLeft = mind.scrollWidth;
}
function askContinue(text) {
  return new Promise(resolve => {
    anAskTxt.textContent = text;
    anAsk.classList.add('show');
    anState.resolver = v => { anAsk.classList.remove('show'); anState.resolver = null; resolve(v); };
  });
}
function finishAnalysis(text) {
  setAnStatus('分析完成', 'ok');
  document.getElementById('resText').textContent = text;
  anResult.classList.add('show');
  anState.running = false;
  anRunBtn.disabled = false;
  anRunBtn.textContent = '重新分析';
}
async function runAnalysis() {
  if (anState.running) return;
  if (anState.mode === 'manual') {
    anMapCard.style.display = 'none';
    anResult.classList.remove('show');
    anManual.classList.add('show');
    toast('已切换到专业工具人工分析');
    return;
  }
  if (IS_HOST) {
    if (!anState.path) { toast('请先选择文件'); return; }
    resetAnView();
    anState.runId++;
    anState.running = true;
    anRunBtn.disabled = true;
    anRunBtn.textContent = '分析中…';
    setAnStatus('准备分析…', 'run');
    try {
      await callHost('analyze.start', { path: anState.path, mode: 'deep' });
    } catch (e) {
      anState.running = false;
      anRunBtn.disabled = false;
      anRunBtn.textContent = '开始分析';
      toast('无法开始分析：' + e.message);
    }
    return;
  }
  if (!anState.key) { toast('请先选择示例文件'); return; }
  const my = ++anState.runId;
  anState.running = true;
  anRunBtn.disabled = true;
  anRunBtn.textContent = '分析中…';
  resetAnView();
  const f = anFilesData[anState.key];
  const steps = f.steps;
  setAnStatus('准备分析…', 'run');
  await wait(300);
  for (const step of steps) {
    if (my !== anState.runId) return;
    if (step.ask) {
      if (my !== anState.runId) return;
      anRunBtn.disabled = false;
      anRunBtn.textContent = '重新分析';
      const goOn = await askContinue(step.ask);
      if (my !== anState.runId) return;
      if (goOn) {
        anRunBtn.disabled = true;
        anRunBtn.textContent = '分析中…';
        setAnStatus('继续分析…', 'run');
        continue;
      }
      finishAnalysis(step.stop);
      return;
    }
    setAnStatus(step.st, 'run');
    await wait(step.wait);
    if (my !== anState.runId) return;
    addLeaf(step.b, step.leaf);
  }
  if (my !== anState.runId) return;
  addLeaf('concl', f.final);
  finishAnalysis(f.final);
}

document.querySelectorAll('.fchip').forEach(c => c.addEventListener('click', () => selectAnFile(c.dataset.f)));
document.querySelectorAll('.seg-btn').forEach(b => b.addEventListener('click', () => {
  if (IS_HOST) {
    anState.runId++;
    anState.running = false;
    anRunBtn.disabled = false;
    anAsk.classList.remove('show');
    callHost('analyze.cancel').catch(() => {});
  } else {
    cancelAnalysis();
  }
  anState.mode = b.dataset.mode;
  document.querySelectorAll('.seg-btn').forEach(x => x.classList.toggle('on', x === b));
  const tag = { auto: '自动分析', manual: '专业工具' };
  document.getElementById('anModeTag').textContent = tag[anState.mode];
  if (anState.mode === 'manual') {
    anMapCard.style.display = 'none';
    anResult.classList.remove('show');
    anManual.classList.add('show');
  } else {
    anMapCard.style.display = '';
    anManual.classList.remove('show');
    anRunBtn.textContent = '开始分析';
    setAnStatus(anState.path || anState.key ? '已选择文件，点击「开始分析」' : '选择文件后点击「开始分析」', '');
  }
}));
anRunBtn.addEventListener('click', runAnalysis);
document.getElementById('askGo').addEventListener('click', () => {
  if (IS_HOST) {
    anAsk.classList.remove('show');
    callHost('analyze.answer', { go: true }).catch(() => {});
    return;
  }
  if (anState.resolver) anState.resolver(true);
});
document.getElementById('askStop').addEventListener('click', () => {
  if (IS_HOST) {
    anAsk.classList.remove('show');
    callHost('analyze.answer', { go: false }).catch(() => {});
    return;
  }
  if (anState.resolver) anState.resolver(false);
});
document.getElementById('resGo').addEventListener('click', () => {
  const p = anState.path;
  go('tasks');
  if (IS_HOST && p) startTasks([p]);
});
document.getElementById('resCopy').addEventListener('click', () => {
  const txt = document.getElementById('resText').textContent;
  if (navigator.clipboard) navigator.clipboard.writeText(txt).catch(() => { });
  toast('已复制分析报告');
});
const hexState = { offset: 0, total: 0, page: 512 };
function renderHexInfo() {
  const end = Math.max(hexState.offset, Math.min(hexState.total, hexState.offset + hexState.page) - 1);
  const info = '0x' + hexState.offset.toString(16).toUpperCase().padStart(8, '0') + ' – 0x' + end.toString(16).toUpperCase().padStart(8, '0') + ' / 共 ' + hexState.total.toLocaleString() + ' 字节';
  document.getElementById('hexInfo').textContent = info;
  document.getElementById('hexPrev').disabled = hexState.offset <= 0;
  document.getElementById('hexNext').disabled = hexState.offset + hexState.page >= hexState.total;
}
async function loadHexPage(offset) {
  const r = await callHost('analyze.hex', { path: anState.path, offset: offset, count: hexState.page });
  hexState.offset = r.offset;
  hexState.total = r.total;
  document.getElementById('hexdump').textContent = r.dump;
  document.getElementById('hexdump').scrollTop = 0;
  renderHexInfo();
}
function sampleHex() {
  const lines = [];
  for (let r = 0; r < 24; r++) {
    const off = r * 16;
    let hex = '';
    for (let i = 0; i < 16; i++) { hex += (((off + i * 7) * 13) & 255).toString(16).padStart(2, '0').toUpperCase() + ' '; if (i === 7) hex += ' '; }
    lines.push(off.toString(16).toUpperCase().padStart(8, '0') + '  ' + hex + ' |................|');
  }
  return lines.join('\n');
}
document.getElementById('hexPrev').addEventListener('click', () => {
  if (!IS_HOST || hexState.offset <= 0) return;
  loadHexPage(Math.max(0, hexState.offset - hexState.page)).catch(e => toast('读取失败：' + e.message));
});
document.getElementById('hexNext').addEventListener('click', () => {
  if (!IS_HOST || hexState.offset + hexState.page >= hexState.total) return;
  loadHexPage(hexState.offset + hexState.page).catch(e => toast('读取失败：' + e.message));
});
document.querySelectorAll('.tool-btn').forEach(b => b.addEventListener('click', async () => {
  const tool = b.dataset.tool;
  if (tool === 'hex') {
    const w = document.getElementById('hexWrap');
    const pre = document.getElementById('hexdump');
    if (IS_HOST) {
      if (!anState.path) { toast('请先选择文件'); return; }
      if (!w.classList.contains('show')) {
        try { await loadHexPage(0); } catch (e) { toast('读取失败：' + e.message); return; }
        w.classList.add('show');
      } else {
        w.classList.remove('show');
      }
      return;
    }
    if (!pre.textContent) pre.textContent = sampleHex();
    w.classList.toggle('show');
    return;
  }
  if (tool === 'sha') {
    if (IS_HOST) {
      if (!anState.path) { toast('请先选择文件'); return; }
      try {
        const hash = await callHost('file.hash', { path: anState.path });
        if (navigator.clipboard) await navigator.clipboard.writeText(hash).catch(() => { });
        toast('已复制 SHA-256：' + hash.slice(0, 16) + '…');
      } catch (e) {
        toast('计算失败：' + e.message);
      }
      return;
    }
    toast('已复制 SHA-256（演示）');
    return;
  }
  if (IS_HOST) {
    if (!anState.path) { toast('请先选择文件'); return; }
    try { toast((await callHost('open.external', { tool, path: anState.path })) || '已打开'); }
    catch (e) { toast('调用失败：' + e.message); }
    return;
  }
  toast('已打开所在文件夹（演示）');
}));

function renderProps(rows) {
  const list = document.getElementById('propList');
  list.innerHTML = '';
  (rows || []).forEach(item => {
    const r = document.createElement('div');
    r.className = 'prop-row';
    const k = document.createElement('div');
    k.className = 'prop-k';
    k.textContent = item.k;
    const v = document.createElement('div');
    v.className = 'prop-v';
    v.textContent = item.v;
    r.appendChild(k);
    r.appendChild(v);
    list.appendChild(r);
  });
}
document.getElementById('anFileBox').addEventListener('click', async () => {
  if (!anState.path) { toast('请先选择文件'); return; }
  if (!IS_HOST) { toast('文件属性（演示）'); return; }
  try {
    const rows = await callHost('file.props', { path: anState.path });
    renderProps(rows);
    openMask('propMask');
  } catch (e) {
    toast('读取属性失败：' + e.message);
  }
});
document.getElementById('propClose').addEventListener('click', () => closeMask('propMask'));
document.getElementById('propMask').addEventListener('click', e => { if (e.target.id === 'propMask') closeMask('propMask'); });
document.getElementById('wcontent').addEventListener('click', e => {
  const wlink = e.target.closest ? e.target.closest('a') : null;
  if (wlink) {
    e.preventDefault();
    const href = wlink.href || '';
    if (/^(https?:|mailto:)/i.test(href)) window.open(href, '_blank');
    return;
  }
  if (e.target.tagName === 'IMG') {
    document.getElementById('imgBig').src = e.target.src;
    openMask('imgMask');
  }
});
document.getElementById('imgClose').addEventListener('click', e => { e.stopPropagation(); closeMask('imgMask'); });
document.getElementById('imgMask').addEventListener('click', () => closeMask('imgMask'));

document.getElementById('inst2008').addEventListener('click', function () {
  if (IS_HOST) return;
  this.disabled = true; this.textContent = '安装中…';
  setTimeout(() => {
    document.getElementById('st2008').className = 'chip ok';
    document.getElementById('st2008').textContent = '正常';
    this.textContent = '已完成';
    toast('Visual C++ 2008 已安装');
  }, 1400);
});

document.getElementById('syncBtn').addEventListener('click', async function () {
  const ico = document.getElementById('syncIco');
  if (ico.classList.contains('spin')) return;
  if (IS_HOST) {
    ico.classList.add('spin');
    document.getElementById('syncTxt').textContent = '同步中…';
    this.disabled = true;
    try {
      const st = await callHost('wiki.sync');
      renderWiki(st);
      toast('知识库已更新');
    } catch (e) {
      toast('同步失败：' + e.message);
    } finally {
      ico.classList.remove('spin');
      document.getElementById('syncTxt').textContent = '同步数据';
      this.disabled = false;
    }
    return;
  }
  ico.classList.add('spin');
  document.getElementById('syncTxt').textContent = '同步中…';
  this.disabled = true;
  setTimeout(() => {
    ico.classList.remove('spin');
    document.getElementById('syncTxt').textContent = '同步数据';
    this.disabled = false;
    document.getElementById('syncMeta').textContent = '上次同步 2026-12-28';
    toast('知识库已更新至 2026-12-28');
  }, 1400);
});

document.querySelectorAll('.wcat').forEach(c => c.addEventListener('click', () => {
  if (IS_HOST) return;
  document.querySelectorAll('.wcat').forEach(x => x.classList.remove('active'));
  c.classList.add('active');
}));

let wikiPages = [];
let wikiIndex = 0;
function renderWiki(st) {
  wikiPages = (st && st.pages) || [];
  const cats = document.getElementById('wcats');
  const content = document.getElementById('wcontent');
  const meta = document.getElementById('syncMeta');
  if (st && st.syncedAt) meta.textContent = '上次同步 ' + st.syncedAt + (st.version ? ' · 数据 ' + st.version : '');
  cats.innerHTML = '';
  if (!wikiPages.length) {
    content.innerHTML = '<p>暂无 Wiki 数据，点击右上角「同步数据」重试。</p>';
    return;
  }
  const want = wikiPages.findIndex(p => p.title.indexOf('解压') >= 0);
  wikiIndex = want >= 0 ? want : 0;
  const catsArr = [];
  wikiPages.forEach((p, i) => {
    const b = document.createElement('button');
    b.className = 'wcat' + (i === wikiIndex ? ' active' : '');
    b.textContent = p.title;
    b.addEventListener('click', () => {
      wikiIndex = i;
      catsArr.forEach((x, j) => x.classList.toggle('active', j === i));
      content.innerHTML = wikiPages[i].content;
      content.scrollTop = 0;
    });
    catsArr.push(b);
    cats.appendChild(b);
  });
  content.innerHTML = wikiPages[wikiIndex].content;
  content.scrollTop = 0;
}

function renderRuntime(rows) {
  const box = document.getElementById('runtimeBox');
  if (!box) return;
  box.innerHTML = '';
  (rows || []).forEach(r => {
    const row = document.createElement('div');
    row.className = 'env-row';
    const name = document.createElement('div');
    name.innerHTML = '<div class="env-name"></div><div class="env-sub"></div>';
    name.querySelector('.env-name').textContent = r.name;
    name.querySelector('.env-sub').textContent = r.sub || '';
    const chip = document.createElement('span');
    chip.className = 'chip ' + (r.state === 'ok' ? 'ok' : 'bad');
    chip.textContent = r.state === 'ok' ? '正常' : '缺失';
    const btn = document.createElement('button');
    if (r.state === 'ok') {
      btn.className = 'btn sm ghost';
      btn.textContent = '已安装';
      btn.disabled = true;
    } else {
      btn.className = 'btn sm primary';
      btn.textContent = r.key === 'dx9' ? '修复' : '安装';
      btn.addEventListener('click', async () => {
        btn.disabled = true;
        btn.textContent = '处理中…';
        try {
          const res = await callHost('runtime.install', { key: r.key });
          toast(res.msg || '已处理');
          const fresh = await callHost('runtime.scan');
          renderRuntime(fresh);
        } catch (e) {
          toast('安装失败：' + e.message);
          btn.disabled = false;
          btn.textContent = r.key === 'dx9' ? '修复' : '安装';
        }
      });
    }
    row.appendChild(name);
    row.appendChild(chip);
    row.appendChild(btn);
    box.appendChild(row);
  });
}
document.getElementById('rescanBtn').addEventListener('click', async () => {
  if (!IS_HOST) { toast('重新检测完成（演示）'); return; }
  try {
    const rows = await callHost('runtime.scan');
    renderRuntime(rows);
    toast('重新检测完成');
  } catch (e) {
    toast('检测失败：' + e.message);
  }
});

function renderEngines(engines) {
  const box = document.getElementById('engineBox');
  if (!box || !engines) return;
  box.innerHTML = '';
  engines.forEach(e => {
    const row = document.createElement('div');
    row.className = 'eng-row';
    const name = document.createElement('div');
    name.className = 'eng-name';
    name.textContent = e.name;
    const desc = document.createElement('div');
    desc.className = 'eng-desc';
    desc.textContent = e.desc;
    const chip = document.createElement('span');
    chip.className = 'chip ' + (e.available ? (e.key === 'enc' ? 'accent' : 'ok') : 'bad');
    chip.textContent = e.available ? (e.stateText || '已内置') : (e.stateText || '不可用');
    row.appendChild(name);
    row.appendChild(desc);
    row.appendChild(chip);
    box.appendChild(row);
  });
}

function setAnPath(p) {
  if (!p) return;
  anState.path = p;
  anState.key = null;
  anState.runId++;
  anState.running = false;
  anRunBtn.disabled = false;
  anRunBtn.textContent = '开始分析';
  if (IS_HOST) callHost('analyze.cancel').catch(() => {});
  const name = p.split(/[\\/]/).pop();
  document.getElementById('anName').textContent = name;
  document.getElementById('anSub').textContent = p;
  anRoot.classList.remove('ghost');
  anRoot.innerHTML = '<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M6 3h8l4 4v14H6z"/><path d="M14 3v4h4"/></svg>' + name;
  document.getElementById('hexWrap').classList.remove('show');
  document.getElementById('hexdump').textContent = '';
  resetAnView();
  setAnStatus('已选择文件，点击「开始分析」', '');
}
function setupHostAnalyzeUi() {
  const files = document.getElementById('anFiles');
  files.innerHTML = '<button class="fchip" id="anChoose">选择文件…</button>';
  document.getElementById('anChoose').addEventListener('click', async () => {
    try {
      const picked = await callHost('pickFile');
      if (!picked || !picked.length) return;
      setAnPath(picked[0]);
    } catch (e) {
      toast('选择文件失败：' + e.message);
    }
  });
}

function handleAnalyzeEvent(d) {
  if (!d) return;
  if (d.type === 'status') {
    setAnStatus(d.text || '分析中…', 'run');
  } else if (d.type === 'leaf') {
    if (bMeta[d.branch]) addLeaf(d.branch, d.text);
    setAnStatus('分析中…', 'run');
  } else if (d.type === 'ask') {
    anAskTxt.textContent = d.text;
    anAsk.classList.add('show');
    anRunBtn.disabled = false;
    anRunBtn.textContent = '重新分析';
  } else if (d.type === 'done') {
    finishAnalysis(d.text || '分析完成');
  }
}

function handleHostEvent(name, data) {
  switch (name) {
    case 'toast': toast(data); break;
    case 'filesDropped': {
      const paths = (data && data.paths) || [];
      if (!paths.length) break;
      if (currentPage === 'analyze') {
        setAnPath(paths[0]);
        runAnalysis();
      } else {
        startTasks(paths);
      }
      break;
    }
    case 'task': applyTaskSnapshot(data); break;
    case 'ratings': {
      // 后台 24 小时评分刷新推送：合并进内存评分表并刷新导航页
      const r = data && data.ratings;
      if (r) {
        Object.keys(r).forEach(k => { nvRatings[k] = r[k] || null; });
        if (nvData) renderNav();
      }
      break;
    }
    case 'askPassword': handleHostAskPassword(data); break;
    case 'analyze': handleAnalyzeEvent(data); break;
    case 'pw.progress': {
      const recOpen = document.getElementById('recMask').classList.contains('show');
      const hint = document.getElementById(recOpen ? 'recHint' : 'pwHint');
      if (hint) {
        hint.style.color = 'var(--muted)';
        const sp = data.speed ? ('　' + Math.round(data.speed).toLocaleString() + ' 次/秒') : '';
        hint.textContent = (data.msg || '恢复中…') + (data.tries ? ('　已试 ' + data.tries.toLocaleString() + ' 个' + sp) : '');
      }
      break;
    }
  }
}

function applyHostState(st) {
  hostState = st;
  const s = st.settings || {};
  if (st.version) document.getElementById('appVer').textContent = 'v' + st.version;
  if (s.updateRepo) document.getElementById('repoVal').textContent = s.updateRepo;
  if (s.theme) setTheme(s.theme);
  applyLookSettings(s.bgBrightness == null ? 38 : s.bgBrightness, s.cardBrightness == null ? 38 : s.cardBrightness, s.cardBlur == null ? 70 : s.cardBlur);
  if (s.customBg) {
    customBg.url = s.customBg;
    customBg.fx = 0; customBg.fy = 0; customBg.zoom = 1;
    customSw.classList.add('has');
    customSw.style.backgroundImage = 'url("' + s.customBg + '")';
    if (s.theme === 'custom') setTheme('custom');
  }
  const lockBtn = document.getElementById('lockToggle');
  lockBtn.classList.toggle('on', !!s.aspectLocked);
  outputDir = s.outputDir || '';
  updateDirUI();
  if (s.afterAction) document.getElementById('doneActionVal').textContent = s.afterAction;
  renderEngines(st.engines);
  renderRuntime(st.runtime);
  renderWiki(st.wiki);
  setupHostAnalyzeUi();
  document.getElementById('sampleCard').style.display = 'none';
  demoCard.style.display = 'none';
  const dirOpts = document.querySelector('.dir-opts');
  if (dirOpts) dirOpts.innerHTML = '<button class="dir-opt" id="dirBrowseBtn">浏览文件夹…<small>推荐</small></button>';
  const browse = document.getElementById('dirBrowseBtn');
  if (browse) browse.addEventListener('click', async () => {
    const p = await callHost('pickFolder').catch(() => null);
    if (p) document.getElementById('dirInput').value = p;
  });
}

async function hostInit() {
  try {
    const st = await callHost('init');
    applyHostState(st);
    if (st.runtime == null || st.engines == null) {
      const rows = await callHost('runtime.scan').catch(() => null);
      if (rows) renderRuntime(rows);
    }
  } catch (e) {
    toast('初始化失败：' + e.message);
  }
}

document.addEventListener('keydown', e => {
  if (e.ctrlKey && e.key === ',') { e.preventDefault(); go('settings'); }
  if (e.key === 'Escape') { closeMask('helpMask'); closeMask('pwMask'); closeMask('cropMask'); closeMask('dirMask'); closeMask('propMask'); closeMask('imgMask'); closeMask('nvDetailMask'); closeMask('groupMask'); updPop.classList.remove('show'); }
});

if (IS_HOST) {
  document.querySelectorAll('.win-ctrl').forEach((el, i) => {
    el.style.pointerEvents = 'auto';
    el.style.cursor = 'pointer';
    el.addEventListener('click', () => {
      const op = i === 0 ? 'min' : i === 1 ? 'max' : 'close';
      callHost('window', { op }).catch(() => {});
    });
  });
  const tb = document.querySelector('.titlebar');
  tb.addEventListener('mousedown', e => {
    if (e.button !== 0) return;
    if (e.target.closest('button') || e.target.closest('.win-ctrl')) return;
    callHost('window', { op: 'drag' }).catch(() => {});
  });
  tb.addEventListener('dblclick', e => {
    if (e.target.closest('button') || e.target.closest('.win-ctrl')) return;
    callHost('window', { op: 'max' }).catch(() => {});
  });
}


const NV_URL = 'https://heyue-org.github.io/web/assets/nav-pages/data.json';
const NV_DETAIL = 'https://heyue-org.github.io/web/detail.html#';
const NV_RATE_API = 'https://heyue-rating-worker.heyue-rating-api.workers.dev/ratings';
const NV_GROUPS = [
  ['— 资源站 —', [['gal', 'GAL'], ['voice_music', '音声/音乐'], ['comic_illustration', '漫画/插画/本子'], ['hub', '综合资源站'], ['gal-info', 'GAL情报/入正'], ['ln', '轻小说'], ['anime', '动漫'], ['mmd', 'MMD']]],
  ['— 工具 —', [['wiki', 'WIKI'], ['acg-nav', '二次元导航站'], ['tools', '工具'], ['search', '搜索引擎'], ['valhalla', '英灵殿']]]
];
let nvData = null, nvCat = 'gal', nvCatLabel = 'GAL', nvCols = 4, nvQuery = '', nvSort = 'default', nvLoading = false;
const nvRatings = {};
function nvRatingKey(it) {
  if (it.uid && String(it.uid).trim()) return 'uid:' + String(it.uid).trim();
  return 'site:' + (it.name || '') + '_' + String(it.url || '').replace(/\s+/g, '_');
}
async function nvFetchRatings(items) {
  const missing = [];
  items.forEach(it => {
    const k = nvRatingKey(it);
    if (!(k in nvRatings) && !missing.includes(k)) missing.push(k);
  });
  if (!missing.length) return;
  try {
    let txt;
    if (IS_HOST) txt = await callHost('nav.ratings', { keys: missing });
    else {
      const r = await fetch(NV_RATE_API, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ keys: missing }) });
      txt = await r.text();
    }
    const data = JSON.parse(txt || '{}');
    missing.forEach(k => { nvRatings[k] = data[k] || null; });
  } catch (e) {
    missing.forEach(k => { if (!(k in nvRatings)) nvRatings[k] = null; });
  }
}
function nvStarsHtml(score) {
  const s = score > 0 ? Math.max(0, Math.min(5, Math.round(score))) : 0;
  let h = '';
  for (let i = 0; i < 5; i++) h += '<span class="nv-star' + (i < s ? ' on' : '') + '" data-nvrate="1">★</span>';
  return h;
}
function nvEsc(v) {
  return String(v == null ? '' : v).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}
function buildNavSide() {
  const side = document.getElementById('nvSide');
  side.innerHTML = '';
  NV_GROUPS.forEach(([label, cats]) => {
    const l = document.createElement('div');
    l.className = 'nv-label';
    l.textContent = label;
    side.appendChild(l);
    cats.forEach(([key, name]) => {
      const b = document.createElement('button');
      b.className = 'nv-cat' + (key === nvCat ? ' on' : '');
      b.textContent = name;
      b.addEventListener('click', () => {
        nvCat = key; nvCatLabel = name;
        document.querySelectorAll('#nvSide .nv-cat').forEach(x => x.classList.toggle('on', x === b));
        renderNav();
      });
      side.appendChild(b);
    });
  });
}
function renderNav() {
  const grid = document.getElementById('nvGrid');
  const title = document.getElementById('nvTitle');
  const count = document.getElementById('nvCount');
  title.textContent = nvCatLabel;
  if (!nvData) {
    if (nvLoading) {
      grid.innerHTML = '<div class="nv-empty">正在加载站点数据…</div>';
    } else {
      grid.innerHTML = '<div class="nv-empty">站点数据加载失败<br><button class="btn sm ghost" id="nvRetry">重试</button></div>';
      const r = document.getElementById('nvRetry');
      if (r) r.addEventListener('click', loadNav);
    }
    count.textContent = '共 0 个站点';
    return;
  }
  let items = (nvData[nvCat] || []).slice();
  const q = nvQuery.trim().toLowerCase();
  if (q) {
    items = items.filter(it => {
      const rel = Object.entries(it.related || {}).map(([k, v]) => k + ' ' + v).join(' ');
      return [it.name, it.url, it.remark, it.issue, it.uid, rel].some(x => String(x || '').toLowerCase().includes(q));
    });
  }
  if (nvSort === 'az') items.sort((a, b) => String(a.name || '').localeCompare(String(b.name || ''), 'zh-CN'));
  count.textContent = '共 ' + items.length + ' 个站点';
  grid.style.gridTemplateColumns = 'repeat(' + nvCols + ',1fr)';
  if (!items.length) {
    grid.innerHTML = '<div class="nv-empty">这个分类还没有站点</div>';
    return;
  }
  grid.style.gridTemplateColumns = 'repeat(' + nvCols + ',minmax(0,1fr))';
  const pending = items.some(it => !(nvRatingKey(it) in nvRatings));
  grid.innerHTML = items.map(it => {
    const rels = Object.entries(it.related || {}).map(([k, v]) => '<a class="nv-link" target="_blank" rel="noopener" href="' + nvEsc(v) + '">' + nvEsc(k) + '</a>').join('');
    const rk = nvRatingKey(it);
    const rt = nvRatings[rk];
    const ratingHtml = '<div class="nv-row nv-rate" data-nvrate="1"><span class="nv-k">评分</span><span class="nv-stars" data-nvrate="1">' + nvStarsHtml(rt ? rt.score : 0) + '</span><span class="nv-rate-info" data-nvrate="1">' + (rt ? ('<b>' + rt.score + '</b> (' + rt.count + ')') : (rk in nvRatings ? '暂无评分' : '加载中…')) + '</span></div>';
    const detail = NV_DETAIL + encodeURIComponent(nvCat) + '/' + encodeURIComponent(it.uid || '');
    return '<div class="nv-card">' +
      '<div><a class="nv-name" target="_blank" rel="noopener" href="' + nvEsc(it.url || '#') + '" title="' + nvEsc(it.name) + '">' + nvEsc(it.name || '未命名') + '</a>' +
      '<div class="nv-uid">UID: ' + nvEsc(it.uid || '') + '</div></div>' +
      '<div class="nv-row"><span class="nv-k">网址</span><a class="nv-link" target="_blank" rel="noopener" href="' + nvEsc(it.url || '#') + '">' + nvEsc(it.url || '') + '</a></div>' +
      (Object.keys(it.related || {}).length ? '<div class="nv-row"><span class="nv-k">相关</span><div class="nv-rel">' + rels + '</div></div>' : '') +
      (it.remark ? '<div class="nv-row"><span class="nv-k">备注</span><span>' + nvEsc(it.remark) + '</span></div>' : '') +
      (it.issue ? '<div class="nv-row"><span class="nv-k">状态</span><span>' + nvEsc(it.issue) + '</span></div>' : '') +
      ratingHtml +
      '<a class="nv-btn" data-nvdetail="1" data-nv-cat="' + nvEsc(nvCat) + '" data-nv-uid="' + nvEsc(it.uid || '') + '" href="#">详情页</a>' +
      '</div>';
  }).join('');
  if (pending) {
    nvFetchRatings(items).then(() => { if (nvData) renderNav(); });
  }
}
let nvVersion = '';
let nvUpdatedAt = '';
let nvUpdateChecked = false;
let nvRefreshing = false;

async function loadNav() {
  if (nvData || nvLoading) return;
  nvLoading = true;
  renderNav();
  try {
    let txt = '';
    if (IS_HOST) {
      // 优先读本地缓存，缓存不存在时才联网拉取
      const c = await callHost('nav.cache').catch(() => null);
      if (c && c.text) { txt = c.text; nvVersion = c.version || ''; nvUpdatedAt = c.updatedAt || ''; }
      if (!txt) {
        const r = await callHost('nav.fetch');
        if (typeof r === 'string') txt = r;
        else if (r && r.text) { txt = r.text; nvVersion = r.version || ''; nvUpdatedAt = r.updatedAt || ''; }
      }
    } else {
      txt = await (await fetch(NV_URL)).text();
    }
    nvData = JSON.parse(txt);
  } catch (e) {
    nvData = null;
  }
  nvLoading = false;
  renderNav();
  if (nvData) checkNavDataUpdate();
}

async function checkNavDataUpdate() {
  if (!IS_HOST || nvUpdateChecked) return;
  nvUpdateChecked = true;
  try {
    const r = await callHost('data.check');
    const btn = document.getElementById('nvRefresh');
    if (btn && r && r.nav && r.nav.hasUpdate) {
      btn.classList.add('hasupd');
      btn.title = '发现新数据 ' + r.nav.latest + '（当前 ' + (r.nav.current || '—') + '）';
    }
  } catch (e) { }
}

document.getElementById('nvRefresh').addEventListener('click', async () => {
  if (nvRefreshing) return;
  if (!IS_HOST) { toast('演示模式：已是最新导航数据'); return; }
  const btn = document.getElementById('nvRefresh');
  const txtEl = document.getElementById('nvRefreshTxt');
  const icoEl = document.getElementById('nvRefreshIco');
  nvRefreshing = true;
  btn.disabled = true;
  icoEl.classList.add('spin');
  txtEl.textContent = '更新中…';
  try {
    const r = await callHost('nav.fetch');
    const payload = typeof r === 'string' ? r : (r && r.text) || '';
    if (!payload) throw new Error('返回数据为空');
    nvData = JSON.parse(payload);
    nvVersion = (r && r.version) || '';
    nvUpdatedAt = (r && r.updatedAt) || '';
    btn.classList.remove('hasupd');
    btn.title = '导航数据' + (nvVersion ? ' ' + nvVersion : '') + (nvUpdatedAt ? ' · ' + nvUpdatedAt : '');
    renderNav();
    toast('导航数据已更新' + (nvVersion ? '（' + nvVersion + '）' : ''));
  } catch (e) {
    toast('更新失败：' + e.message);
  } finally {
    nvRefreshing = false;
    btn.disabled = false;
    icoEl.classList.remove('spin');
    txtEl.textContent = '更新数据';
  }
});

function openNvDetail(cat, uid) {
  const items = (nvData && nvData[cat]) || [];
  const it = items.find(x => String(x.uid || '') === String(uid));
  if (!it) { toast('未找到站点信息'); return; }
  const rk = nvRatingKey(it);
  const rt = nvRatings[rk];
  const related = Object.entries(it.related || {}).map(([k, v]) => '<a class="nv-link" target="_blank" rel="noopener" href="' + nvEsc(v) + '">' + nvEsc(k) + '</a>').join('　');
  const community = Object.entries(it.community || {}).map(([k, v]) => '<a class="nv-link" target="_blank" rel="noopener" href="' + nvEsc(v) + '">' + nvEsc(k) + '</a>').join('　');
  const logo = it.logo && String(it.logo).trim() ? '<img class="nv-d-logo" src="' + nvEsc(it.logo.trim()) + '" alt="">' : '';
  let html = '<div class="nv-d-head">' + logo + '<div><div class="nv-d-title">' + nvEsc(it.name || '未命名') + '</div><div class="nv-d-uid">UID: ' + nvEsc(it.uid || '') + ' · ' + nvEsc(nvCatLabel) + '</div></div></div>';
  html += '<div class="nv-d-row"><div class="nv-d-k">网址</div><div class="nv-d-v"><a class="nv-link" target="_blank" rel="noopener" href="' + nvEsc(it.url || '#') + '">' + nvEsc(it.url || '') + '</a></div></div>';
  if (related) html += '<div class="nv-d-row"><div class="nv-d-k">相关链接</div><div class="nv-d-v">' + related + '</div></div>';
  if (community) html += '<div class="nv-d-row"><div class="nv-d-k">社区</div><div class="nv-d-v">' + community + '</div></div>';
  if (it.tag) html += '<div class="nv-d-row"><div class="nv-d-k">标签</div><div class="nv-d-v">' + nvEsc(it.tag) + '</div></div>';
  if (it.remark) html += '<div class="nv-d-row"><div class="nv-d-k">备注</div><div class="nv-d-v">' + nvEsc(it.remark) + '</div></div>';
  if (it.issue) html += '<div class="nv-d-row"><div class="nv-d-k">状态</div><div class="nv-d-v">' + nvEsc(it.issue) + '</div></div>';
  html += '<div class="nv-d-row" data-nvrate="1" style="cursor:pointer"><div class="nv-d-k">评分</div><div class="nv-d-v"><span class="nv-stars" data-nvrate="1">' + nvStarsHtml(rt ? rt.score : 0) + '</span> <span class="nv-rate-info" data-nvrate="1">' + (rt ? ('<b>' + rt.score + '</b> (' + rt.count + ')') : '暂无评分') + '</span></div></div>';
  html += '<div class="nv-d-actions"><a class="btn primary" target="_blank" rel="noopener" href="' + nvEsc(it.url || '#') + '">访问网站</a><button class="btn ghost" id="nvDetailClose">关闭</button></div>';
  document.getElementById('nvDetailBody').innerHTML = html;
  document.getElementById('nvDetailClose').addEventListener('click', () => closeMask('nvDetailMask'));
  openMask('nvDetailMask');
}

(function initNavUi() {
  buildNavSide();
  document.getElementById('nvGrid').addEventListener('click', e => {
    if (e.target.closest('[data-nvrate]')) {
      e.preventDefault();
      toast('仅可在网页端参与评分');
      return;
    }
    const db = e.target.closest('[data-nvdetail]');
    if (db) {
      e.preventDefault();
      openNvDetail(db.dataset.nvCat, db.dataset.nvUid);
    }
  });
  document.getElementById('nvDetailMask').addEventListener('click', e => {
    if (e.target.id === 'nvDetailMask') closeMask('nvDetailMask');
    else if (e.target.closest('[data-nvrate]')) { e.preventDefault(); toast('仅可在网页端参与评分'); }
  });
  document.getElementById('nvSearch').addEventListener('input', e => { nvQuery = e.target.value; renderNav(); });
  document.getElementById('nvSort').addEventListener('change', e => { nvSort = e.target.value; renderNav(); });
  document.getElementById('nvCols').addEventListener('click', () => {
    nvCols = nvCols === 4 ? 3 : nvCols === 3 ? 5 : 4;
    document.getElementById('nvCols').textContent = nvCols + ' 列';
    renderNav();
  });
  renderNav();
})();

go('tasks');
if (IS_HOST) hostInit();
