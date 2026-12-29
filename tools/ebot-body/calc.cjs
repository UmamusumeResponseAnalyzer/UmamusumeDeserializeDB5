#!/usr/bin/env node
// tools/ebot-body/calc.cjs —— 用 ebot-uma.cn 的模拟器引擎离线算「单独马身」
//
// 输入：
//   --html   站点 database.html 原文（含 ENG 与 UI 两段内联脚本）
//   --core   EBD["dbCore"] 脚本
//   --sim    EBD["dbSim"] 脚本
//   --courses 赛道 id 逗号分隔；默认取 dbConf.courses 全部
//   --out    输出 JSON 路径
//   --styles  0,1,2,3（默认全部）
//   --skills  all（默认，pkIndex 全部技能）
//
// 输出：{ meta, body: {cid:{style:{skillId:马身}}}, range: {cid:{style:{skillId:[lo,hi]}}} }
//
// 原理：页面里 ENG 是纯计算引擎，UI 脚本用轻量 DOM stub 跑起来后
// 在 dbSimPro 的 return 之前注入导出，拿到 spec/soloSetup/S0/pkIndex。
const fs = require('fs');
const path = require('path');
const vm = require('vm');

function parseArgs(argv) {
  const out = {};
  for (let i = 2; i < argv.length; i++) {
    const k = argv[i].replace(/^--/, '');
    if (argv[i + 1] === undefined || argv[i + 1].startsWith('--')) {
      out[k] = true;            // 布尔开关，如 --check
    } else {
      out[k] = argv[i + 1];
      i++;
    }
  }
  return out;
}

function loadBlocks(html) {
  const blocks = [];
  const re = /<script([^>]*)>([\s\S]*?)<\/script>/g;
  let m;
  while ((m = re.exec(html))) blocks.push({ attrs: m[1], body: m[2] });
  const eng = blocks.find((b) => b.body.includes('const ENG = (() =>'));
  const ui = blocks.find((b) => b.body.includes('function soloOf('));
  if (!eng || !ui) throw new Error('database.html 里找不到 ENG/UI 内联脚本，站点结构可能已变化');
  const inlineJson = {};
  for (const b of blocks) {
    const idm = /id="([^"]+)"/.exec(b.attrs);
    if (idm && /application\/json/.test(b.attrs)) inlineJson[idm[1]] = b.body;
  }
  return { eng: eng.body, ui: ui.body, inlineJson };
}

function fakeEl(id) {
  const el = {
    id, value: '', textContent: '', innerHTML: '', className: '', dataset: {}, style: {},
    disabled: false, open: false, src: '', alt: '', loading: '', decoding: '', hidden: false,
    classList: { add() {}, remove() {}, toggle() {}, contains() { return false; } },
    children: [], childNodes: [],
    append() {}, appendChild() {}, prepend() {}, remove() {}, removeChild() {}, insertBefore() {},
    addEventListener() {}, removeEventListener() {}, focus() {}, blur() {}, select() {},
    click() {}, setAttribute() {}, getAttribute() { return null; }, hasAttribute() { return false; },
    querySelector() { return fakeEl(); }, querySelectorAll() { return []; },
    closest(sel) { if (sel === 'button') return el; if (sel && sel[0] === '#') return ('#' + el.id) === sel ? el : null; return null; },
    scrollIntoView() {}, getBoundingClientRect() { return { top: 0, left: 0, width: 0, height: 0, bottom: 0, right: 0 }; },
    cloneNode() { return fakeEl(el.id); }, contains() { return false; }, matches() { return false; },
    dispatchEvent() { return true; }, showModal() { el.open = true; }, close() { el.open = false; }
  };
  return el;
}

function makeSandbox(inlineJson) {
  const store = new Map();
  const els = new Map();
  const sb = {
    console,
    setTimeout: (fn) => { try { fn(); } catch (e) {} return 0; },
    clearTimeout() {}, setInterval: () => 0, clearInterval() {},
    requestAnimationFrame: (fn) => { try { fn(0); } catch (e) {} return 0; },
    cancelAnimationFrame() {}, requestIdleCallback: () => 0, cancelIdleCallback() {},
    queueMicrotask: (fn) => { try { fn(); } catch (e) {} },
    performance: { now: () => Date.now() },
    localStorage: {
      getItem: (k) => (store.has(k) ? store.get(k) : null),
      setItem: (k, v) => store.set(k, String(v)),
      removeItem: (k) => store.delete(k), clear: () => store.clear(),
      key: (i) => [...store.keys()][i] ?? null, get length() { return store.size; }
    },
    navigator: { userAgent: 'node', language: 'ja' },
    location: { href: 'https://ebot-uma.cn/database.html', hash: '', search: '', pathname: '/database.html', reload() {}, assign() {}, replace() {} },
    history: { replaceState() {}, pushState() {} },
    matchMedia: () => ({ matches: false, addEventListener() {}, addListener() {}, removeEventListener() {} }),
    fetch: () => Promise.reject(new Error('offline')),
    WebSocket: function () { this.close = () => {}; this.send = () => {}; this.addEventListener = () => {}; },
    IntersectionObserver: function () { this.observe = () => {}; this.unobserve = () => {}; this.disconnect = () => {}; },
    ResizeObserver: function () { this.observe = () => {}; this.unobserve = () => {}; this.disconnect = () => {}; },
    MutationObserver: function () { this.observe = () => {}; this.disconnect = () => {}; this.takeRecords = () => []; },
    getComputedStyle: () => ({ getPropertyValue: () => '', width: '0px', height: '0px' }),
    alert() {}, confirm: () => false, prompt: () => null,
    scrollTo() {}, scroll() {}, scrollBy() {},
    crypto: { randomUUID: () => '00000000-0000-0000-0000-000000000000' },
    URL, URLSearchParams, TextEncoder, TextDecoder,
    Element: function () {}, Node: function () {}, HTMLElement: function () {},
    CustomEvent: function () {}, Event: function (t) { this.type = t; this.bubbles = true; },
    DOMParser: function () { this.parseFromString = () => fakeEl(''); },
    Blob: function () {}, FileReader: function () {},
    Image: function () { this.addEventListener = () => {}; },
    addEventListener() {}, removeEventListener() {}, dispatchEvent() { return true; },
    innerWidth: 1280, innerHeight: 800, devicePixelRatio: 1, scrollX: 0, scrollY: 0,
    getSelection: () => ({ removeAllRanges() {}, addRange() {} }),
    open: () => null, focus() {}, blur() {},
    MessageChannel: function () { this.port1 = { onmessage: null }; this.port2 = { postMessage() {} }; }
  };
  sb.self = sb; sb.window = sb; sb.globalThis = sb; sb.parent = sb; sb.top = sb;
  sb.EBD = {};
  const getEl = (id) => {
    if (!els.has(id)) {
      const e = fakeEl(id);
      if (inlineJson[id] !== undefined) e.textContent = inlineJson[id];
      els.set(id, e);
    }
    return els.get(id);
  };
  const doc = {
    title: 'ebot', readyState: 'complete', hidden: false, visibilityState: 'visible', cookie: '',
    documentElement: fakeEl('html'), body: fakeEl('body'), head: fakeEl('head'),
    getElementById: getEl,
    querySelector: (sel) => getEl(String(sel).replace(/^#/, '')),
    querySelectorAll: () => [],
    createElement: () => fakeEl(''), createTextNode: () => ({}),
    createDocumentFragment: () => fakeEl(''),
    addEventListener() {}, removeEventListener() {},
    fonts: { addEventListener() {} },
    implementation: { createHTMLDocument: () => doc }
  };
  sb.document = doc;
  sb.$ = getEl;
  return sb;
}

function buildEngine(html, coreSrc, simSrc) {
  const { eng, ui, inlineJson } = loadBlocks(html);
  const MARK = "return { show, hide, on: () => !$('dbSimV').hidden };";
  const at = ui.indexOf(MARK);
  if (at < 0) throw new Error('UI 脚本里找不到 dbSimPro 的 return 标记，站点结构可能已变化');
  const injected = ui.slice(0, at) + 'globalThis.__eb = { spec, soloSetup, S0, pkIndex, applies, rateOf, cardsOf }; ' + ui.slice(at);

  const sb = makeSandbox(inlineJson);
  vm.createContext(sb);
  vm.runInContext(coreSrc, sb, { timeout: 120000 });
  vm.runInContext(simSrc, sb, { timeout: 120000 });
  vm.runInContext(eng + '\n;globalThis.ENG = ENG;', sb, { timeout: 120000 });
  vm.runInContext(injected, sb, { timeout: 180000 });
  if (!sb.__eb) throw new Error('引擎初始化失败：未能导出计算函数');
  return { eb: sb.__eb, sb };
}

function main() {
  const args = parseArgs(process.argv);
  const checkOnly = process.argv.includes('--check');
  const need = checkOnly ? ['html', 'core', 'sim'] : ['html', 'core', 'sim', 'out', 'courses'];
  for (const k of need) if (!args[k]) throw new Error('缺少参数 --' + k);
  if (!fs.existsSync(args.html)) throw new Error('找不到 ' + args.html);
  if (!fs.existsSync(args.core)) throw new Error('找不到 ' + args.core);
  if (!fs.existsSync(args.sim)) throw new Error('找不到 ' + args.sim);

  const html = fs.readFileSync(args.html, 'utf8');
  const coreSrc = fs.readFileSync(args.core, 'utf8');
  const simSrc = fs.readFileSync(args.sim, 'utf8');
  const { eb } = buildEngine(html, coreSrc, simSrc);

  const styles = (args.styles || '0,1,2,3').split(',').map((x) => Number(x));
  const all = eb.pkIndex().map((x) => x.id);
  if (checkOnly) {
    console.log('ok: 引擎与站点数据可加载，技能 ' + all.length + ' 个');
    return;
  }
  const meta = { source: 'ebot-uma.cn simulator', skills: all.length, styles, courses: [] };
  const body = {};
  const range = {};

  if (!args.courses) throw new Error('缺少参数 --courses');
  const courseIds = args.courses.split(',').filter(Boolean);

  const t0 = Date.now();
  let done = 0;
  for (const cid of courseIds) {
    const tc = Date.now();
    body[cid] = {}; range[cid] = {};
    for (const sty of styles) {
      eb.S0.crs = cid; eb.S0.sty = sty;
      const SO = eb.soloSetup();
      if (!SO) throw new Error('无法初始化赛道 ' + cid + ' 跑法 ' + sty);
      const b = {}; const r = {};
      let skipped = 0;
      for (const id of all) {
        try {
          const rec = { id, b: -1, on: true, pre: false, lv: 0, ov: {} };
          const sp = eb.spec(rec, SO.C, SO.S);
          // 与站点「无法发动」同一判定：适配限制不满足或发动率为 0 的技能不写入
          const cd = sp.F && sp.F.cd;
          if (cd && !(eb.applies(cd, SO.C, SO.S) && eb.rateOf(cd, SO.S) > 0)) { skipped++; continue; }
          if (sp.why) continue;
          const v = SO.soloOf({ rec, ...sp });
          if (Number.isFinite(v.solo)) b[id] = Math.round(v.solo * 100) / 100;
          // 浮动区间：只对随机发动技能再跑一次 detail，取 24 个采样点的 min/max
          if (sp.rnd) {
            const d = SO.soloOf({ rec, ...sp }, true);
            const vals = (d && d.pts ? d.pts.map((p) => p[2]) : []).filter((x) => Number.isFinite(x));
            if (vals.length) r[id] = [Math.round(Math.min(...vals) * 100) / 100, Math.round(Math.max(...vals) * 100) / 100];
          }
        } catch (e) {
          throw new Error(`赛道 ${cid} 跑法 ${sty} 技能 ${id} 计算失败`, { cause: e });
        }
      }
      body[cid][sty] = b; range[cid][sty] = r;
      if (skipped) meta.skipped = (meta.skipped || 0) + skipped;
    }
    meta.courses.push(cid);
    done++;
    const skills = Object.keys(body[cid][styles[0]] || {}).length;
    console.log(`[${done}/${courseIds.length}] ${cid} 跑法 ${styles.length} 技能 ${skills} ${((Date.now() - tc) / 1000).toFixed(1)}s`);
  }
  meta.elapsedMs = Date.now() - t0;

  fs.mkdirSync(path.dirname(path.resolve(args.out)), { recursive: true });
  fs.writeFileSync(args.out, JSON.stringify({ meta, body, range }));
  const kb = (fs.statSync(args.out).size / 1024).toFixed(0);
  console.log('courses=' + meta.courses.length + ' styles=' + styles.length + ' skills=' + all.length + ' ms=' + meta.elapsedMs + ' out=' + args.out + ' (' + kb + 'KB)');
}

main();
