// One set of controls, two transports. The installed package only uses the standalone one.
export function createModuleUI(surface, request, branch = () => {}) {
  // Local history is only valid for this mounted view. Moving changes visibility,
  // never replays a button, a native picker or a business request.
  function panels(render, blocked) {
    const stack = [];
    let index = 0;
    function reset() { stack.length = index = 0; }
    function enter(panel) {
      branch();
      stack.length = index;
      if (stack[index - 1] !== panel) stack[index++] = panel;
    }
    function close(panel) {
      const i = stack.indexOf(panel);
      if (i < 0) return;
      if (i < index) index--;
      stack.splice(i, 1);
    }
    function move(step) {
      if (working || blocked()) return true;
      const next = index + step;
      if (next < 0 || next > stack.length) return false;
      index = next;
      render(stack.slice(0, index));
      return true;
    }
    return { enter, close, reset, move };
  }
  // Keep all callbacks bound to their own surface, even if a later visit reuses the shadow root.
  const $ = id => surface.querySelector('#' + CSS.escape(id));
  const messages = {cancelled:'已取消选择。',busy:'上一项操作还在进行，请稍后重试。',permission_denied:'模块未获得此操作的授权。',invalid_path:'请选择本地普通目录或文件，不能是整块磁盘。',linked_path:'不支持链接或重定向目录。',candidate_missing:'文件已移动，请重新扫描。',unknown_candidate:'候选已失效，请重新扫描。',stale_revision:'资料已经更新，请重新打开后再编辑。',choose_cp932_or_gbk:'编码可能是日文 CP932 或中文 GBK。请指定编码后重新选择文件。',invalid_encoding:'编码不匹配，请改选编码。',unsupported_encoding:'暂不支持这个编码。',unsupported_format:'只支持 TXT、KS 和 RPY 明文文件。',binary_content:'文件含二进制内容，无法按明文读取。',file_too_large:'文件超过 4 MB。',text_limit:'文件超过 5 万条，或单行超过 16384 字符。',no_text:'没有找到可提取的文字。',already_exported:'这一版已导出，不会覆盖已有文件。',duplicate_term:'同一个原词只能指定一种译法。',invalid_terms:'请检查术语长度和数量。',invalid_edit:'请检查行号、译文长度和控制字符。',invalid_field:'请检查填写的内容。',unavailable:'进程未响应，请先重新打开并核对结果。',unknown_draft:'请重新打开原脚本。'};
  let working = false;
  async function call(action, params = {}) {
    const result = await request(action, params);
    if (!result) throw new Error(messages.unavailable);
    if (!result.ok) throw new Error(messages[result.error] || '未能完成操作：' + result.error);
    return result.data;
  }
  function node(tag, text, cls = '') {
    const el = document.createElement(tag);
    el.textContent = text;
    el.className = cls;
    return el;
  }
  function notice(text = '', bad = false) {
    $('notice').textContent = text;
    $('notice').classList.toggle('error', bad);
  }
  async function run(fn) {
    if (working) return;
    working = surface.inert = true;
    notice();
    try { await fn(); }
    catch (e) { notice(e.message, true); }
    finally { working = surface.inert = false; }
  }
  function bind(key, fn) { $(key).onclick = () => run(fn); }
  function button(text, fn) {
    const b = node('button', text);
    b.type = 'button';
    b.onclick = () => run(fn);
    return b;
  }
  function pages(offset, total, limit) {
    $('prev').disabled = offset === 0;
    $('next').disabled = offset + limit >= total;
    $('range').textContent = total ? `${offset+1}–${Math.min(offset+limit,total)} / ${total}` : '0 条';
  }
  const scrollTop = () => (surface === document.body ? window : surface.getRootNode().host)?.scrollTo(0, 0);
  return { $, call, node, notice, run, bind, button, pages, messages, scrollTop, panels };
}

export function standaloneUI() {
  const id = document.body.dataset.module;
  const pending = new Map();
  let serial = 0;
  window.chrome.webview.addEventListener('message', ({ data }) => {
    if (data?.source !== 'hy-host' || data.id !== id || !pending.has(data.requestId)) return;
    pending.get(data.requestId)(data);
    pending.delete(data.requestId);
  });
  return createModuleUI(document.body, (action, params) => new Promise((resolve, reject) => {
    const requestId = ++serial;
    const msg = { source: 'hy-module', id, requestId, action, params };
    if (JSON.stringify(msg).length > 250000) throw new Error('本次内容过长，请分批保存。');
    pending.set(requestId, resolve);
    try { window.chrome.webview.postMessage(msg); }
    catch (e) { pending.delete(requestId); reject(e); }
  }));
}
