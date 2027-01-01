const IS_HOST = !!(window.chrome && window.chrome.webview);
const root = document.documentElement;
if (IS_HOST) root.setAttribute('data-host', '1');
const win = document.getElementById('win');

let hostState = null;
let reqSeq = 0;
const pendingReqs = new Map();

function callHost(action, payload, protocolVersion) {
  if (!IS_HOST) return Promise.reject(new Error('no host'));
  const pv = protocolVersion == null ? 1 : protocolVersion;
  return new Promise((resolve, reject) => {
    const id = ++reqSeq;
    pendingReqs.set(id, { resolve, reject, pv });
    try {
      if (pv >= 2) window.chrome.webview.postMessage({ type: 'request', protocolVersion: pv, requestId: id, action, params: payload || {} });
      else window.chrome.webview.postMessage({ id, action, payload: payload || {} });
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
    if (msg.type === 'response' && msg.requestId != null && pendingReqs.has(msg.requestId)) {
      const p = pendingReqs.get(msg.requestId);
      pendingReqs.delete(msg.requestId);
      if (msg.status === 'ok') p.resolve(msg.data);
      else {
        const er = msg.error && typeof msg.error === 'object' ? msg.error : { message: String(msg.error || '操作失败') };
        const err = new Error(er.message || '操作失败');
        if (er.code) err.code = er.code;
        p.reject(err);
      }
      return;
    }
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
// 模块会改变按钮的实际高度，选中框以当前布局为准。

let currentPage = 'tasks';
// Only page keys belong to shell history. Never keep a detached module or its session.
let backPages = [], forwardPages = [], moduleNavigation = null;
function rememberPage(stack, name) {
  if (stack.at(-1) !== name) stack.push(name);
  if (stack.length > 100) stack.shift();
}
function forgetPage(name) {
  backPages = backPages.filter(v => v !== name);
  forwardPages = forwardPages.filter(v => v !== name);
}
function travel(step) {
  if (railDrag || document.querySelector('.mask.show, dialog[open], #updatePop.show')) return;
  const page = currentPage.startsWith('mod-') ? modulePages.get(currentPage.slice(4))?.page : null;
  if (page?.hasAttribute('aria-busy') || page?.shadowRoot?.querySelector('dialog[open], .surface[inert]')) return;
  if (moduleNavigation?.move(step)) return;
  const from = step < 0 ? backPages : forwardPages;
  while (from.length) {
    const name = from.pop();
    if (name === currentPage || (name.startsWith('mod-') && !modulePages.has(name.slice(4)))) continue;
    rememberPage(step < 0 ? forwardPages : backPages, currentPage);
    go(name, true);
    break;
  }
}
if (IS_HOST) {
  // WebView2 owns the child HWND. Handle its composed events once, including Shadow DOM.
  // Suppress the release/default browser action too, but only move on the press.
  for (const type of ['mousedown', 'mouseup', 'auxclick']) window.addEventListener(type, e => {
    if (e.button !== 3 && e.button !== 4) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    if (type === 'mousedown' && !(e.buttons & 7)) travel(e.button === 3 ? -1 : 1);
  }, true);
}
function go(name, replay = false) {
  const previous = currentPage;
  if (name !== previous) {
    if (!replay) {
      if (!previous.startsWith('mod-') || modulePages.has(previous.slice(4))) rememberPage(backPages, previous);
      forwardPages.length = 0;
    }
    moduleNavigation = null;
  }
  currentPage = name;
  pages.forEach(p => p.classList.toggle('active', p.id === 'page-' + name));
  navs.forEach(n => n.classList.toggle('active', n.dataset.page === name));
  modulePages.forEach(r => {
    r.page.classList.toggle('active', r.page.id === 'page-' + name);
    r.nav.classList.toggle('active', r.nav.dataset.page === name);
  });
  alignNavPill();
  if (IS_HOST && name !== previous) {
    const token = ++moduleViewToken;
    if (previous.startsWith('mod-')) {
      const previousPage = modulePages.get(previous.slice(4))?.page;
      previousPage?.shadowRoot?.replaceChildren();
      callHost('module.page.close').catch(() => {});
    }
    if (name.startsWith('mod-')) {
      const id = name.slice(4);
      const rec = modulePages.get(id);
      if (!rec) { go('settings'); return; }
      openModulePage(id, rec.page, token);
    }
  }
  if (name === 'nav') loadNav();
  if (name === 'settings') { refreshDataStatus(); refreshPending(); refreshModules(true); }
}
navs.forEach(n => n.addEventListener('click', () => go(n.dataset.page)));
document.getElementById('gearBtn').addEventListener('click', () => go('settings'));

const modulePages = new Map();
let moduleViewToken = 0;
// Only compiled, first-party resources. Never derive a script URL from module metadata.
const officialViews = new Map([['gamecenter', 'GameCenter'], ['translation', 'Translation']]);
const viewResources = new Map();
function officialResource(file) {
  if (!viewResources.has(file)) {
    const pending = fetch('/official/' + file).then(response => {
      if (!response.ok) throw new Error('无法加载内置视图');
      return response.text();
    }).catch(error => { viewResources.delete(file); throw error; });
    viewResources.set(file, pending);
  }
  return viewResources.get(file);
}
async function loadOfficialView(id) {
  const name = officialViews.get(id);
  const [bridge, view, html, base, skin] = await Promise.all([
    import('/official/bridge.js'), import('/official/' + name + '.js'),
    officialResource(name + '.html'), officialResource('module.css'), officialResource('skin.css')
  ]);
  const doc = new DOMParser().parseFromString(html, 'text/html');
  doc.querySelectorAll('script,link').forEach(el => el.remove());
  const sheet = new CSSStyleSheet();
  sheet.replaceSync(base + '\n' + skin);
  return { create: bridge.createModuleUI, mount: view['mount' + name], sheet, body: doc.body };
}
const officialTemplates = new Map();
function officialTemplate(id) {
  if (!officialTemplates.has(id)) {
    officialTemplates.set(id, loadOfficialView(id).catch(error => { officialTemplates.delete(id); throw error; }));
  }
  return officialTemplates.get(id);
}
async function openModulePage(id, page, token) {
  const active = () => token === moduleViewToken && page.isConnected;
  page.setAttribute('aria-busy', 'true');
  try {
    if (!officialViews.has(id)) {
      if (!await callHost('module.page.open', moduleBounds(id))) throw new Error('模块不可用');
      return;
    }
    // Mount the already-prepared controls before the host round trip. Only
    // business requests depend on the session, not the first paint.
    const opening = callHost('module.ui.open', { id }).catch(() => null);
    const template = await officialTemplate(id);
    if (!active()) return;
    const scope = page.shadowRoot || page.attachShadow({ mode: 'open' });
    const surface = document.createElement('div');
    surface.className = 'surface';
    surface.append(...template.body.cloneNode(true).childNodes);
    scope.adoptedStyleSheets = [template.sheet];
    scope.replaceChildren(surface);
    page.scrollTop = 0;
    let serial = 0;
    const request = async (action, params) => {
      const session = await opening;
      if (!active() || !session) return null;
      const message = { source: 'hy-module', id, requestId: ++serial, action, params };
      if (JSON.stringify(message).length > 250000) throw new Error('本次内容过长，请分批保存。');
      const reply = await callHost('module.ui.call', { session, message });
      if (!active() || reply?.source !== 'hy-host' || reply.id !== id || reply.requestId !== message.requestId) return null;
      return reply;
    };
    const branch = () => { if (active()) forwardPages.length = 0; };
    moduleNavigation = template.mount(template.create(surface, request, branch));
    if (!await opening) throw new Error('模块不可用');
  } catch (error) {
    if (active()) moduleViewFailed(id);
  } finally {
    if (active() || !page.classList.contains('active')) page.removeAttribute('aria-busy');
  }
}
function moduleBounds(id) {
  const box = document.querySelector('.main').getBoundingClientRect();
  return { id, left: box.left, top: box.top, right: Math.max(0, innerWidth - box.right), bottom: Math.max(0, innerHeight - box.bottom) };
}
function moduleViewFailed(id) {
  if (currentPage !== 'mod-' + id) return;
  go('settings', true);
  forgetPage('mod-' + id);
  toast('模块页面加载失败，请检查模块文件或重新启用');
}
window.addEventListener('resize', () => {
  if (IS_HOST && currentPage.startsWith('mod-') && !officialViews.has(currentPage.slice(4))) callHost('module.page.layout', moduleBounds(currentPage.slice(4))).catch(() => {});
});
function hasModulePage(m) {
  return !!(m && m.id && m.webEntry && m.state === 'enabled' && m.runtimeState === 'running');
}
const TRANSLATE_ICON = '<svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M2 5.5h13M8.5 2.5v3M12 5.5C11.4 10 7.8 14.5 2.5 17M5 8c1.2 3.1 3.4 5.4 6.3 7.3M12 21l4.7-11h.7L22 21m-8.2-4h6.4"/></svg>';
const MODULE_NAV_ICON = '<svg width="21" height="21" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path d="M4 7.5 12 3l8 4.5v9L12 21l-8-4.5z"/><path d="M4 7.5 12 12l8-4.5M12 12v9"/></svg>';
function alignNavPill() {
  const active = document.querySelector('.rail .nav.active');
  if (!active || !active.offsetHeight) return;
  pill.style.height = active.offsetHeight + 'px';
  pill.style.transform = 'translateY(' + (active.offsetTop - pill.offsetTop) + 'px)';
}
const railObserver = new ResizeObserver(alignNavPill);
railObserver.observe(navs[0]);

const sideRail = pill.parentElement;
const railOrderKey = 'hy_rail_order_v1';
const builtInPages = navs.map(b => b.dataset.page);
function readRailOrder() {
  try {
    const ids = JSON.parse(localStorage.getItem(railOrderKey));
    if (Array.isArray(ids) && ids.length <= 256 && new Set(ids).size === ids.length &&
        builtInPages.every(id => ids.includes(id)) && ids.every(id => typeof id === 'string' &&
          (builtInPages.includes(id) || /^mod-[a-zA-Z0-9_.-]{1,128}$/.test(id)))) return ids;
  } catch {}
  return [];
}
let railPreference = readRailOrder();
function orderedRailIds() {
  const ids = railPreference.length ? [...railPreference] : [...builtInPages];
  const modules = [...modulePages.values()].sort((a,b) => a.rank - b.rank || a.nav.dataset.page.localeCompare(b.nav.dataset.page));
  const additions = modules.map(m => m.nav.dataset.page).filter(id => !ids.includes(id));
  ids.splice(Math.min(ids.indexOf('nav'), ids.indexOf('settings')), 0, ...additions);
  return ids;
}
function applyRailOrder() {
  const buttons = new Map([...sideRail.querySelectorAll('.nav')].map(b => [b.dataset.page,b]));
  let previous = pill;
  for (const id of orderedRailIds()) {
    const button = buttons.get(id);
    if (!button) continue;
    if (previous.nextElementSibling !== button) previous.after(button);
    previous = button;
  }
  alignNavPill();
  renderRailEditor();
}
const railEditor = document.getElementById('railEditor');
const railList = document.getElementById('railList');
const railToggle = document.getElementById('railToggle');
const railReset = document.getElementById('railReset');
const railStatus = document.getElementById('railStatus');
let railDrag = null;
function renderRailEditor() {
  railDrag = null;
  const buttons = [...sideRail.querySelectorAll('.nav')];
  document.getElementById('railSummary').textContent = buttons.map(b => b.querySelector('span').textContent).join(' · ');
  if (railEditor.hidden) return;
  railList.replaceChildren();
  railStatus.textContent = '拖动名称或点击上下箭头调整顺序，自动保存。';
  buttons.forEach((button,index) => {
    const id = button.dataset.page, name = button.querySelector('span').textContent;
    const row = document.createElement('li');
    row.dataset.railId = id;
    const handle = document.createElement('span');
    handle.className = 'rail-handle';
    handle.append(button.querySelector('svg').cloneNode(true), name);
    row.append(handle);
    for (const delta of [-1,1]) {
      const arrow = document.createElement('button');
      arrow.type = 'button';
      arrow.dataset.move = String(delta);
      arrow.title = (delta < 0 ? '上移' : '下移') + name;
      arrow.setAttribute('aria-label', arrow.title);
      arrow.disabled = !buttons[index + delta];
      arrow.innerHTML = '<svg aria-hidden="true" width="16" height="16" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><path d="M3 10l5-5 5 5"/></svg>';
      if (delta > 0) arrow.firstChild.style.transform = 'rotate(180deg)';
      arrow.onclick = () => {
        const next = index + delta;
        moveRailItem(id, next);
        const target = railList.children[next];
        const same = target.querySelector(`[data-move="${delta}"]`);
        (same.disabled ? target.querySelector('button:enabled') : same).focus();
      };
      row.append(arrow);
    }
    railList.append(row);
  });
}
function saveRailOrder(ids) {
  try {
    if (ids.length) localStorage.setItem(railOrderKey, JSON.stringify(ids));
    else localStorage.removeItem(railOrderKey);
  } catch { toast('无法保存侧栏顺序，请检查本地存储。'); applyRailOrder(); return false; }
  railPreference = ids;
  applyRailOrder();
  return true;
}
function moveRailItem(id, next) {
  const visible = [...sideRail.querySelectorAll('.nav')].map(b => b.dataset.page);
  const from = visible.indexOf(id);
  if (from < 0 || !visible[next] || next === from) return;
  const slots = new Set(visible);
  visible.splice(from,1);
  visible.splice(next,0,id);
  let i = 0;
  // 暂时禁用的模块不参与移动，重新启用时返回原来的位置。
  if (saveRailOrder(orderedRailIds().map(key => slots.has(key) ? visible[i++] : key)))
    railStatus.textContent = `顺序已保存，${sideRail.querySelectorAll('.nav')[next].textContent.trim()}已移到第 ${next + 1} 位。`;
}
railToggle.onclick = () => {
  const show = railEditor.hidden;
  railEditor.hidden = railReset.hidden = !show;
  railToggle.setAttribute('aria-expanded', String(show));
  railToggle.textContent = show ? '完成' : '调整排序';
  renderRailEditor();
};
railReset.onclick = () => { if (saveRailOrder([])) railStatus.textContent = '已恢复默认顺序。'; };
railList.onpointerdown = e => {
  if (e.button !== 0 || !e.isPrimary || !e.target.closest('.rail-handle')) return;
  const row = e.target.closest('li');
  railList.setPointerCapture(e.pointerId);
  railDrag = { pointer: e.pointerId, row };
  row.classList.add('moving');
};
railList.onpointermove = e => {
  if (railDrag?.pointer !== e.pointerId) return;
  const {row} = railDrag;
  const before = [...railList.children].find(el => {
    const r = el.getBoundingClientRect();
    return el !== row && e.clientY < r.top + r.height / 2;
  }) || null;
  if (row.nextElementSibling !== before) railList.insertBefore(row,before);
};
railList.onpointerup = e => {
  if (railDrag?.pointer !== e.pointerId) return;
  const {row} = railDrag;
  railDrag = null;
  row.classList.remove('moving');
  moveRailItem(row.dataset.railId,[...railList.children].indexOf(row));
};
railList.onlostpointercapture = railList.onpointercancel = e => {
  if (railDrag?.pointer === e.pointerId) renderRailEditor();
};
window.addEventListener('keydown', e => { if (e.key === 'Escape' && railDrag) renderRailEditor(); });
applyRailOrder();
function syncModuleSection() {
  const sec = document.getElementById('moduleSection');
  if (!sec) return;
  sec.style.display = moduleData.length ? '' : 'none';
}
function registerModulePages(modules) {
  const list = Array.isArray(modules) ? modules.filter(hasModulePage) : [];
  if (list.length) {
    const rail = document.querySelector('.rail');
    const main = document.querySelector('.main');
    list.forEach(m => {
      const id = String(m.id);
      if (modulePages.has(id)) return;
      const key = 'mod-' + id;
      const nav = document.createElement('button');
      nav.className = 'nav';
      nav.dataset.page = key;
      nav.innerHTML = (id === 'translation' ? TRANSLATE_ICON : MODULE_NAV_ICON) + '<span></span>';
      nav.querySelector('span').textContent = m.name || id;
      nav.addEventListener('click', () => go(key));
      rail.appendChild(nav);
      const page = document.createElement('section');
      page.className = 'page';
      page.id = 'page-' + key;
      page.dataset.modId = id;
      main.appendChild(page);
      if (IS_HOST && officialViews.has(id)) officialTemplate(id).catch(() => {});
      modulePages.set(id, { nav, page, rank: Number(m.navOrder) || 0 });
    });
    applyRailOrder();
  }
  syncModuleSection();
}
function removeModulePages(id) {
  const key = String(id);
  const rec = modulePages.get(key);
  if (rec) {
    if (rec.nav.parentNode) rec.nav.parentNode.removeChild(rec.nav);
    if (rec.page.parentNode) rec.page.parentNode.removeChild(rec.page);
    modulePages.delete(key);
    forgetPage('mod-' + key);
    applyRailOrder();
    if (currentPage === 'mod-' + key) go('settings');
  }
  syncModuleSection();
}

const MODULE_STATE_META = {
  not_installed: { label: '未安装', tone: 'done' },
  downloading: { label: '下载中', tone: 'accent' },
  pending_install: { label: '待安装', tone: 'accent' },
  installing: { label: '安装中', tone: 'accent' },
  updating: { label: '更新中', tone: 'accent' },
  installed: { label: '已安装', tone: 'accent' },
  enabled: { label: '已启用', tone: 'ok' },
  disabled: { label: '已停用', tone: 'done' },
  install_failed: { label: '安装失败', tone: 'err' },
  update_failed: { label: '更新失败', tone: 'err' },
  incompatible: { label: '不兼容', tone: 'warn' },
  uninstalling: { label: '卸载中', tone: 'accent' },
  starting: { label: '启动中', tone: 'accent' },
  stopping: { label: '停止中', tone: 'accent' }
};
const MODULE_BUSY_STATES = { downloading: 1, pending_install: 1, installing: 1, updating: 1, uninstalling: 1, starting: 1, stopping: 1 };
const MODULE_ERROR_LABELS = {
  signature_invalid: '清单签名校验失败',
  untrusted_key: '发布者公钥不受信任',
  signature_missing: '缺少清单签名',
  integrity_failed: '安装包完整性校验失败',
  path_traversal_blocked: '安装包内含越界路径',
  path_invalid: '安装包路径非法',
  path_case_collision: '安装包路径大小写冲突',
  path_reserved_name: '安装包含系统保留文件名',
  reparse_point: '安装包含符号链接或重解析点',
  host_too_old: '当前版本过低，不满足模块最低版本要求',
  host_too_new: '当前版本过高，超出模块支持范围',
  bad_request: '请求参数无效或模块接口版本不匹配',
  module_not_found: '模块清单中不存在该模块',
  module_not_installed: '模块尚未安装',
  module_busy: '这个模块正在处理其他操作，请稍后重试',
  already_installed: '模块已安装',
  install_failed: '安装失败或下载源不可用',
  update_failed: '更新失败',
  uninstall_failed: '卸载失败',
  insufficient_space: '磁盘空间不足',
  source_untrusted: '下载源不受信任',
  module_start_failed: '模块启动失败',
  module_stop_failed: '模块未能停止，已取消操作',
  module_reverify: '缺少有效签名记录，请更新或重新安装官方模块后再启用',
  registry_unconfigured: '官方模块仓库尚未开放',
  module_init_failed: '模块初始化失败',
  module_health_failed: '模块健康检查未通过',
  module_crashed: '模块运行崩溃',
  module_timeout: '模块响应超时'
};
const moduleBusy = Object.create(null);
let moduleCatalog = new Map();
let catalogPending = null;
const failedUpdates = new Map();
let moduleUninstallArmed = null;
let moduleUninstallTimer = 0;
let moduleRefreshSeq = 0;
const MODULE_ICONS = {
  translate: TRANSLATE_ICON,
  gamepad: '<svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><rect x="2.5" y="7" width="19" height="10" rx="5"/><path d="M7 10v4M5 12h4"/><circle cx="16" cy="11" r="1"/><circle cx="18.5" cy="13.5" r="1"/></svg>',
  palette: '<svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path d="M12 3a9 9 0 1 0 0 18c1.2 0 2-.8 2-1.8 0-.6-.3-1-.3-1.6 0-.8.7-1.4 1.5-1.4H17a4 4 0 0 0 4-4c0-4.4-4-8.2-9-9.2z"/><circle cx="7.5" cy="11.5" r="1"/><circle cx="10.5" cy="8" r="1"/><circle cx="15" cy="8.5" r="1"/></svg>',
  sync: '<svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path d="M20 12a8 8 0 0 1-14.3 4.9"/><path d="M4 12a8 8 0 0 1 14.3-4.9"/><path d="M18.5 3v4.2h-4.2"/><path d="M5.5 21v-4.2h4.2"/></svg>',
  box: '<svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path d="M4 7.5 12 3l8 4.5v9L12 21l-8-4.5z"/><path d="M4 7.5 12 12l8-4.5M12 12v9"/></svg>'
};
let moduleData = [];
function moduleIconSvg(name) { return MODULE_ICONS[name] || MODULE_ICONS.box; }
function moduleActions(m) {
  const st = m.state || 'not_installed';
  if (st === 'not_installed') return [{ act: 'install', label: '安装', primary: true }];
  if (st === 'install_failed' || st === 'update_failed') return [{ act: 'retry', label: '重试', primary: true }, { act: 'uninstall', label: '卸载', primary: false }];
  if (st === 'incompatible') return [{ act: 'uninstall', label: '卸载', primary: false }];
  if (st === 'installed' && m.error && !m.updateAvailable) return [{ act: 'retry', label: '重试', primary: true }, { act: 'uninstall', label: '卸载', primary: false }];
  if (st === 'installed' || st === 'disabled') {
    const acts = [];
    if (m.updateAvailable) acts.push({ act: 'update', label: failedUpdates.get(m.id) === m.latestVersion ? '重试更新' : '更新', primary: true });
    acts.push({ act: 'enable', label: '启用', primary: !m.updateAvailable });
    acts.push({ act: 'uninstall', label: '卸载', primary: false });
    return acts;
  }
  if (st === 'enabled') {
    const acts = [];
    if (m.updateAvailable) acts.push({ act: 'update', label: failedUpdates.get(m.id) === m.latestVersion ? '重试更新' : '更新', primary: true });
    acts.push({ act: 'disable', label: '停用', primary: false });
    acts.push({ act: 'uninstall', label: '卸载', primary: false });
    return acts;
  }
  return [];
}
function moduleProgressInfo(m) {
  const st = m.state || '';
  if (st === 'downloading') {
    const p = Math.max(0, Math.min(100, Number(m.progress) || 0));
    return { pct: p, note: '下载中 ' + Math.round(p) + '%', indeterminate: false };
  }
  if (st === 'pending_install') return { pct: 100, note: '下载完成，等待安装', indeterminate: false };
  if (st === 'installing') return { pct: 0, note: '正在解压并校验…', indeterminate: true };
  if (st === 'updating') {
    if (m.progress != null && !isNaN(m.progress)) {
      const p = Math.max(0, Math.min(100, Number(m.progress)));
      return { pct: p, note: '更新中 ' + Math.round(p) + '%', indeterminate: false };
    }
    return { pct: 0, note: '正在下载更新…', indeterminate: true };
  }
  if (st === 'uninstalling') return { pct: 0, note: '正在移除文件…', indeterminate: true };
  return null;
}
function moduleErrorBody(e) {
  if (e == null || e === '') return '';
  if (typeof e === 'object') {
    const code = e.code ? String(e.code) : '';
    const msg = e.message || MODULE_ERROR_LABELS[code] || code || '未知错误';
    return msg + (code && e.message ? '（' + code + '）' : '');
  }
  const code = String(e);
  const label = MODULE_ERROR_LABELS[code];
  return label ? (label + '（' + code + '）') : code;
}
function moduleErrorText(m) {
  if (!m || !m.error) return '';
  const body = moduleErrorBody(m.error);
  if (m.state === 'install_failed') return '安装失败：' + body;
  if (m.state === 'update_failed') return '更新失败：' + body;
  if (m.state === 'incompatible') return '不兼容：' + body;
  if (m.state === 'installed' || m.state === 'enabled') return '启动失败：' + body;
  return body;
}
function moduleCardEl(m) {
  const st = MODULE_STATE_META[m.state] ? m.state : (m.state ? String(m.state) : 'not_installed');
  const meta = MODULE_STATE_META[st] || { label: st, tone: 'done' };
  const card = document.createElement('div');
  card.className = 'mod-card';
  card.dataset.modId = m.id || '';
  card.dataset.state = st;
  const ico = document.createElement('div');
  ico.className = 'mod-ico';
  ico.innerHTML = moduleIconSvg(m.icon);
  const main = document.createElement('div');
  main.className = 'mod-main';
  const top = document.createElement('div');
  top.className = 'mod-top';
  const name = document.createElement('span');
  name.className = 'mod-name';
  name.textContent = m.name || m.id || '';
  const ver = document.createElement('span');
  ver.className = 'mod-ver';
  ver.textContent = 'v' + (m.version || '—');
  top.appendChild(name);
  top.appendChild(ver);
  if (m.size != null) {
    const size = document.createElement('span');
    size.className = 'mod-size';
    size.textContent = fmtSize(m.size);
    top.appendChild(size);
  }
  const chip = document.createElement('span');
  chip.className = 'chip mod-chip ' + meta.tone;
  chip.textContent = meta.label;
  top.appendChild(chip);
  main.appendChild(top);
  if (m.description) {
    const desc = document.createElement('div');
    desc.className = 'mod-desc';
    desc.textContent = m.description;
    main.appendChild(desc);
  }
  const busy = !!MODULE_BUSY_STATES[st];
  const locked = !!moduleBusy[String(m.id)];
  const armed = !!(moduleUninstallArmed && moduleUninstallArmed.id === String(m.id));
  const pi = moduleProgressInfo({ ...m, state: st });
  const errText = moduleErrorText({ ...m, state: st });
  if (m.updateAvailable && m.latestVersion && !busy) {
    const up = document.createElement('div');
    up.className = 'mod-note update';
    up.textContent = '有新版本 ' + m.latestVersion + ' 可用';
    main.appendChild(up);
  }
  if (busy && pi) {
    const pb = document.createElement('div');
    pb.className = 'mod-progress progress' + (pi.indeterminate ? ' indet' : '');
    const bar = document.createElement('i');
    bar.style.width = (pi.indeterminate ? 38 : pi.pct) + '%';
    pb.appendChild(bar);
    main.appendChild(pb);
  }
  if (errText) {
    const err = document.createElement('div');
    err.className = 'mod-err';
    err.textContent = errText;
    main.appendChild(err);
  }
  const foot = document.createElement('div');
  foot.className = 'mod-foot';
  const note = document.createElement('span');
  note.className = 'mod-note';
  note.textContent = (busy && pi) ? pi.note : (locked ? '处理中…' : (m.runtimeState === 'starting' ? '正在启动…' : ''));
  foot.appendChild(note);
  const acts = moduleActions({ ...m, state: st });
  if (acts.length) {
    const box = document.createElement('div');
    box.className = 'mod-acts';
    acts.forEach(a => {
      const b = document.createElement('button');
      b.type = 'button';
      const armedBtn = a.act === 'uninstall' && armed;
      b.className = 'btn sm ' + (a.primary ? 'primary' : 'ghost') + ' mod-btn' + (armedBtn ? ' armed' : '');
      b.dataset.modAct = a.act;
      b.textContent = armedBtn ? '确认卸载' : a.label;
      b.disabled = locked;
      b.setAttribute('aria-label', (m.name || m.id || '') + ' ' + (armedBtn ? '确认卸载' : a.label));
      box.appendChild(b);
    });
    foot.appendChild(box);
  }
  main.appendChild(foot);
  card.appendChild(ico);
  card.appendChild(main);
  return card;
}
function renderModuleSection(modules) {
  moduleData = Array.isArray(modules) ? modules.filter(m => m && m.id) : [];
  const list = document.getElementById('moduleList');
  if (list) {
    list.textContent = '';
    moduleData.forEach(m => list.appendChild(moduleCardEl(m)));
  }
  syncModuleSection();
}

function moduleById(id) {
  return moduleData.find(m => String(m.id) === String(id));
}
function syncModulePages(list) {
  const enabled = Object.create(null);
  (list || []).forEach(m => { if (hasModulePage(m)) enabled[String(m.id)] = m; });
  const gone = [];
  modulePages.forEach((rec, id) => { if (!enabled[id]) gone.push(id); });
  gone.forEach(id => removeModulePages(id));
  const add = [];
  Object.keys(enabled).forEach(id => { if (!modulePages.has(id)) add.push(enabled[id]); });
  if (add.length) registerModulePages(add);
}
function modulesAllowed() {
  const s = hostState && hostState.settings;
  return !(s && s.modulesEnabled === false);
}
function mergeCatalog(local) {
  const rows = new Map(local.map(m => [m.id, { ...m }]));
  for (const [id, entry] of moduleCatalog) {
    const m = rows.get(id);
    if (m) {
      m.description = entry.description;
      m.size = entry.size;
      m.latestVersion = entry.latestVersion;
      m.updateAvailable = entry.updateAvailable === true && m.version === entry.installedVersion && m.state !== 'install_failed';
    } else {
      rows.set(id, { id, name: entry.name, description: entry.description, size: entry.size, icon: entry.icon, version: entry.latestVersion, state: 'not_installed' });
    }
  }
  for (const m of moduleData) {
    if (moduleBusy[m.id]) rows.set(m.id, m);
  }
  return [...rows.values()];
}
function checkModuleCatalog() {
  if (catalogPending) return catalogPending;
  catalogPending = callHost('module.checkUpdate').then(r => {
    if (!modulesAllowed() || !r || r.error || !Array.isArray(r.modules)) return;
    moduleCatalog = new Map(r.modules.filter(m => m && m.id && m.latestVersion).map(m => [m.id, m]));
    return refreshModules();
  }).catch(() => {}).finally(() => { catalogPending = null; });
  return catalogPending;
}
function refreshModules(discover = false) {
  if (!IS_HOST) return Promise.resolve();
  const seq = ++moduleRefreshSeq;
  if (!modulesAllowed()) {
    moduleCatalog.clear();
    syncModulePages([]);
    renderModuleSection([]);
    return Promise.resolve();
  }
  return callHost('module.list').then(r => {
    if (seq !== moduleRefreshSeq) return;
    if (r && r.warning) {
      toast(r.warning);
      return;
    }
    if (!r || !Array.isArray(r.modules)) return;
    const list = mergeCatalog(r.modules);
    syncModulePages(list);
    renderModuleSection(list);
    if (discover) return checkModuleCatalog();
  }).catch(() => {});
}
function rerenderModulesKeepFocus() {
  const ae = document.activeElement;
  const act = ae && ae.dataset ? ae.dataset.modAct : '';
  const card = ae && ae.closest ? ae.closest('.mod-card') : null;
  const mid = card && card.dataset ? card.dataset.modId : '';
  renderModuleSection(moduleData);
  if (mid && act) {
    const esc = (window.CSS && CSS.escape) ? CSS.escape(mid) : mid.replace(/["\\]/g, '\\$&');
    const nb = document.querySelector('.mod-card[data-mod-id="' + esc + '"] [data-mod-act="' + act + '"]');
    if (nb && !nb.disabled) { try { nb.focus(); } catch (e) { } }
  }
}
function moduleErrLabel(res) {
  const e = res && res.error;
  if (!e) return '';
  if (typeof e === 'object') return e.message || MODULE_ERROR_LABELS[e.code] || e.code || '未知错误';
  return MODULE_ERROR_LABELS[e] || String(e);
}
function handleModuleStateEvent(d) {
  if (!d || !d.id) return;
  const id = String(d.id);
  const m = moduleById(id);
  if (!m) { refreshModules(); return; }
  if (d.state) m.state = String(d.state);
  if (d.progress != null) m.progress = d.progress;
  else if (d.state && !MODULE_BUSY_STATES[d.state]) delete m.progress;
  if ('error' in d) m.error = d.error || '';
  else m.error = '';
  if (d.runtimeState !== undefined) m.runtimeState = d.runtimeState;
  if (m.state === 'enabled' && d.runtimeState === 'running') refreshModules();
  if (m.state === 'not_installed') delete m.runtimeState;
  syncModulePages(moduleData);
  rerenderModulesKeepFocus();
}
function handleModuleAction(id, act) {
  if (!IS_HOST) return;
  const m = moduleById(id);
  if (!m || moduleBusy[id]) return;
  if (act === 'uninstall') {
    const now = Date.now();
    if (!(moduleUninstallArmed && moduleUninstallArmed.id === id && now - moduleUninstallArmed.at < 3000)) {
      moduleUninstallArmed = { id, at: now };
      clearTimeout(moduleUninstallTimer);
      moduleUninstallTimer = setTimeout(() => { moduleUninstallArmed = null; rerenderModulesKeepFocus(); }, 3100);
      rerenderModulesKeepFocus();
      return;
    }
    moduleUninstallArmed = null;
    clearTimeout(moduleUninstallTimer);
  }
  const prevState = m.state;
  let req;
  if (act === 'install') req = callHost('module.install', { id });
  else if (act === 'update') req = callHost('module.update', { id });
  else if (act === 'uninstall') req = callHost('module.uninstall', { id, purgeData: false });
  else if (act === 'enable') req = callHost('module.setEnabled', { id, enabled: true });
  else if (act === 'disable') req = callHost('module.setEnabled', { id, enabled: false });
  else if (act === 'retry') {
    if (prevState === 'update_failed') req = callHost('module.update', { id });
    else if (prevState === 'install_failed') req = callHost('module.install', { id });
    else if (prevState === 'installed' && m.error) req = callHost('module.setEnabled', { id, enabled: true });
    else return;
  } else return;
  const name = m.name || m.id || '模块';
  moduleBusy[id] = true;
  rerenderModulesKeepFocus();
  req.then(res => {
    const ok = res && res.ok !== false;
    const detail = moduleErrLabel(res);
    if (act === 'update' && !ok) failedUpdates.set(id, m.latestVersion);
    if (ok && (act === 'update' || act === 'uninstall' || act === 'install')) failedUpdates.delete(id);
    if (act === 'install' || (act === 'retry' && prevState === 'install_failed')) toast(ok ? (name + ' 安装完成') : ('安装失败：' + detail));
    else if (act === 'update' || (act === 'retry' && prevState === 'update_failed')) toast(ok ? (name + ' 更新完成') : ('更新失败：' + detail));
    else if (act === 'uninstall') toast(ok ? (name + ' 已卸载') : ('卸载失败：' + detail));
    else if (act === 'enable' || (act === 'retry' && prevState === 'installed')) toast(ok ? ('已启用：' + name) : ('启用失败：' + detail));
    else if (act === 'disable') toast(ok ? ('已停用：' + name) : ('停用失败：' + detail));
  }).catch(e => {
    toast('操作失败：' + (e && e.message ? e.message : e));
  }).then(() => {
    delete moduleBusy[id];
    return refreshModules();
  });
}
const moduleListEl = document.getElementById('moduleList');
if (moduleListEl) moduleListEl.addEventListener('click', e => {
  if (!IS_HOST) return;
  const btn = e.target.closest ? e.target.closest('[data-mod-act]') : null;
  if (!btn || btn.disabled) return;
  const card = btn.closest('.mod-card');
  if (card) handleModuleAction(card.dataset.modId, btn.dataset.modAct);
});

function toast(text) {
  const t = document.createElement('div');
  t.className = 'toast';
  t.textContent = text;
  document.getElementById('toasts').appendChild(t);
  setTimeout(() => { t.classList.add('out'); setTimeout(() => t.remove(), 240); }, 2400);
}
const maskFocusBack = new Map();
function openMask(id) {
  const el = document.getElementById(id);
  if (!el) return;
  if (!el.classList.contains('show')) {
    const a = document.activeElement;
    if (a && a !== document.body && a.closest && !a.closest('.mask')) maskFocusBack.set(id, a);
  }
  el.classList.add('show');
}
function closeMask(id) {
  const el = document.getElementById(id);
  if (!el) return;
  const was = el.classList.contains('show');
  if (id === 'cropMask' && document.getElementById('cropApply').disabled) return;
  el.classList.remove('show');
  if (!was) return;
  if (id === 'announceMask') seeNotice();
  queueMicrotask(presentNotices);
  if (id === 'cropMask') clearCrop();
  const back = maskFocusBack.get(id);
  maskFocusBack.delete(id);
  if (back && document.contains(back)) { try { back.focus(); } catch (e) { } }
}

document.getElementById('helpBtn').addEventListener('click', () => openMask('helpMask'));
const linkDialog = document.getElementById('linkConfirm');
const linkTargets = {
  feedbackBtn: ['反馈', 'https://github.com/Heyue-org/web/issues'],
  ideasBtn: ['新功能投票', 'https://github.com/Cintser/HeyueGal.Toolbox/discussions/categories/新功能投票-ideas']
};
let pendingLink = null;
for (const [id, [title, url]] of Object.entries(linkTargets)) {
  document.getElementById(id).addEventListener('click', () => {
    if (linkDialog.open) return;
    document.getElementById('linkTitle').textContent = title;
    document.getElementById('linkQuestion').textContent = '是否要打开' + title + '网页？';
    pendingLink = url;
    linkDialog.showModal();
  });
}
function closeLinkDialog() {
  pendingLink = null;
  linkDialog.close();
}
document.getElementById('linkCancel').addEventListener('click', closeLinkDialog);
linkDialog.addEventListener('cancel', () => { pendingLink = null; });
linkDialog.addEventListener('click', e => {
  if (e.target !== linkDialog) return;
  const r = linkDialog.getBoundingClientRect();
  if (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom) closeLinkDialog();
});
document.getElementById('linkOpen').addEventListener('click', () => {
  if (!linkDialog.open || !pendingLink) return;
  const url = pendingLink;
  closeLinkDialog();
  window.open(url, '_blank', 'noopener,noreferrer');
});
document.getElementById('joinGroupBtn').addEventListener('click', e => { e.stopPropagation(); closeMask('helpMask'); openMask('groupMask'); });
document.getElementById('groupMask').addEventListener('click', e => { if (e.target.id === 'groupMask') closeMask('groupMask'); });
document.getElementById('helpMask').addEventListener('click', e => { if (e.target.id === 'helpMask') closeMask('helpMask'); });
// History and dismissal are per announcement ID. A new ID is a new notice.
function readNoticeList(key) {
  try { const v = JSON.parse(localStorage.getItem(key)); return Array.isArray(v) ? v : []; }
  catch { return []; }
}
const seenNotices = new Set(readNoticeList('hy_notice_seen'));
try { const old = localStorage.getItem('hy_announce_seen_id'); if (old) seenNotices.add(old); } catch {}
const notices = {
  history: readNoticeList('hy_notice_history').filter(a => a?.id && a?.title),
  pending: [], current: null, automatic: false, offline: false, fetching: null, manual: false
};
const ann = Object.fromEntries(['annTitle','annMeta','annBody','annNever','annOpt','annHint','annClose','annList','noticeBtn']
  .map(id => [id,document.getElementById(id)]));
function seeNotice() {
  const item = notices.current;
  if (!item) return;
  if (item.mode !== 'confirm' || ann.annNever.checked) {
    seenNotices.add(item.id);
    try { localStorage.setItem('hy_notice_seen',JSON.stringify([...seenNotices])); }
    catch { toast('公告偏好未保存，重启后可能再次提醒'); }
  }
  notices.pending = notices.pending.filter(a => a.id !== item.id);
  ann.noticeBtn.classList.toggle('has-new',notices.pending.length > 0);
  notices.current = null;
}
function displayNotice(item,automatic) {
  notices.current = item || null;
  notices.automatic = automatic;
  const repeat = item?.mode === 'confirm';
  const seen = item && seenNotices.has(item.id);
  ann.annTitle.textContent = item?.title || (notices.offline ? '暂时无法获取公告' : '暂无公告');
  ann.annMeta.textContent = [item?.level === 'warn' ? '重要通知' : '',item?.publishedAt,
    notices.offline && item ? '离线记录' : ''].filter(Boolean).join(' · ');
  ann.annBody.textContent = item ? item.body || '' : (notices.offline ? '请检查网络，稍后点击铃铛重试。' : '有新公告时会在这里显示。');
  ann.annBody.scrollTop = 0;
  ann.annOpt.hidden = !repeat || !!seen;
  ann.annNever.checked = false;
  ann.annHint.hidden = !ann.annOpt.hidden;
  ann.annHint.textContent = !item ? '' : seen ? '这条公告已关闭提醒' : '关闭后可从铃铛回看';
  ann.annClose.textContent = automatic && notices.pending.length > 1 ? '下一条' : '知道了';
  ann.annList.hidden = automatic || notices.history.length < 2;
  ann.annList.replaceChildren(...notices.history.map(a => new Option(a.title,a.id)));
  if (item) ann.annList.value = item.id;
  openMask('announceMask');
}
function presentNotices() {
  if (!notices.pending.length || document.querySelector('.mask.show')) return;
  displayNotice(notices.pending[0],true);
}
async function loadAnnouncement(manual=false) {
  if (manual) notices.manual = true;
  if (notices.fetching) return notices.fetching;
  ann.noticeBtn.setAttribute('aria-busy','true');
  notices.fetching = (async () => {
    const data = await callHost('announce.get').catch(() => null);
    const items = Array.isArray(data?.items) ? data.items : null;
    notices.offline = !items;
    if (items) {
      notices.history = items.slice(0,30);
      try { localStorage.setItem('hy_notice_history',JSON.stringify(notices.history)); } catch {}
    }
    if (!notices.manual) {
      const incoming = items || [];
      notices.pending = incoming.filter(a => !seenNotices.has(a.id) && notices.current?.id !== a.id);
      ann.noticeBtn.classList.toggle('has-new',notices.pending.length > 0);
      presentNotices();
    } else if (!document.querySelector('.mask.show')) {
      displayNotice(notices.history[0],false);
    }
  })().finally(() => {
    notices.manual = false;
    notices.fetching = null;
    ann.noticeBtn.removeAttribute('aria-busy');
  });
  return notices.fetching;
}
ann.noticeBtn.addEventListener('click', () => loadAnnouncement(true));
ann.annList.addEventListener('change', () => {
  const next = notices.history.find(a => a.id === ann.annList.value);
  if (next) { seeNotice(); displayNotice(next,false); }
});
document.getElementById('announceMask').addEventListener('click', e => {
  if (e.target.id === 'announceMask') closeMask('announceMask');
});
ann.annClose.addEventListener('click', () => closeMask('announceMask'));


const updPop = document.getElementById('updatePop');
const upd = Object.fromEntries(['updateMode','modeHint','updateStatus','checkBtn','installBtn','nowBtn','laterBtn','updateTitle','updateMessage','udot','updateBtn'].map(id=>[id,document.getElementById(id)]));
let mode = 'off', pendingUpdate = null, updating = false, onUpdateConfirm = null, statusSequence = 0;
function showUpdateMode(value) {
  mode = ['ask','auto'].includes(value) ? value : 'off';
  upd.updateMode.value = mode;
  upd.modeHint.textContent = { off:'手动检查更新，确认后下载并安装', ask:'启动时下载新版，安装前由你确认', auto:'启动时下载，空闲时自动安装并重启' }[mode];
}
upd.updateMode.addEventListener('change', async () => {
  const selected = upd.updateMode.value;
  upd.updateMode.disabled = true;
  try {
    if (IS_HOST) await callHost('settings.save',{ updateMode:selected });
    showUpdateMode(selected);
    toast(selected==='off' ? '已关闭自动更新' : '已保存，下次启动时生效');
  } catch { showUpdateMode(mode); toast('更新模式未保存'); }
  finally { upd.updateMode.disabled = false; }
});
function hideUpdate() { updPop.classList.remove('show'); onUpdateConfirm = null; }
function askUpdate(title,tag,text,button,confirm) {
  upd.updateTitle.textContent = title;
  updPop.querySelector('.ver-tag').textContent = tag;
  upd.updateMessage.textContent = text;
  upd.nowBtn.textContent = button;
  onUpdateConfirm = confirm;
  updPop.classList.add('show');
  upd.laterBtn.focus({preventScroll:true});
}
function showPending(r) {
  pendingUpdate = r?.local ? r : null;
  upd.installBtn.hidden = !pendingUpdate;
  upd.udot.style.display = r?.latest || pendingUpdate ? 'block' : 'none';
  upd.updateStatus.textContent = pendingUpdate ?
    (r.failed ? '上次安装未完成 · ' : '已下载 ') + r.local + (r.error ? ' · 未能核对最新版' : r.stale ? ' · 最新版为 '+r.latest : ' · 等待安装') :
    (r?.error || '从 GitHub Releases 获取版本信息');
}
async function refreshPending() {
  if (!IS_HOST || updating) return;
  const seq = ++statusSequence;
  upd.installBtn.disabled = true;
  try {
    const status = await callHost('update.pending');
    if (seq===statusSequence) showPending(status);
  } catch { if (seq===statusSequence) upd.updateStatus.textContent='未能读取待安装版本'; }
  finally { if (seq===statusSequence) upd.installBtn.disabled=false; }
}
async function updateJob(fn) {
  if (updating) return;
  ++statusSequence;
  updating = upd.checkBtn.disabled = upd.installBtn.disabled = true;
  try { await fn(); }
  catch(e) {
    const message = (e.message || '更新失败').slice(0,135);
    upd.updateStatus.textContent = message;
    toast(message);
    if (pendingUpdate) upd.installBtn.hidden = false;
  }
  finally { updating = upd.checkBtn.disabled = upd.installBtn.disabled = false; }
}
function stalePrompt(r) {
  askUpdate('安装旧版本',r.local,'此数据包版本已过时，是否继续安装？最新版本为 '+r.latest+'。','继续安装',()=>updateJob(()=>installUpdate(r,r.latest)));
}
function updateBusy() {
  return running || anState.running || currentPage.startsWith('mod-') || Object.values(moduleBusy).some(Boolean) ||
    [...hostTasks.values()].some(t=>t.status==='running') || !!document.querySelector('.mask.show,dialog[open]');
}
async function installUpdate(r,acceptedLatest=null,automatic=false) {
  if (r.stale && !acceptedLatest) { stalePrompt(r); return; }
  if (updateBusy()) {
    upd.updateStatus.textContent='已下载 '+r.local+'，当前操作结束后可在设置安装';
    if (automatic && mode==='auto') setTimeout(()=>autoInstall(r),5000);
    else toast(upd.updateStatus.textContent);
    return;
  }
  upd.updateStatus.textContent='正在校验 '+r.local+'，安装完成后将自动重启…';
  const result=await callHost('update.install',{tag:r.local,acceptedLatest,automatic:automatic?'auto':null});
  if (result.stale) { showPending(result); stalePrompt(result); }
}
function autoInstall(r) {
  if (mode!=='auto' || pendingUpdate!==r) return;
  if (updating) { setTimeout(()=>autoInstall(r),2000); return; }
  updateJob(()=>installUpdate(r,null,true));
}
async function getAndInstall(tag,automatic) {
  upd.updateStatus.textContent='正在下载 '+tag+'…';
  const local = await callHost('update.download',{tag});
  const r={local,latest:local};
  showPending(r);
  if (automatic && mode==='off') return;
  if (automatic && mode==='ask') {
    askUpdate('更新已下载',local,'安装完成后将重启工具箱。现在安装吗？','立即安装',()=>updateJob(()=>installUpdate(r)));
    return;
  }
  await installUpdate(r,null,automatic);
}
async function runUpdateCheck(automatic=false) {
  if (!IS_HOST) { toast('请在桌面程序中检查更新'); return; }
  if (automatic && mode==='off') return;
  await updateJob(async()=>{
    upd.updateStatus.textContent='正在检查更新…';
    const r=await callHost('update.check');
    showPending(r);
    if (r.error) { if(!automatic) toast(r.error); return; }
    if (!r.latest) { upd.updateStatus.textContent='当前已是最新版本'; if(!automatic) toast('当前已是最新版本'); return; }
    if (automatic && (mode==='off' || r.failed)) return;
    if (r.local===r.latest) {
      if (automatic && mode==='auto') await installUpdate(r,null,true);
      else askUpdate('更新已下载',r.local,'更新包已保存在本机。安装完成后将重启工具箱。','立即安装',()=>updateJob(()=>installUpdate(r)));
      return;
    }
    if (automatic) { await getAndInstall(r.latest,true); return; }
    upd.updateStatus.textContent='发现新版本 '+r.latest;
    askUpdate('发现新版本',r.latest,'下载完成后将校验安装包，安装成功后自动重启工具箱。','立即下载并安装',()=>updateJob(()=>getAndInstall(r.latest,false)));
  });
}
upd.installBtn.addEventListener('click',e=>{
  e.stopPropagation();
  if(pendingUpdate?.stale) stalePrompt(pendingUpdate);
  else if(pendingUpdate) updateJob(()=>installUpdate(pendingUpdate));
});
upd.checkBtn.addEventListener('click',()=>runUpdateCheck());
upd.updateBtn.addEventListener('click',e=>{
  e.stopPropagation();
  if(updPop.classList.contains('show')) hideUpdate(); else runUpdateCheck();
});
document.addEventListener('click',e=>{ if(!updPop.contains(e.target)) hideUpdate(); });
upd.laterBtn.addEventListener('click',hideUpdate);
upd.nowBtn.addEventListener('click',()=>{ const act=onUpdateConfirm; hideUpdate(); if(act) act(); });

const savedSwitch=document.getElementById('allowSaved');
const rememberCheck=document.getElementById('rememberChk');
const savedPasswordBtn=document.getElementById('useSaved');
function showSavedSwitch(value){
  savedSwitch.classList.toggle('on',!!value);
  savedSwitch.setAttribute('aria-checked',String(!!value));
  if(!value) document.getElementById('rememberControls').hidden=true;
}
savedSwitch.addEventListener('click',async()=>{
  savedSwitch.disabled=true;
  const next=!savedSwitch.classList.contains('on');
  try{await callHost('settings.save',{rememberPassword:next});showSavedSwitch(next);}
  catch{toast('密码设置未保存');}
  finally{savedSwitch.disabled=false;}
});
let clearDeadline=0;
document.getElementById('clearSaved').addEventListener('click',async function(){
  if(Date.now()>clearDeadline){
    clearDeadline=Date.now()+3500;
    this.textContent='再点一次确认清除';
    setTimeout(()=>{if(Date.now()>=clearDeadline)this.textContent='清除已存密码';},3550);
    return;
  }
  clearDeadline=0;this.disabled=true;
  try{await callHost('password.clear');savedPasswordBtn.hidden=true;toast('已清除保存的密码');}
  catch{toast('清除失败，请检查目录权限');}
  finally{this.disabled=false;this.textContent='清除已存密码';}
});
const autoWikiButton=document.getElementById('autoWiki');
function showAutoWiki(value){
  autoWikiButton.classList.toggle('on',!!value);
  autoWikiButton.setAttribute('aria-checked',String(!!value));
}
autoWikiButton.addEventListener('click',async()=>{
  const next=!autoWikiButton.classList.contains('on');
  autoWikiButton.disabled=true;
  try { if(IS_HOST) await callHost('settings.save',{autoSyncWiki:next}); showAutoWiki(next); }
  catch { toast('未能保存同步设置'); }
  finally { autoWikiButton.disabled=false; }
});

const customBg = { url: '', fx: 0, fy: 0, zoom: 1 };
const customImg = document.getElementById('customImg');
const customSw = document.getElementById('customSw');
const themeCards = [...document.querySelectorAll('.theme-card')];

function positionCustom() {
  if (!customBg.url) return;
  // Percentage offsets resolve against the image box in the same layout pass,
  // including fractional DPI. No resize listener or second-frame correction.
  const limit = Math.max(0, (customBg.zoom - 1) / 2);
  const offset = value => 100 * Math.max(-limit, Math.min(limit, value)) + '%';
  customImg.style.transform = `translate(${offset(customBg.fx)},${offset(customBg.fy)}) scale(${customBg.zoom})`;
}
function setTheme(name) {
  root.setAttribute('data-theme', name);
  themeCards.forEach(c => c.classList.toggle('active', c.dataset.theme === name));
  if (name === 'custom') {
    if (customImg.getAttribute('src') !== customBg.url) {
      customImg.src = customBg.url;
    }
    positionCustom();
  }
}
themeCards.forEach(c => {
  if (c.dataset.theme && c.dataset.theme !== 'custom') c.addEventListener('click', () => {
    if (root.getAttribute('data-theme') !== c.dataset.theme) {
      setTheme(c.dataset.theme);
      if (IS_HOST) callHost('settings.save', { theme: c.dataset.theme }).catch(() => toast('风格未保存，重启后会恢复原设置。'));
      const names = { night: '夜色 · 提亮', yin: '合月紫', day: '昼白' };
      toast('已切换风格：' + names[c.dataset.theme]);
    }
  });
});

document.getElementById('customCard').addEventListener('click', async e => {
  const card = e.currentTarget;
  if (card.disabled) return;
  card.disabled = true;
  try {
    if (e.target.id === 'swChange' || !customBg.url) {
      if (!IS_HOST) { document.getElementById('filePick').click(); return; }
      const url = await callHost('background.pick');
      if (url) await showCrop(url);
      return;
    }
    if (IS_HOST) await callHost('settings.save', { theme: 'custom' });
    setTheme('custom');
    toast('已应用自定义背景');
  } catch (error) { toast(error.message || '未能应用背景，请重试。'); }
  finally { card.disabled = false; }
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
  document.getElementById('cropPercent').textContent = '缩放 ' + Math.round(cropState.zoom * 100) + '%';
  cropImg.style.transform = 'translate(' + cropState.tx + 'px,' + cropState.ty + 'px) scale(' + cropState.zoom + ')';
}
async function showCrop(url) {
  cropImg.src = url;
  try { await cropImg.decode(); }
  catch { cropImg.removeAttribute('src'); throw new Error('图片无法显示，请换一张图片。'); }
  cropState = { tx: 0, ty: 0, zoom: 1, url };
  cropZoom.value = '1';
  openMask('cropMask');
  clampCrop();
}
function openCrop(file) {
  if (!file.size || file.size > 32 * 1024 * 1024) return toast('请选择不超过 32 MB 的非空图片。');
  const reader = new FileReader();
  reader.onload = () => showCrop(reader.result).catch(err => toast(err.message));
  reader.onerror = () => toast('图片读取失败。');
  reader.readAsDataURL(file);
}
let cropFrameRequest = 0;
function clearCrop() {
  cancelAnimationFrame(cropFrameRequest);
  cropFrameRequest = 0;
  dragOn = false;
  cropImg.removeAttribute('src');
  cropState.url = '';
}
function zoomCrop(value, x=0, y=0) {
  if (!Number.isFinite(value)) return;
  cropZoom.value = String(Math.max(1,Math.min(3,value)));
  const zoom = +cropZoom.value, ratio = zoom / cropState.zoom;
  cropState.tx = x - (x - cropState.tx) * ratio;
  cropState.ty = y - (y - cropState.ty) * ratio;
  cropState.zoom = zoom;
  if (!cropFrameRequest) cropFrameRequest = requestAnimationFrame(() => { cropFrameRequest = 0; clampCrop(); });
}
cropMask.addEventListener('wheel', e => {
  if (!e.ctrlKey || !cropMask.classList.contains('show')) return;
  e.preventDefault();
  e.stopPropagation();
  if (cropZoom.disabled || !e.deltaY || !cropFrame.contains(e.target) && e.target !== cropZoom) return;
  const rect = cropFrame.getBoundingClientRect();
  const step = Math.max(-0.2, Math.min(0.2, e.deltaY * (e.deltaMode === 0 ? 0.001 : 0.04)));
  zoomCrop(cropState.zoom - step, e.target === cropZoom ? 0 : e.clientX - rect.left - rect.width / 2,
    e.target === cropZoom ? 0 : e.clientY - rect.top - rect.height / 2);
}, { passive: false, capture: true });
cropZoom.addEventListener('input', () => zoomCrop(+cropZoom.value));
document.getElementById('cropReset').addEventListener('click', () => {
  cropState.tx = 0; cropState.ty = 0; cropState.zoom = 1;
  cropZoom.value = 1; clampCrop();
});
let dragOn = false, dragX = 0, dragY = 0;
cropFrame.addEventListener('pointerdown', e => {
  if (e.button !== 0) return;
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
document.getElementById('cropApply').addEventListener('click', async e => {
  const button = e.currentTarget;
  if (!cropState.url || button.disabled || !cropFrame.clientWidth || !cropFrame.clientHeight) return;
  clampCrop();
  const next = {url:cropState.url,fx:cropState.tx/cropFrame.clientWidth,fy:cropState.ty/cropFrame.clientHeight,zoom:cropState.zoom};
  button.disabled = true;
  button.textContent = '保存中…';
  cropFrame.inert = cropZoom.disabled = true;
  try {
    if (IS_HOST) await callHost('settings.save', {theme:'custom',customBg:next.url,bgOffsetX:next.fx,bgOffsetY:next.fy,bgZoom:next.zoom});
    Object.assign(customBg, next);
    customSw.classList.add('has');
    customSw.style.backgroundImage = 'url("' + next.url + '")';
    setTheme('custom');
    button.disabled = false;
    closeMask('cropMask');
    toast('已应用自定义背景');
  } catch { toast('背景未保存，原设置已保留。请检查磁盘空间或写入权限后重试。'); }
  finally {
    cropFrame.inert = cropZoom.disabled = button.disabled = false;
    button.textContent = '应用为背景';
  }
});
cropMask.addEventListener('click', e => { if (e.target.id === 'cropMask') closeMask('cropMask'); });

const lookBg = document.getElementById('lookBg');
const lookFont = document.getElementById('lookFont');
const lookCard = document.getElementById('lookCard');
const lookBlur = document.getElementById('lookBlur');
function applyLookSettings(bg, card, blur, font = lookFont.value) {
  font = Math.max(0, Math.min(100, Number.isFinite(+font) ? Math.round(+font) : 50));
  const strength = 2 * Math.abs(font - 50);
  root.style.setProperty('--font-target', font < 50 ? '#0a101c' : '#fff');
  root.style.setProperty('--font-strength', strength + '%');
  root.style.setProperty('--nav-strength', strength * .84 + '%');
  root.style.setProperty('--ink-strength', strength * (font < 50 ? .14 : .30) + '%');
  root.style.setProperty('--edge-color', font < 30 ? '#ffffffdc' : '#050b19df');
  root.toggleAttribute('data-font-edge', strength >= 40);
  lookFont.value = font;
  lookFont.setAttribute('aria-valuetext', font + '%');
  document.getElementById('lookFontVal').textContent = font + '%';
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
function pushLookLive() { applyLookSettings(lookBg.value, lookCard.value, lookBlur.value, lookFont.value); }
function saveLook() {
  if (IS_HOST) callHost('settings.save', { bgBrightness: +lookBg.value, fontBrightness: +lookFont.value, cardBrightness: +lookCard.value, cardBlur: +lookBlur.value }).catch(() => toast('外观调整未保存，请检查磁盘空间或写入权限。'));
}
[lookBg, lookFont, lookCard, lookBlur].forEach(el => { el.addEventListener('input', pushLookLive); el.addEventListener('change', saveLook); });
applyLookSettings(38, 38, 70);

document.getElementById('lockToggle').addEventListener('click', function () {
  this.classList.toggle('on');
  const locked = this.classList.contains('on');
  if (IS_HOST) {
    callHost('settings.save', { aspectLocked: locked }).catch(() => {});
  } else {
    win.classList.toggle('free', !locked);
  }
});

const RESET_DEFAULTS = {
  theme: 'night', aspectLocked: true, outputDir: '', rememberPassword:true, updateMode: 'off', autoSyncWiki: false,
  updateRepo: 'Cintser/HeyueGal.Toolbox', customBg: '', afterAction: '仅通知', bgBrightness: 38, fontBrightness: 50, cardBrightness: 38, cardBlur: 70
};
async function applyResetDefaults() {
  const d = RESET_DEFAULTS;
  if (IS_HOST) {
    if (doneSelect.disabled) return;
    doneSelect.disabled = true;
    try { await callHost('settings.save', d); }
    catch { toast('未能保存默认设置，原设置已保留。'); return; }
    finally { doneSelect.disabled = false; }
  }
  saveRailOrder([]);
  customBg.url = ''; customBg.fx = 0; customBg.fy = 0; customBg.zoom = 1;
  const sw = document.getElementById('customSw');
  if (sw) { sw.classList.remove('has'); sw.style.backgroundImage = ''; }
  const cimg = document.getElementById('customImg');
  if (cimg) cimg.removeAttribute('src');
  setTheme(d.theme);
  applyLookSettings(d.bgBrightness, d.cardBrightness, d.cardBlur, d.fontBrightness);
  outputDir = d.outputDir;
  updateDirUI();
  showDoneAction(d.afterAction);
  document.getElementById('repoVal').textContent = d.updateRepo;
  document.getElementById('lockToggle').classList.toggle('on', d.aspectLocked);
  if (!IS_HOST) win.classList.toggle('free', !d.aspectLocked);
  showUpdateMode(d.updateMode);
  showAutoWiki(d.autoSyncWiki);
  showSavedSwitch(d.rememberPassword);
  toast('已恢复默认设置');
}
let resetArmedAt = 0;
document.getElementById('resetSettingsBtn').addEventListener('click', function () {
  const now = Date.now();
  if (now - resetArmedAt < 3000) {
    resetArmedAt = 0;
    this.textContent = '恢复默认';
    this.classList.remove('armed');
    applyResetDefaults();
    return;
  }
  resetArmedAt = now;
  this.textContent = '再点一次确认';
  this.classList.add('armed');
  setTimeout(() => {
    if (Date.now() - resetArmedAt >= 2900) {
      resetArmedAt = 0;
      this.textContent = '恢复默认';
      this.classList.remove('armed');
    }
  }, 3100);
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
let hostPwTask = '';
let hostPwNode = 0;
let hostPromptId = '';
let hostPwFile = '';
let hostPwLayer = '';
let pwSubmitted = null;
const PW_EYE_OFF = '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M2.5 12S6 5.5 12 5.5 21.5 12 21.5 12 18 18.5 12 18.5 2.5 12 2.5 12z"/><circle cx="12" cy="12" r="3"/><path d="m4 4 16 16"/></svg>';
const PW_EYE_ON = '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M2.5 12S6 5.5 12 5.5 21.5 12 21.5 12 18 18.5 12 18.5 2.5 12 2.5 12z"/><circle cx="12" cy="12" r="3"/></svg>';
function setPwVisible(show) {
  const i = document.getElementById('pwInput');
  const b = document.getElementById('pwEye');
  i.type = show ? 'text' : 'password';
  b.innerHTML = show ? PW_EYE_ON : PW_EYE_OFF;
  b.title = show ? '隐藏密码' : '显示密码';
  b.classList.toggle('on', show);
}
function resetPwInput() {
  document.getElementById('pwInput').value = '';
  setPwVisible(false);
}
function pwEncLabel(layer) {
  const s = String(layer || '');
  if (s.indexOf('ZIP') >= 0) return 'ZIP 加密';
  if (s.indexOf('RAR') >= 0) return 'RAR 加密';
  if (s.indexOf('ENC') >= 0) return 'ENC 加密 · S.S.E.';
  return s || '加密层';
}
function pwFmtLabel(file, layer) {
  const ext = ((/\.([A-Za-z0-9]+)$/.exec(file || '') || [])[1] || '').toLowerCase();
  const map = { zip: 'ZIP', rar: 'RAR', '7z': '7z', tar: 'TAR', gz: 'GZIP', tgz: 'GZIP', bz2: 'BZIP2', xz: 'XZ', zst: 'ZSTD', lz4: 'LZ4', enc: 'ENC', iso: 'ISO', png: 'PNG', jpg: 'JPEG', jpeg: 'JPEG', webp: 'WEBP', bmp: 'BMP', gif: 'GIF' };
  if (map[ext]) return map[ext];
  const s = String(layer || '');
  if (s.indexOf('ZIP') >= 0) return 'ZIP';
  if (s.indexOf('RAR') >= 0) return 'RAR';
  if (s.indexOf('ENC') >= 0) return 'ENC';
  return '未知格式';
}
function passwordNotice(node) {
  if (node?.directoryVisible) return '已识别内部目录，提取加密文件需填写密码。';
  if (node?.label?.startsWith('ENC')) return '文件内部已加密，暂无法识别内部目录，填写密码后继续识别。';
  return '暂无法识别内部目录，请填写密码后继续识别。';
}
function setPwHeader(file, layer, node) {
  const chip = document.getElementById('pwChip');
  if (chip) chip.textContent = pwEncLabel(layer);
  updPwSub((file || '当前文件') + ' · ' + pwFmtLabel(file, layer) + ' · ' + (node ? passwordNotice(node) : '请填写文件密码。'));
}

function askPasswordBrowser() {
  return new Promise(resolve => {
    const modal = document.getElementById('pwModal');
    const input = document.getElementById('pwInput');
    const hint = document.getElementById('pwHint');
    document.getElementById('attempts').style.display = '';
    document.getElementById('pwFailActions').style.display = 'none';
    document.getElementById('pwChip').textContent = 'ENC 加密 · S.S.E.';
    resetPwInput();
    updPwSub('CLANNAD_FULL.7z → 第 1 层 / 共 4 层 · 优先解密');
    hint.textContent = '';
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
  pwSubmitted = { taskId: hostPwTask, file: hostPwFile, layer: hostPwLayer };
  closeMask('pwMask');
  const remember=rememberCheck.checked && !document.getElementById('rememberControls').hidden;
  resetPwInput();
  callHost('password.answer', { promptId:hostPromptId, value:v, remember }).catch(()=>toast('提交失败，请重新打开任务'));
});
savedPasswordBtn.addEventListener('click',()=>{
  if (!hostPwPending || savedPasswordBtn.hidden) return;
  hostPwPending=false;
  closeMask('pwMask');resetPwInput();
  callHost('password.answer',{promptId:hostPromptId,useSaved:true}).catch(()=>toast('请重新输入密码'));
});
function dismissPw() {
  resetPwInput();
  if (hostPwPending) {
    hostPwPending = false;
    pwSubmitted = null;
    closeMask('pwMask');
    callHost('password.answer', { promptId: hostPromptId, value: null }).catch(() => {});
  } else {
    closeMask('pwMask');
  }
}
document.getElementById('pwLater').addEventListener('click', () => {
  if (!hostPwPending || !hostPwNode || !hostPromptId) return;
  resetPwInput();
  closeMask('pwMask');
  if (currentPage !== 'tasks') go('tasks');
  const card = resourceCards.get(hostPwTask);
  card?.querySelector('.rv-resume')?.focus({ preventScroll: true });
  card?.scrollIntoView({ block: 'nearest' });
});
document.getElementById('pwCancel').addEventListener('click', dismissPw);
document.getElementById('pwMask').addEventListener('click', e => { if (e.target.id === 'pwMask') dismissPw(); });
document.getElementById('pwInput').addEventListener('keydown', e => {
  if (e.key === 'Enter' && hostPwPending) document.getElementById('pwOk').click();
});
document.getElementById('pwEye').addEventListener('click', () => {
  const i = document.getElementById('pwInput');
  setPwVisible(i.type === 'password');
  i.focus();
});
document.getElementById('pwPaste').addEventListener('click', async () => {
  const i = document.getElementById('pwInput');
  if (!navigator.clipboard || !navigator.clipboard.readText) {
    toast('无法读取剪贴板，请按 Ctrl+V 粘贴');
    i.focus();
    return;
  }
  try {
    const t = await navigator.clipboard.readText();
    if (t) i.value = t.trim();
    i.focus();
  } catch (e) {
    toast('无法读取剪贴板，请按 Ctrl+V 粘贴');
    i.focus();
  }
});
document.getElementById('pwClear').addEventListener('click', () => {
  const i = document.getElementById('pwInput');
  i.value = '';
  i.focus();
});
document.getElementById('pwRetryBtn').addEventListener('click', () => {
  document.getElementById('pwFailActions').style.display = 'none';
  document.getElementById('pwHint').textContent = '';
  resetPwInput();
  document.getElementById('pwInput').focus();
});
document.getElementById('pwRecover2Btn').addEventListener('click', () => {
  document.getElementById('recoverBtn').click();
});
document.getElementById('pwSkipBtn').addEventListener('click', () => {
  if (!hostPwPending) { closeMask('pwMask'); return; }
  dismissPw();
  toast('已跳过此文件');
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
  const promptId = hostPromptId;
  recBusy = true;
  const hint = document.getElementById('recHint');
  hint.style.color = 'var(--muted)';
  hint.textContent = 'GPU 引擎运行中…';
  document.getElementById('recStart').disabled = true;
  document.getElementById('recStop').style.display = '';
  try {
    const res = await callHost('pw.recover', { path: hostPwPath, options: { mode: 'gpu', wordlistPath: recWLPath } });
    if (!hostPwPending || promptId !== hostPromptId) return;
    if (res && res.found) {
      hint.style.color = 'var(--ok)';
      hint.textContent = '已找到密码：' + res.password + '（' + res.message + '）';
      document.getElementById('pwInput').value = res.password;
      toast('已找到密码：' + res.password);
      hostPwPending = false;
      closeMask('pwMask');
      closeMask('recMask');
      callHost('password.answer', { promptId, value: res.password }).catch(() => { });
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
const doneSelect = document.getElementById('doneAction');
let savedAction = RESET_DEFAULTS.afterAction;
function showDoneAction(value) {
  doneSelect.value = value;
  if (doneSelect.selectedIndex < 0) doneSelect.value = RESET_DEFAULTS.afterAction;
  savedAction = doneSelect.value;
}
doneSelect.addEventListener('change', async () => {
  const next = doneSelect.value;
  const reset = document.getElementById('resetSettingsBtn');
  doneSelect.disabled = reset.disabled = true;
  try {
    if (IS_HOST) await callHost('settings.save', { afterAction: next });
    showDoneAction(next);
  } catch {
    showDoneAction(savedAction);
    toast('完成后动作未能保存，已保留原选项。');
  } finally { doneSelect.disabled = reset.disabled = false; }
});
function closeRecMask() {
  if (recBusy) callHost('pw.recoverCancel').catch(() => { });
  closeMask('recMask');
}
document.getElementById('recClose').addEventListener('click', closeRecMask);
document.getElementById('recMask').addEventListener('click', e => { if (e.target.id === 'recMask') closeRecMask(); });
document.getElementById('recStop').addEventListener('click', () => {
  if (recBusy) callHost('pw.recoverCancel').catch(() => { });
});
document.getElementById('recStart').addEventListener('click', async () => {
  if (recBusy || !hostPwPath) return;
  const promptId = hostPromptId;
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
    if (!hostPwPending || promptId !== hostPromptId) return;
    if (res && res.found) {
      hint.style.color = 'var(--ok)';
      hint.textContent = '已找到密码：' + res.password + '（' + res.message + '）';
      document.getElementById('pwInput').value = res.password;
      toast('已找到密码：' + res.password);
      hostPwPending = false;
      closeMask('pwMask');
      closeMask('recMask');
      callHost('password.answer', { promptId, value: res.password }).catch(() => { });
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
  if (d.taskId && cancelPending.has(d.taskId)) return;
  if (currentPage.startsWith('mod-')) go('tasks');
  hostPwTask = d.taskId || '';
  hostPwNode = d.nodeId || 0;
  hostPromptId = d.promptId || '';
  hostPwPending = true;
  rememberCheck.checked=false;
  document.getElementById("rememberControls").hidden=!d.canRemember;
  savedPasswordBtn.hidden=!d.hasSaved;
  hostPwPath = d.path || '';
  hostPwFile = d.file || '';
  hostPwLayer = d.layer || '';
  const retry = !!(pwSubmitted && pwSubmitted.taskId === hostPwTask && pwSubmitted.file === hostPwFile && pwSubmitted.layer === hostPwLayer);
  pwSubmitted = null;
  const rb = document.getElementById('recoverBtn');
  if (rb) rb.style.display = d.path ? '' : 'none';
  document.getElementById('attempts').style.display = 'none';
  const task = hostTasks.get(hostPwTask);
  const node = task?.layers?.find(n => n.nodeId === hostPwNode && n.waitingInput);
  document.getElementById('pwLater').style.display = node && hostPromptId ? '' : 'none';
  document.getElementById('pwInput').placeholder = '请输入当前层的密码';
  if (node) {
    resourcePicks.delete(hostPwTask);
    refreshTaskCard(task);
  }
  setPwHeader(node?.file || hostPwFile, hostPwLayer, node);
  resetPwInput();
  const ph = document.getElementById('pwHint');
  if (ph) { ph.textContent = retry ? '密码不正确，请重新输入' : ''; ph.style.color = 'var(--err)'; }
  document.getElementById('pwFailActions').style.display = retry ? 'flex' : 'none';
  openMask('pwMask');
  setTimeout(() => document.getElementById('pwInput').focus(), 120);
}

const resourcePicks = new Map();
const resourceCards = new Map();
const resourceSwitch = document.getElementById('resourceView');
let resourceMode = 'wall';
try { if (localStorage.getItem('hy_resource_view') === 'tree') resourceMode = 'tree'; } catch {}
function syncResourceSwitch() {
  for (const button of resourceSwitch.querySelectorAll('button')) button.setAttribute('aria-pressed', String(button.dataset.view === resourceMode));
}
syncResourceSwitch();
resourceSwitch.addEventListener('click', e => {
  const mode = e.target.closest('button')?.dataset.view;
  if (!['wall', 'tree'].includes(mode) || resourceMode === mode) return;
  resourceMode = mode;
  try { localStorage.setItem('hy_resource_view', mode); } catch {}
  syncResourceSwitch();
  for (const task of hostTasks.values()) refreshTaskCard(task);
});
function rvElement(parent, type, cls, text) {
  const el = document.createElement(type);
  if (cls) el.className = cls;
  if (text != null) el.textContent = text;
  parent.appendChild(el);
  return el;
}
const rvFills = { wait: 0.18, ok: 0.24, locked: 0.32, blocked: 1 };
const rvLabels = { wait: '识别中', ok: '已通过', locked: '加密 · 目录可见', blocked: '识别受阻' };
function resourceIcon(state, password, wall, selected, stopped) {
  const mark = state === 'known' ? '<path d="M-6 -8h8l4 4v12H-6zM2 -8v4h4M-3 0h6M-3 4h4"/>' : state === 'pending' ? '<circle r="5"/>' : state === 'limited' ? '<path d="M0 -7v8M0 6v1"/>' : state === 'ok' ? '<path d="M-8 0l5 5L8 -6"/>' : password ? '<rect x="-7" y="-1" width="14" height="10" rx="2"/><path d="M-4 -1v-4a4 4 0 0 1 8 0v4M0 3v2"/>' : state === 'blocked' ? '<path d="M0 -7V2M0 7v1"/>' : stopped ? '<path d="M-4 -6V6M4 -6V6"/>' : '<circle r="8"/><path d="M0 -4V0l3 2"/>';
  const badge = '<g stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" fill="none">' + mark + '</g>';
  if (!wall) return '<svg aria-hidden="true" viewBox="-13 -13 26 26">' + badge + '</svg>';
  const solid = state === 'blocked';
  return `<svg viewBox="-54 -59 108 118" aria-hidden="true"><g transform="skewY(19)">
    <path d="M-40 -36l6 -5h78l-6 5zM38 -36l6 -5v73l-6 5z" fill="currentColor" fill-opacity="${solid ? 1 : .45}" stroke="currentColor"/>
    <rect x="-40" y="-36" width="78" height="73" rx="3" fill="currentColor" fill-opacity="${rvFills[state] ?? .18}" stroke="currentColor" stroke-width="1.4"/>
    <path d="M-40 -18h78M-40 0h78M-40 18h78M-16 -36v18M20 -36v18M-29 -18V0M8 -18V0M-16 0v18M20 0v18M-29 18v19M8 18v19" fill="none" stroke="${solid ? 'var(--panel)' : 'currentColor'}" opacity=".35"/>
    ${selected ? '<path d="M-45 -30v-11h11M38 -46h11v11M49 26v11H38M-45 31v11h11" stroke="var(--text)" stroke-width="1.4" fill="none"/>' : ''}
    ${state === 'wait' && !stopped ? '<path class="rv-scan" d="M-38 0H36" stroke="currentColor" stroke-width="2"/>' : ''}
    <circle r="15" fill="var(--panel)" stroke="currentColor" stroke-width="1.4"/>${badge}</g></svg>`;
}
function renderResourceView(t, preview = null) {
  const viewMode = preview?.mode || resourceMode;
  const root = document.createElement('section');
  root.className = 'rv';
  root.setAttribute('aria-label', '资源透视');
  if (preview) root.setAttribute('aria-label', '文件结构预览');
  const stopped = t.status === 'failed' && t.error === '已取消';
  const list = t.layers?.length ? t.layers : [{ nodeId: 0, label: '文件识别', file: t.file, state: t.status === 'done' ? 'done' : 'run', detail: t.status === 'running' ? '正在分析文件头' : t.error || '处理结束' }];
  const byId = new Map();
  const nodes = list.map((layer, i) => {
    const id = layer.nodeId ?? i + 1;
    const parent = byId.get(layer.parentId);
    const waiting = t.status === 'running' && !!layer.waitingInput;
    const state = preview ? layer.tone : layer.state === 'done' ? 'ok' : stopped ? 'wait' : waiting ? (layer.directoryVisible ? 'locked' : 'blocked') : layer.state === 'fail' || t.status === 'failed' ? 'blocked' : 'wait';
    const title = preview ? layer.mark : stopped && state === 'wait' ? '已取消' : rvLabels[state];
    const node = { id, parent, children: [], layer, state, title, waiting, depth: parent ? parent.depth + 1 : 1 };
    byId.set(id, node);
    if (parent) parent.children.push(node);
    return node;
  });
  const active = nodes[nodes.length - 1];
  const chosen = preview ? preview.chosen : resourcePicks.get(t.id);
  const pick = byId.get(chosen?.id) || active;
  const leaves = nodes.filter(n => !n.children.length);
  const pathOf = n => {
    const result = [];
    for (; n; n = n.parent) result.unshift(n);
    return result;
  };
  const leaf = leaves.find(n => n.id === chosen?.branch && pathOf(n).includes(pick)) || leaves.slice().reverse().find(n => pathOf(n).includes(pick)) || pick;
  const path = pathOf(leaf);
  const prompt = hostPromptId;
  const canAnswer = n => n.waiting && !!prompt && hostPwPending && hostPromptId === prompt && hostPwTask === t.id && hostPwNode === n.id && !cancelPending.has(t.id);
  function select(node, open, branch) {
    if (preview) {
      preview.select(node.id, branch?.id || node.id);
      return;
    }
    if (hostTasks.get(t.id) !== t) return;
    resourcePicks.set(t.id, { id: node.id, branch: branch?.id || node.id });
    refreshTaskCard(t);
    const button = resourceCards.get(t.id)?.querySelector('[data-node][aria-pressed=true]');
    button?.focus({ preventScroll: true });
    if (open && canAnswer(node)) {
      openMask('pwMask');
      document.getElementById('pwInput').focus();
    }
  }
  const tools = rvElement(root, 'div', 'rv-tools');
  rvElement(tools, 'span', '', (preview ? '只读预览 · ' : '资源透视 · ') + (t.layers?.length ? `第 ${pick.depth} 层` : '输入文件'));
  if (leaves.length > 1 && viewMode === 'wall') {
    const branches = rvElement(tools, 'select');
    branches.setAttribute('aria-label', '选择资源分支');
    leaves.forEach((n, i) => {
      const option = rvElement(branches, 'option', '', `${i + 1} / ${leaves.length} · ` + pathOf(n).slice(1).map(x => x.layer.file || x.layer.label).join(' › '));
      if (!n.parent) option.textContent = `${i + 1} / ${leaves.length} · ${n.layer.file || n.layer.label}`;
      option.selected = leaf === n;
    });
    branches.addEventListener('change', () => select(leaves[branches.selectedIndex], false));
  }
  if (pick !== active && t.status === 'running') rvElement(tools, 'button', 'btn sm ghost', active.waiting ? '定位待解锁层' : '跟随当前层').onclick = () => { resourcePicks.delete(t.id); refreshTaskCard(t); };
  function renderNode(parent, n, wall) {
    const b = rvElement(parent, 'button', wall ? 'rv-wall' : 'rv-row');
    const l = n.layer;
    b.dataset.node = n.id;
    b.dataset.state = n.state;
    b.setAttribute('aria-pressed', String(n === pick));
    b.title = [l.file, l.label, n.title, canAnswer(n) ? '点击填写密码' : ''].filter(Boolean).join(' · ');
    b.setAttribute('aria-label', b.title);
    b.innerHTML = resourceIcon(n.state, n.waiting || n.state === 'sealed', wall, n === pick, stopped);
    if (wall) rvElement(b, 'span', 'rv-label', l.label.replace(/（.*?）/g, '').replace(/ (解压|解包|解密)$/, ''));
    else {
      rvElement(b, 'span', 'rv-name', l.file || l.label);
      if (l.file) rvElement(b, 'span', 'rv-kind', l.label);
    }
    rvElement(b, 'span', 'rv-mark', n.title);
    b.onclick = () => select(n, true, wall ? leaf : null);
    if (!wall && n.children.length) {
      const group = rvElement(parent, 'div', 'rv-branch');
      for (const child of n.children) renderNode(group, child, false);
    }
  }
  if (viewMode === 'wall') {
    const strip = rvElement(root, 'div', 'rv-strip');
    const track = rvElement(strip, 'div', 'rv-path');
    path.forEach(n => renderNode(track, n, true));
    if (leaf.layer.directoryVisible && leaf.layer.entries?.length && (preview || ['locked','ok'].includes(leaf.state))) {
      const file = rvElement(track, 'div', 'rv-file');
      file.innerHTML = '<svg viewBox="0 0 32 38" stroke="currentColor" stroke-width="1.5" fill="none" stroke-linejoin="round"><path d="M4 2h15l9 9v25H4zM19 2v9h9M10 18h12M10 24h9"/></svg>';
      rvElement(file, 'span', '', leaf.layer.entries[0]);
      rvElement(file, 'span', '', leaf.layer.entryCount > 1 ? `共 ${leaf.layer.entryCount} 项` : leaf.waiting ? '仅目录可见' : '目录条目');
    }
    if (!preview) {
    const key = rvElement(root, 'div', 'rv-key');
    for (const state of Object.keys(rvFills)) {
      const line = rvElement(key, 'span');
      line.dataset.state = state;
      rvElement(line, 'i').style.setProperty('--fill', `${Math.round(rvFills[state] * 100)}%`);
      line.append(state === 'wait' ? '待识别' : state === 'locked' ? '加密' : rvLabels[state]);
    }
    }
  } else {
    const tree = rvElement(root, 'div', 'rv-tree');
    for (const n of nodes) if (!n.parent) renderNode(tree, n, false);
  }
  const info = rvElement(root, 'div', 'rv-info');
  const detail = rvElement(info, 'div');
  const l = pick.layer;
  rvElement(detail, 'strong', '', [l.file, l.label].filter(Boolean).join(' · '));
  if (preview) detail.append(l.detail);
  else if (pick.waiting) {
    detail.append(passwordNotice(l));
    if (canAnswer(pick)) rvElement(info, 'button', 'btn sm primary rv-resume', '填写密码').onclick = () => select(pick, true, leaf);
    else detail.append(cancelPending.has(t.id) ? '正在取消任务。' : '密码输入请求已排队。');
  } else detail.append(pick.state === 'wait' && stopped ? '已取消' : pick.state === 'blocked' ? '识别受阻' : l.detail || pick.title);
  if (l.entries?.length) {
    const entries = rvElement(root, 'details', 'rv-entries');
    const count = l.entryCount || l.entries.length;
    rvElement(entries, 'summary', '', `${l.label === '分卷合并' ? '分卷' : '目录'} · ${count} 项` + (count > l.entries.length ? `（预览前 ${l.entries.length} 项）` : ''));
    for (const name of l.entries) rvElement(entries, 'div', '', name);
    entries.open = preview ? true : pick.state === 'locked';
  }
  return root;
}
const cancelPending = new Set();
const taskTiming = new Map();
function fmtDur(ms) {
  const s = Math.max(0, ms) / 1000;
  if (s < 60) return s.toFixed(1) + 's';
  return Math.floor(s / 60) + 'm ' + Math.round(s % 60) + 's';
}
function taskState(t) {
  if (t.status === 'done') return { text: '已完成', cls: 'done-chip' };
  if (t.status === 'failed' && t.error === '已取消') return { text: '已取消', cls: 'done-chip mute' };
  if (t.status === 'failed') return { text: '失败', cls: 'done-chip err' };
  if (t.layers?.some(l => l.waitingInput)) return { text: '等待密码', cls: 'done-chip err' };
  return { text: '进行中', cls: 'done-chip run' };
}
function renderTaskCard(t) {
  const card = document.createElement('div');
  card.className = 'card';
  const st = taskState(t);
  const head = document.createElement('div');
  head.className = 'card-head';
  const tm = taskTiming.get(t.id);
  const durText = tm && tm.end ? ' · 耗时 ' + fmtDur(tm.end - tm.start) : '';
  head.innerHTML = '<div class="fname"></div><span class="' + st.cls + '">' + st.text + '</span>' +
    '<div class="fmeta">' + (t.layers?.length || 0) + ' 个处理节点' + durText + '</div>';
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
    b.className = 'btn sm ghost';
    const pending = cancelPending.has(t.id);
    b.textContent = pending ? '取消中…' : '取消任务';
    b.disabled = pending;
    b.addEventListener('click', () => {
      if (cancelPending.has(t.id)) return;
      cancelPending.add(t.id);
      b.disabled = true;
      b.textContent = '取消中…';
      if (hostPwPending && hostPwTask === t.id) { hostPwPending = false; pwSubmitted = null; closeMask('pwMask'); }
      callHost('task.cancel', { id: t.id }).catch(e => { cancelPending.delete(t.id); b.disabled = false; b.textContent = '取消任务'; toast(e.message); });
    });
    actions.appendChild(b);
  }
  head.appendChild(actions);
  card.appendChild(head);

  card.appendChild(renderResourceView(t));
  if (t.status === 'failed' && t.error && t.error !== '已取消') {
    const fl = document.createElement('div');
    fl.className = 'fail-line';
    fl.innerHTML = '<b>失败原因</b>';
    fl.appendChild(document.createTextNode(t.error));
    card.appendChild(fl);
  }
  const log = document.createElement('div');
  log.className = 'log-line';
  log.textContent = t.status === 'running' && t.layers?.some(l => l.waitingInput) ? '已保留当前识别结果，等待输入密码。' : t.log || '等待处理…';
  card.appendChild(log);
  return card;
}

const hostTasks = new Map();
function applyTaskSnapshot(t) {
  if (t.status !== 'running') cancelPending.delete(t.id);
  const now = Date.now();
  let tm = taskTiming.get(t.id);
  if (!tm) { tm = { start: now, end: 0 }; taskTiming.set(t.id, tm); }
  if (t.status !== 'running' && !tm.end) {
    tm.end = now;
    if (t.status === 'done' && savedAction === '仅通知') toast('任务完成：' + baseNameOf(t.file || t.sourcePath));
  }
  hostTasks.set(t.id, t);
  if (t.status !== 'running' && hostPwPending && hostPwTask === t.id) {
    hostPwPending = false;
    resetPwInput();
    closeMask('pwMask');
  }
  refreshTaskCard(t);
}
function refreshTaskCard(t) {
  const old = resourceCards.get(t.id);
  const card = renderTaskCard(t);
  const selected = '[data-node][aria-pressed=true]';
  const before = old?.querySelector(selected);
  const after = card.querySelector(selected);
  const same = before && after && before.dataset.node === after.dataset.node;
  const entries = card.querySelector('.rv-entries');
  const former = old?.querySelector('.rv-entries');
  if (entries && former && same && before.dataset.state === after.dataset.state) entries.open = former.open;
  if (old) old.replaceWith(card);
  else document.getElementById('taskList').prepend(card);
  resourceCards.set(t.id, card);
  if (entries && former && same) entries.scrollTop = former.scrollTop;
  const strip = card.querySelector('.rv-strip');
  const tree = card.querySelector('.rv-tree');
  if (after && strip) {
    strip.scrollLeft = after.getBoundingClientRect().left - strip.getBoundingClientRect().left + (after.offsetWidth - strip.clientWidth) / 2;
    if (!same || before.dataset.state !== after.dataset.state) after.classList.add('rv-enter');
  }
  if (after && tree) tree.scrollTop = after.getBoundingClientRect().top - tree.getBoundingClientRect().top + (after.offsetHeight - tree.clientHeight) / 2;
}

function baseNameOf(p) { return String(p || '').split(/[\\/]/).pop() || String(p || ''); }
function fmtSize(n) {
  if (n == null || isNaN(n)) return '—';
  if (n < 1024) return n + ' B';
  const u = ['KB', 'MB', 'GB', 'TB'];
  let v = n, i = -1;
  do { v /= 1024; i++; } while (v >= 1024 && i < u.length - 1);
  return (v >= 100 ? v.toFixed(0) : v.toFixed(1)) + ' ' + u[i];
}
function parseHeadHex(dump) {
  if (!dump) return [];
  const line = String(dump).split('\n')[0] || '';
  const bar = line.indexOf('|');
  const hexPart = bar >= 0 ? line.slice(0, bar) : line;
  const out = [];
  hexPart.trim().split(/\s+/).slice(1).forEach(p => { if (out.length < 16 && /^[0-9A-Fa-f]{2}$/.test(p)) out.push(parseInt(p, 16)); });
  return out;
}
function magicFmt(b) {
  if (!b || b.length < 2) return '';
  const a = n => String.fromCharCode.apply(null, b.slice(0, n));
  if (b.length >= 5 && a(5) === 'SSEFE') return 'ENC';
  if (b.length >= 4 && (a(4) === 'ENC1' || a(4) === 'ENC0')) return 'ENC';
  if (b.length >= 8 && b[0] === 0x89 && b[1] === 0x50 && b[2] === 0x4E && b[3] === 0x47 && b[4] === 0x0D && b[5] === 0x0A && b[6] === 0x1A && b[7] === 0x0A) return 'PNG';
  if (b[0] === 0xFF && b[1] === 0xD8 && b[2] === 0xFF) return 'JPEG';
  if (b.length >= 6 && (a(6) === 'GIF87a' || a(6) === 'GIF89a')) return 'GIF';
  if (b[0] === 0x42 && b[1] === 0x4D) return 'BMP';
  if (b.length >= 12 && a(4) === 'RIFF' && String.fromCharCode.apply(null, b.slice(8, 12)) === 'WEBP') return 'WEBP';
  if (b.length >= 8 && b[0] === 0xD0 && b[1] === 0xCF && b[2] === 0x11 && b[3] === 0xE0 && b[4] === 0xA1 && b[5] === 0xB1 && b[6] === 0x1A && b[7] === 0xE1) return 'OLE 复合文档';
  if (b.length >= 4 && b[0] === 0x50 && b[1] === 0x4B && (b[2] === 3 || b[2] === 5) && (b[3] === 4 || b[3] === 6)) return 'ZIP';
  if (b.length >= 6 && a(6) === 'Rar!\x1A\x07') return (b.length >= 7 && b[6] === 1) ? 'RAR5' : 'RAR4';
  if (b.length >= 4 && b[0] === 0x37 && b[1] === 0x7A && b[2] === 0xBC && b[3] === 0xAF) return '7z';
  if (b[0] === 0x1F && b[1] === 0x8B) return 'GZIP';
  if (b.length >= 3 && a(3) === 'BZh') return 'BZIP2';
  if (b.length >= 6 && b[0] === 0xFD && b[1] === 0x37 && b[2] === 0x7A && b[3] === 0x58 && b[4] === 0x5A && b[5] === 0x00) return 'XZ';
  if (b.length >= 4 && b[0] === 0x28 && b[1] === 0xB5 && b[2] === 0x2F && b[3] === 0xFD) return 'ZSTD';
  if (b.length >= 4 && b[0] === 0x04 && b[1] === 0x22 && b[2] === 0x4D && b[3] === 0x18) return 'LZ4';
  if (b[0] === 0x4D && b[1] === 0x5A) return 'PE 可执行';
  return '';
}
function extFmt(name) {
  const ext = ((/\.([A-Za-z0-9]+)$/.exec(name || '') || [])[1] || '').toLowerCase();
  const map = { zip: 'ZIP', rar: 'RAR', '7z': '7z', tar: 'TAR', gz: 'GZIP', tgz: 'GZIP', bz2: 'BZIP2', xz: 'XZ', txz: 'XZ', zst: 'ZSTD', lz4: 'LZ4', enc: 'ENC', iso: 'ISO', png: 'PNG', jpg: 'JPEG', jpeg: 'JPEG', gif: 'GIF', bmp: 'BMP', webp: 'WEBP', exe: 'PE 可执行' };
  return map[ext] || '';
}
function probeBatchFile(path) {
  if (!IS_HOST) return Promise.resolve({ label: extFmt(baseNameOf(path)) || '未知格式', size: null });
  return callHost('analyze.hex', { path, offset: 0, count: 16 }).then(res => {
    const magic = magicFmt(parseHeadHex(res && res.dump));
    return { label: magic || extFmt(baseNameOf(path)) || '未知格式', size: (res && typeof res.total === 'number') ? res.total : null };
  }).catch(() => ({ label: '无法读取', size: null }));
}
let batchPaths = [];
function openBatchMask(paths) {
  batchPaths = paths.slice();
  const list = document.getElementById('batchList');
  document.getElementById('batchCount').textContent = paths.length + ' 个文件';
  list.innerHTML = '';
  paths.forEach(p => {
    const item = document.createElement('div');
    item.className = 'batch-item';
    item.title = p;
    item.innerHTML = '<i class="on"></i><span class="batch-name"></span><span class="batch-fmt">识别中…</span><span class="batch-size">—</span>';
    item.querySelector('.batch-name').textContent = baseNameOf(p);
    item.addEventListener('click', () => item.querySelector('i').classList.toggle('on'));
    list.appendChild(item);
    probeBatchFile(p).then(info => {
      const fmt = item.querySelector('.batch-fmt');
      fmt.textContent = info.label;
      if (info.label === '未知格式' || info.label === '无法读取') fmt.classList.add('unknown');
      item.querySelector('.batch-size').textContent = fmtSize(info.size);
    });
  });
  openMask('batchMask');
}
function batchSelected() {
  return [...document.querySelectorAll('#batchList .batch-item')]
    .filter(it => it.querySelector('i').classList.contains('on'))
    .map(it => it.title);
}
document.getElementById('batchCancel').addEventListener('click', () => closeMask('batchMask'));
document.getElementById('batchMask').addEventListener('click', e => { if (e.target.id === 'batchMask') closeMask('batchMask'); });
document.getElementById('batchAll').addEventListener('click', () => {
  const all = batchPaths;
  closeMask('batchMask');
  if (all.length) beginTasks(all);
});
document.getElementById('batchPick').addEventListener('click', () => {
  const sel = batchSelected();
  if (!sel.length) { toast('请至少勾选一个文件'); return; }
  closeMask('batchMask');
  beginTasks(sel);
});

async function startTasks(paths) {
  if (!paths || !paths.length) return;
  if (paths.length === 1) { await beginTasks(paths); return; }
  openBatchMask(paths);
}

async function beginTasks(paths) {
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
    setStage(0, 'fail', '等待密码', 25, '任务已取消');
    running = false;
    document.getElementById('demoRetry').style.display = 'inline-flex';
    logEl.textContent = '任务已取消';
    toast('任务已取消');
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

// The analysis page owns its switch and selection. Task cards retain their own preference.
const anVisual = document.getElementById('anVisual');
const anMind = document.getElementById('mind');
const anSwitch = document.getElementById('analysisView');
const anTabs = anMapCard.querySelector('.an-tabs');
const anView = { mode: 'wall', pane: 'steps', chosen: null, selected: null, pinned: false, layers: [], facts: new Map() };
try { if (localStorage.getItem('hy_analysis_view') === 'tree') anView.mode = 'tree'; } catch {}
anSwitch.replaceChildren(...Array.from(resourceSwitch.children, el => el.cloneNode(true)));
anSwitch.addEventListener('click', e => {
  const mode = e.target.closest('button')?.dataset.view;
  if (!['wall','tree'].includes(mode) || anView.mode === mode) return;
  anView.mode = mode;
  try { localStorage.setItem('hy_analysis_view', mode); } catch {}
  paintAnalysis();
});
anTabs.addEventListener('click', e => {
  const tab = e.target.closest('button');
  if (!tab || tab.disabled) return;
  anView.pinned = true;
  anView.pane = tab.dataset.pane;
  paintAnalysis();
});
function paintAnalysis(focus = false) {
  const files = anView.pane === 'files' && anView.layers.length > 0;
  const tree = !files && anView.mode === 'tree';
  for (const b of anSwitch.children) b.setAttribute('aria-pressed',String(b.dataset.view === anView.mode));
  for (const b of anTabs.children) {
    b.setAttribute('aria-pressed',String(b.dataset.pane === (files ? 'files' : 'steps')));
    if (b.dataset.pane === 'files') {
      b.disabled = !anView.layers.length;
      b.title = b.disabled ? '完成分析后可查看' : '只读预览，不解包到磁盘';
    }
  }
  anMind.hidden = !tree;
  anVisual.hidden = tree;
  const active = document.activeElement;
  const focusStep = active?.dataset?.step;
  const focusAction = active?.dataset?.evidence;
  anVisual.replaceChildren();
  if (tree) return;
  if (files) {
    const visual = renderResourceView({ layers: anView.layers, status: 'preview' }, {
      mode: anView.mode, chosen: anView.chosen,
      select(id, branch) { anView.chosen = {id, branch}; paintAnalysis(true); }
    });
    anVisual.appendChild(visual);
  } else {
    const root = rvElement(anVisual,'section','rv');
    root.setAttribute('aria-label','分析步骤');
    const track = rvElement(rvElement(root,'div','rv-strip'),'div','rv-path');
    const keys = Object.keys(bMeta);
    const facts = anView.facts;
    const pick = anView.selected || [...facts.keys()].at(-1);
    const running = anState.running && !anAsk.classList.contains('show') && !facts.has('concl');
    const next = running ? keys.find(k => !facts.has(k)) : null;
    for (const k of keys) {
      const items = facts.get(k);
      const state = items ? 'ok' : k === next ? 'wait' : 'pending';
      const b = rvElement(track,'button','rv-wall');
      b.type = 'button';
      b.dataset.step = k;
      b.dataset.state = state;
      b.disabled = !items;
      b.setAttribute('aria-pressed',String(pick === k));
      b.innerHTML = resourceIcon(state,false,true,pick === k,false);
      rvElement(b,'span','rv-label',bMeta[k].label);
      rvElement(b,'span','rv-mark',items ? (k === 'concl' ? '已生成' : items.length + ' 条依据') :
        state === 'wait' ? '分析中' : facts.has('concl') ? '未执行' : '待分析');
      b.onclick = () => { anView.selected = k; paintAnalysis(true); };
    }
    if (pick) {
      const info = rvElement(root,'div','rv-info');
      const detail = rvElement(info,'div');
      rvElement(detail,'strong','',bMeta[pick].label);
      for (const line of facts.get(pick)) rvElement(detail,'span','an-fact',line);
      const labels = {head:'查看文件头',ext:'查看文件属性',tail:'查看文件尾',rule:'查阅 Wiki',concl:'查看结果'};
      const jump = rvElement(info,'button','btn sm ghost',labels[pick]);
      jump.dataset.evidence = pick;
      jump.onclick = () => jumpEvidence(pick);
      if (anView.selected && running) {
        rvElement(info,'button','btn sm ghost','跟随进度').onclick = () => { anView.selected = null; paintAnalysis(true); };
      }
    }
  }
  const selected = anVisual.querySelector('button[aria-pressed=true]');
  if (focus) selected?.focus({preventScroll:true});
  else if (focusStep || focusAction) {
    const saved = Array.from(anVisual.querySelectorAll('button')).find(b =>
      (focusStep && b.dataset.step === focusStep) || (focusAction && b.dataset.evidence === focusAction));
    saved?.focus({preventScroll:true});
  }
  const strip = anVisual.querySelector('.rv-strip');
  const treeBox = anVisual.querySelector('.rv-tree');
  if (strip && selected) strip.scrollLeft = selected.getBoundingClientRect().left - strip.getBoundingClientRect().left + (selected.offsetWidth-strip.clientWidth)/2;
  if (treeBox && selected) treeBox.scrollTop = selected.getBoundingClientRect().top - treeBox.getBoundingClientRect().top + (selected.offsetHeight-treeBox.clientHeight)/2;
}
paintAnalysis();


function setAnStatus(text, cls) {
  asDot.className = 'as-dot' + (cls ? ' ' + cls : '');
  anStatusTxt.textContent = text;
}
function resetAnView() {
  anView.facts.clear();
  Object.assign(anView,{layers:[],chosen:null,selected:null,pane:'steps',pinned:false});
  anBranches.innerHTML = '';
  document.getElementById('resText').textContent = '';
  document.getElementById('resGo').hidden = false;
  document.getElementById('resExport').disabled = false;
  anResult.classList.remove('show');
  anAsk.classList.remove('show');
  anState.resolver = null;
  document.getElementById('resEvidence').innerHTML = '';
  paintAnalysis();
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
  if (!anView.facts.has(key)) anView.facts.set(key,[]);
  anView.facts.get(key).push(text);
  let br = anBranches.querySelector('[data-b="' + key + '"]');
  if (!br) {
    br = document.createElement('div');
    br.className = 'mbranch';
    br.dataset.b = key;
    br.innerHTML = '<div class="mb-node">' + bMeta[key].icon + bMeta[key].label + '</div><div class="mleaves"></div>';
    anBranches.appendChild(br);
  }
  const leaf = document.createElement('button');
  leaf.type = 'button';
  leaf.className = 'mleaf';
  leaf.textContent = text;
  leaf.title = key === 'ext' ? '点击查看文件属性' : key === 'rule' ? '点击打开规则库（Wiki）' : key === 'concl' ? '点击查看分析结果' : '点击查看十六进制依据';
  leaf.addEventListener('click', () => jumpEvidence(key));
  br.querySelector('.mleaves').appendChild(leaf);
  paintAnalysis();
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
function finishAnalysis(text, failed = false) {
  anState.running = false;
  anAsk.classList.remove('show');
  if (!failed && !anView.facts.has('concl')) addLeaf('concl',text);
  document.getElementById('resGo').hidden = failed;
  setAnStatus(failed ? '分析失败' : '分析完成',failed ? 'err' : 'ok');
  paintAnalysis();
  document.getElementById('resText').textContent = text;
  renderEvidenceChips();
  anResult.classList.add('show');
  anState.running = false;
  anRunBtn.disabled = false;
  anRunBtn.textContent = '重新分析';
}
const EV_LABELS = { head: '文件头 · 十六进制', ext: '后缀与体积 · 属性', tail: '尾部结构 · 十六进制', rule: '规则匹配 · Wiki' };
function renderEvidenceChips() {
  const box = document.getElementById('resEvidence');
  if (!box) return;
  box.innerHTML = '';
  const have = [...anBranches.querySelectorAll('.mbranch')].map(b => b.dataset.b);
  const keys = ['head', 'ext', 'tail', 'rule'].filter(k => have.indexOf(k) >= 0);
  if (!keys.length) return;
  const tip = document.createElement('span');
  tip.className = 'res-ev-tip';
  tip.textContent = '查看依据：';
  box.appendChild(tip);
  keys.forEach(k => {
    const b = document.createElement('button');
    b.className = 'res-chip';
    b.type = 'button';
    b.dataset.ev = k;
    b.textContent = EV_LABELS[k];
    b.title = '点击跳转到对应依据 / 入口';
    b.addEventListener('click', () => jumpEvidence(k));
    box.appendChild(b);
  });
}
function gotoWikiCategory(keyword) {
  const cats = [...document.querySelectorAll('#wcats .wcat')];
  const idx = cats.findIndex(c => c.textContent.indexOf(keyword) >= 0);
  if (idx < 0) return false;
  go('wiki');
  cats[idx].click();
  return true;
}
async function openHexEvidence(where) {
  const w = document.getElementById('hexWrap');
  const pre = document.getElementById('hexdump');
  if (!w || !pre) return;
  if (IS_HOST) {
    if (!anState.path) { toast('请先选择文件'); return; }
    try {
      if (where === 'tail') {
        const probe = await callHost('analyze.hex', { path: anState.path, offset: 0, count: 16 });
        const total = (probe && probe.total) || 0;
        const last = Math.max(0, Math.floor(Math.max(0, total - 1) / hexState.page) * hexState.page);
        await loadHexPage(last);
      } else {
        await loadHexPage(0);
      }
      anManual.classList.add('show');
      w.classList.add('show');
      pre.scrollTop = where === 'tail' ? pre.scrollHeight : 0;
      toast(where === 'tail' ? '已定位到文件尾部（最后一页）' : '已定位到文件头（偏移 0）');
    } catch (e) {
      toast('读取十六进制失败：' + e.message);
    }
    return;
  }
  if (!pre.textContent) pre.textContent = sampleHex();
  anManual.classList.add('show');
  w.classList.add('show');
  pre.scrollTop = where === 'tail' ? pre.scrollHeight : 0;
  toast(where === 'tail' ? '已定位到文件尾部（演示）' : '已定位到文件头（演示）');
}
function jumpEvidence(kind) {
  if (kind === 'head' || kind === 'tail') { openHexEvidence(kind); return; }
  if (kind === 'ext') {
    if (IS_HOST) document.getElementById('anFileBox').click();
    else toast('文件属性（演示）');
    return;
  }
  if (kind === 'rule') {
    if (!gotoWikiCategory('疑难')) toast('未找到对应的规则条目');
    return;
  }
  if (kind === 'concl') {
    anResult.scrollIntoView({ block: 'nearest' });
  }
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
      paintAnalysis();
      await callHost('analyze.start', { path: anState.path, mode: 'deep',run:String(anState.runId) });
    } catch (e) {
      anState.running = false;
      anRunBtn.disabled = false;
      anRunBtn.textContent = '开始分析';
      setAnStatus('无法开始分析：' + e.message, 'err');
      paintAnalysis();
    }
    return;
  }
  if (!anState.key) { toast('请先选择文件'); return; }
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
  if (anState.mode === b.dataset.mode) return;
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
  resetAnView();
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
    anRunBtn.textContent = '分析中…';
    paintAnalysis();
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
document.getElementById('resExport').addEventListener('click', async e => {
  const btn = e.currentTarget;
  if (!IS_HOST) { toast('请在桌面版中导出分析日志'); return; }
  const run = String(anState.runId);
  btn.disabled = true;
  try {
    const saved = await callHost('analyze.export', {run});
    if (saved?.file) toast('已导出分析日志 · ' + saved.file);
  } catch (err) { toast('导出失败：' + err.message); }
  finally { btn.disabled = false; }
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
  const si = document.getElementById('wikiSearch');
  if (si && si.value) si.value = '';
  wikiSearchOn = false;
  document.querySelectorAll('.wcat').forEach(x => x.classList.remove('active'));
  c.classList.add('active');
  restoreWikiView();
}));

let wikiPages = [];
let wikiIndex = 0;
let wikiStaticHtml = null;
let wikiSearchOn = false;
function renderWiki(st) {
  wikiPages = ((st && st.pages) || []).map(page => {
    if (page.title !== 'wiki说明' || typeof page.content !== 'string') return page;
    const content = page.content.replace('<span>“↑↑↓↓←→←→BA”即可开启编辑模式', '<span>在网页端，依次按下“↑↑↓↓←→←→BA”即可开启编辑模式');
    return content === page.content ? page : { ...page, content };
  });
  wikiSearchOn = false;
  wikiStaticHtml = null;
  const setWikiEl = document.getElementById('setWikiState');
  if (setWikiEl) setWikiEl.textContent = (st && (st.version || st.syncedAt))
    ? ('数据 ' + (st.version || '—') + ' · 上次同步 ' + (st.syncedAt || '—'))
    : (wikiPages.length ? ('已加载 ' + wikiPages.length + ' 个分类') : '暂无数据');
  const sInp = document.getElementById('wikiSearch');
  if (sInp) sInp.value = '';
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
      wikiSearchOn = false;
      if (sInp) sInp.value = '';
      catsArr.forEach((x, j) => x.classList.toggle('active', j === i));
      content.innerHTML = wikiFixImages(wikiPages[i].content);
      content.scrollTop = 0;
    });
    catsArr.push(b);
    cats.appendChild(b);
  });
  content.innerHTML = wikiFixImages(wikiPages[wikiIndex].content);
  content.scrollTop = 0;
}
const WIKI_ASSET_BASE = 'https://heyue-org.github.io/';
const WIKI_IMG_FALLBACK = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" width="360" height="120"><rect width="100%" height="100%" fill="#232836"/><text x="50%" y="50%" fill="#9aa4ba" font-size="13" text-anchor="middle" dominant-baseline="middle">图片加载失败</text></svg>');
function wikiFixImages(html) {
  if (!html || html.indexOf('<img') < 0) return html;
  const box = document.createElement('div');
  box.innerHTML = html;
  box.querySelectorAll('img').forEach(img => {
    const src = (img.getAttribute('src') || '').trim();
    if (src && !/^(https?:|data:)/i.test(src)) {
      img.setAttribute('src', WIKI_ASSET_BASE + src.replace(/\\/g, '/').replace(/^\/+/, ''));
    }
    img.setAttribute('loading', 'lazy');
    img.setAttribute('referrerpolicy', 'no-referrer');
  });
  return box.innerHTML;
}
document.getElementById('wcontent').addEventListener('error', e => {
  const t = e.target;
  if (t && t.tagName === 'IMG' && t.getAttribute('data-fallback') !== '1') {
    t.setAttribute('data-fallback', '1');
    t.src = WIKI_IMG_FALLBACK;
  }
}, true);
function wikiStripHtml(html) {
  const d = document.createElement('div');
  d.innerHTML = html || '';
  return d.textContent || '';
}
function restoreWikiView() {
  const box = document.getElementById('wcontent');
  if (!box) return;
  if (wikiPages.length) box.innerHTML = wikiFixImages((wikiPages[wikiIndex] || wikiPages[0] || {}).content || '');
  else if (wikiStaticHtml != null) box.innerHTML = wikiFixImages(wikiStaticHtml);
  box.scrollTop = 0;
}
function wikiFindHits(q) {
  const lower = q.toLowerCase();
  const hits = [];
  let sources;
  if (wikiPages.length) {
    sources = wikiPages.map(p => ({ title: p.title || '未命名', text: wikiStripHtml(p.content) }));
  } else {
    const box = document.getElementById('wcontent');
    if (wikiStaticHtml == null && box) wikiStaticHtml = box.innerHTML;
    const cur = document.querySelector('#wcats .wcat.active');
    sources = [{ title: cur ? cur.textContent : '当前页面', text: wikiStripHtml(wikiStaticHtml || '') }];
  }
  sources.forEach(src => {
    const idx = src.text.toLowerCase().indexOf(lower);
    if (idx < 0) return;
    const start = Math.max(0, idx - 24);
    const end = Math.min(src.text.length, idx + q.length + 40);
    hits.push({
      title: src.title,
      before: (start > 0 ? '…' : '') + src.text.slice(start, idx),
      match: src.text.slice(idx, idx + q.length),
      after: src.text.slice(idx + q.length, end) + (end < src.text.length ? '…' : '')
    });
  });
  return hits;
}
function wikiApplySearch() {
  const inp = document.getElementById('wikiSearch');
  const box = document.getElementById('wcontent');
  if (!inp || !box) return;
  const q = inp.value.trim();
  if (!q) {
    if (wikiSearchOn) { wikiSearchOn = false; restoreWikiView(); }
    return;
  }
  if (!wikiSearchOn) {
    if (!wikiPages.length && wikiStaticHtml == null) wikiStaticHtml = box.innerHTML;
    wikiSearchOn = true;
  }
  const hits = wikiFindHits(q);
  box.innerHTML = '';
  box.scrollTop = 0;
  if (!hits.length) {
    const em = document.createElement('div');
    em.className = 'wres-empty';
    em.textContent = '未找到包含「' + q + '」的内容';
    box.appendChild(em);
    return;
  }
  const tip = document.createElement('div');
  tip.className = 'wres-tip';
  tip.textContent = '搜索「' + q + '」：' + hits.length + ' 条相关结果';
  box.appendChild(tip);
  hits.forEach(h => {
    const item = document.createElement('div');
    item.className = 'wres-item';
    const t = document.createElement('div');
    t.className = 'wres-title';
    t.textContent = h.title;
    const p = document.createElement('div');
    p.className = 'wres-snip';
    if (h.before) p.appendChild(document.createTextNode(h.before));
    const mk = document.createElement('mark');
    mk.textContent = h.match;
    p.appendChild(mk);
    if (h.after) p.appendChild(document.createTextNode(h.after));
    item.appendChild(t);
    item.appendChild(p);
    box.appendChild(item);
  });
}
document.getElementById('wikiSearch').addEventListener('input', wikiApplySearch);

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
    chip.textContent = ({ok:'正常', partial:'部分缺失', unknown:'无法确认'})[r.state] || '缺失';
    const btn = document.createElement('button');
    if (r.state === 'ok' || r.actionable === false) {
      btn.className = 'btn sm ghost';
      btn.textContent = r.state === 'ok' ? '已安装' : '请重新检测';
      btn.disabled = true;
    } else {
      btn.className = 'btn sm primary';
      btn.textContent = r.key === 'dx9' ? '修复' : '安装';
      btn.addEventListener('click', async () => {
        const rescan = document.getElementById('rescanBtn');
        if (rescan.disabled) return;
        btn.disabled = rescan.disabled = true;
        btn.textContent = r.key === 'vc2022' ? '正在安装…' : '处理中…';
        try {
          const res = await callHost('runtime.install', { key: r.key });
          toast(res.msg || '已处理');
          const fresh = await callHost('runtime.scan');
          renderRuntime(fresh);
        } catch (e) {
          toast('安装失败：' + e.message);
          btn.disabled = false;
          btn.textContent = r.key === 'dx9' ? '修复' : '安装';
        } finally { rescan.disabled = false; }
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
  anRoot.innerHTML = '<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M6 3h8l4 4v14H6z"/><path d="M14 3v4h4"/></svg>';
  anRoot.append(name);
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
  if (!d || (d.run && d.run !== String(anState.runId))) return;
  if (d.type === 'structure') {
    anView.layers = d.layers || [];
    if (!anView.pinned && (anView.layers.length > 1 || anView.layers[0]?.directoryVisible || anView.layers[0]?.tone === 'blocked')) anView.pane = 'files';
    paintAnalysis();
    return;
  }
  if (d.type === 'error') { finishAnalysis(d.text || '分析失败',true); return; }
  if (d.type === 'status') {
    setAnStatus(d.text || '分析中…', 'run');
  } else if (d.type === 'leaf') {
    if (bMeta[d.branch]) addLeaf(d.branch, d.text);
    setAnStatus('分析中…', 'run');
  } else if (d.type === 'ask') {
    anAskTxt.textContent = d.text;
    anAsk.classList.add('show');
    setAnStatus('等待选择','');
    paintAnalysis();
    anRunBtn.disabled = false;
    anRunBtn.textContent = '重新分析';
    anRunBtn.disabled = true;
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
    case 'moduleState': handleModuleStateEvent(data); break;
    case 'module.page.failed': if (data) moduleViewFailed(data.id); break;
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
    case 'update.progress': upd.updateStatus.textContent='正在下载更新 '+data.pct+'%'; break;
    case 'announcement.refresh': loadAnnouncement(); break;
    case 'pw.progress': {
      const recOpen = document.getElementById('recMask').classList.contains('show');
      const hint = document.getElementById(recOpen ? 'recHint' : 'pwHint');
      if (hint) {
        hint.style.color = 'var(--muted)';
        const sp = data.speed ? ('　' + Math.round(data.speed).toLocaleString() + ' 次/秒') : '';
        hint.textContent = (data.msg || '破解中…') + (data.tries ? ('　已试 ' + data.tries.toLocaleString() + ' 个' + sp) : '');
      }
      break;
    }
  }
}

function applyHostState(st) {
  hostState = st;
  const s = st.settings || {};
  if (st.version) document.querySelectorAll('[data-product-version]').forEach(el => { el.textContent = 'v' + st.version; });
  showUpdateMode(s.updateMode);
  showAutoWiki(s.autoSyncWiki);
  showSavedSwitch(s.rememberPassword!==false);
  if (s.theme) setTheme(s.theme);
  applyLookSettings(s.bgBrightness == null ? 38 : s.bgBrightness, s.cardBrightness == null ? 38 : s.cardBrightness, s.cardBlur == null ? 70 : s.cardBlur, s.fontBrightness ?? 50);
  if (s.customBg) {
    customBg.url = s.customBg;
    customBg.fx = Number.isFinite(s.bgOffsetX) ? s.bgOffsetX : 0;
    customBg.fy = Number.isFinite(s.bgOffsetY) ? s.bgOffsetY : 0;
    customBg.zoom = Math.min(3, Math.max(1, Number(s.bgZoom) || 1));
    customSw.classList.add('has');
    customSw.style.backgroundImage = 'url("' + s.customBg + '")';
    if (s.theme === 'custom') setTheme('custom');
  }
  const lockBtn = document.getElementById('lockToggle');
  lockBtn.classList.toggle('on', !!s.aspectLocked);
  outputDir = s.outputDir || '';
  updateDirUI();
  showDoneAction(s.afterAction);
  renderEngines(st.engines);
  renderRuntime(st.runtime);
  renderWiki(st.wiki);
  registerModulePages((!(s && s.modulesEnabled === false) && Array.isArray(st.modules)) ? st.modules : []);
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
    if(st.settings?.autoSyncWiki) document.getElementById("syncBtn").click();
    if (st.runtime == null || st.engines == null) {
      const rows = await callHost('runtime.scan').catch(() => null);
      if (rows) renderRuntime(rows);
    }
  } catch (e) {
    toast('初始化失败：' + e.message);
  }
  loadAnnouncement();
  if (mode!=='off') setTimeout(()=>runUpdateCheck(true),1400);
  loadCommunity();
  refreshModules();
}

document.addEventListener('keydown', e => {
  if (linkDialog.open) {
    if (e.key === 'Escape') { e.preventDefault(); closeLinkDialog(); }
    return;
  }
  if (e.ctrlKey && e.key === ',') { e.preventDefault(); go('settings'); }
  if (e.key !== 'Escape') return;
  const isOpen = id => { const el = document.getElementById(id); return !!(el && el.classList.contains('show')); };
  if (isOpen('recMask')) { closeRecMask(); return; }
  if (isOpen('pwMask')) { dismissPw(); return; }
  if (isOpen('dirMask')) { finishDir(null); return; }
  ['announceMask', 'batchMask', 'helpMask', 'cropMask', 'propMask', 'imgMask', 'nvDetailMask', 'groupMask'].forEach(id => { if (isOpen(id)) closeMask(id); });
  hideUpdate();
});

if (IS_HOST) {
  document.querySelectorAll('.win-ctrl').forEach((el, i) => {
    el.style.pointerEvents = 'auto';
    el.style.cursor = 'pointer';
    el.addEventListener('click', () => {
      const op = i === 0 ? 'min' : i === 1 ? 'max' : 'close';
      callHost('window', { op }).catch(() => {});
    });
    el.addEventListener('keydown', e => {
      if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); el.click(); }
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
  const upd = document.getElementById('nvUpdated');
  title.textContent = nvCatLabel;
  if (upd) upd.textContent = (nvVersion || nvUpdatedAt) ? ('数据' + (nvVersion ? ' ' + nvVersion : '') + (nvUpdatedAt ? ' · 更新于 ' + nvUpdatedAt : '')) : '';
  if (!nvData) {
    if (nvLoading) {
      grid.innerHTML = '<div class="nv-empty">正在加载站点数据…</div>';
    } else {
      grid.innerHTML = '<div class="nv-empty">站点数据加载失败<br><button class="btn sm ghost" id="nvRetry">重试</button></div>';
      const r = document.getElementById('nvRetry');
      if (r) r.addEventListener('click', loadNav);
    }
    count.textContent = nvLoading ? '正在加载…' : '共 0 个站点';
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
  count.textContent = q ? ('找到 ' + items.length + ' 个站点') : ('共 ' + items.length + ' 个站点');
  grid.style.gridTemplateColumns = 'repeat(' + nvCols + ',1fr)';
  if (!items.length) {
    if (q) {
      grid.innerHTML = '';
      const em = document.createElement('div');
      em.className = 'nv-empty';
      em.appendChild(document.createTextNode('没有找到匹配「' + nvQuery.trim() + '」的站点'));
      em.appendChild(document.createElement('br'));
      const cb = document.createElement('button');
      cb.className = 'btn sm ghost';
      cb.id = 'nvClearSearch';
      cb.textContent = '清空搜索';
      cb.addEventListener('click', () => {
        nvQuery = '';
        const si = document.getElementById('nvSearch');
        if (si) si.value = '';
        renderNav();
      });
      em.appendChild(cb);
      grid.appendChild(em);
    } else {
      grid.innerHTML = '<div class="nv-empty">这个分类还没有站点</div>';
    }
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
  if (nvData && (nvVersion || nvUpdatedAt)) {
    const rb = document.getElementById('nvRefresh');
    if (rb) rb.title = '导航数据' + (nvVersion ? ' ' + nvVersion : '') + (nvUpdatedAt ? ' · 更新于 ' + nvUpdatedAt : '');
  }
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

async function refreshDataStatus() {
  const navEl = document.getElementById('setNavState');
  if (!navEl) return;
  if (!IS_HOST) { navEl.textContent = '当前 2026.12.29.1 · 已是最新（演示）'; return; }
  try {
    const r = await callHost('data.check');
    if (r && r.nav) {
      const cur = r.nav.current || '未知';
      const lat = r.nav.latest || '未知';
      if(r.nav.localOnly){navEl.textContent=(r.nav.bundled?'内置 ':'本地 ')+cur;return;}
      navEl.textContent = r.nav.hasUpdate
        ? ('当前 ' + cur + ' → 最新 ' + lat + '（有更新）')
        : ('当前 ' + cur + ' · 已是最新' + (lat !== '未知' && lat !== cur ? '（最新 ' + lat + '）' : ''));
    } else {
      navEl.textContent = (r && r.error) ? ('检查失败：' + r.error) : '尚未检查';
    }
  } catch (e) {
    navEl.textContent = '检查失败：' + e.message;
  }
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
    btn.title = '导航数据' + (nvVersion ? ' ' + nvVersion : '') + (nvUpdatedAt ? ' · 更新于 ' + nvUpdatedAt : '');
    renderNav();
    toast(r.warning || ('导航数据已更新' + (nvVersion ? '（' + nvVersion + '）' : '')));
  } catch (e) {
    toast('导航数据更新失败：' + e.message);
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

function loadCommunity() {
  if (!IS_HOST) return;
  callHost('community.list').then(r => {
    if (!r || !Array.isArray(r.groups)) return;
    const list = r.groups.filter(g => g && g.active !== false && (g.name || g.link));
    if (!list.length) return;
    const box = document.getElementById('grpList');
    if (!box) return;
    box.textContent = '';
    list.forEach(g => {
      const card = document.createElement(g.link ? 'a' : 'div');
      card.className = 'grp-card';
      if (g.link) { card.href = g.link; card.target = '_blank'; card.rel = 'noopener'; }
      const dot = document.createElement('span'); dot.className = 'grp-dot';
      const tx = document.createElement('span'); tx.className = 'grp-text';
      const b = document.createElement('b'); b.textContent = g.name || '交流群';
      const sm = document.createElement('small');
      sm.textContent = g.desc || (g.number ? ('群号 ' + g.number) : '点击加入');
      tx.appendChild(b); tx.appendChild(sm);
      card.appendChild(dot); card.appendChild(tx);
      box.appendChild(card);
    });
  }).catch(() => { });
}

go('tasks');
if (IS_HOST) hostInit();
