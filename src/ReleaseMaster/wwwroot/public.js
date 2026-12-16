// Gemeinsame Hilfen für die öffentlichen Seiten (Empfänger und Prüfer). Der Zugang steht im URL-Fragment
// und wird sofort aus der Adresszeile entfernt; er geht nur als Header an den Server, nie in Server-Logs.
'use strict';
// Darstellung wie in der App gewählt (Mein Konto › Darstellung), sonst wie das System.
(() => { const t = localStorage.getItem('rm-theme'); if (t === 'hell' || t === 'dunkel') document.documentElement.setAttribute('data-theme', t === 'dunkel' ? 'dark' : 'light'); })();
const PUB = (() => {
  const key = 'rm-token-' + location.pathname;
  if (location.hash.length > 20) { sessionStorage.setItem(key, location.hash.slice(1)); history.replaceState(null, '', location.pathname); }
  const token = sessionStorage.getItem(key) || '';
  async function api(url, method, body) {
    const opt = { method: method || 'GET', headers: { 'X-Access-Token': token } };
    if (body !== undefined) { opt.body = JSON.stringify(body); opt.headers['Content-Type'] = 'application/json'; }
    const r = await fetch(url, opt);
    const text = await r.text();
    let data = null; try { data = text ? JSON.parse(text) : null; } catch { data = text; }
    if (!r.ok) { const e = new Error(typeof data === 'string' ? data : 'Fehler ' + r.status); e.status = r.status; throw e; }
    return data;
  }
  function h(tag, attrs, ...kids) {
    const e = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === undefined || v === null || v === false) continue;
      if (k === 'class') e.className = v; else if (k === 'text') e.textContent = v;
      else if (k.startsWith('on')) e.addEventListener(k.slice(2), v); else if (k === 'disabled') e.disabled = !!v; else e.setAttribute(k, v === true ? '' : v);
    }
    for (const k of kids.flat()) if (k !== null && k !== undefined && k !== false) e.append(k instanceof Node ? k : String(k));
    return e;
  }
  const logo = () => { const i = h('img', { src: 'logo.svg', alt: '', width: '32', height: '32', class: 'publogo' }); i.addEventListener('error', () => i.remove()); return i; };
  const dt = (iso) => iso ? new Date(iso).toLocaleString('de-CH', { dateStyle: 'short', timeStyle: 'short' }) : '';
  const dateCh = (d) => d ? d.split('-').reverse().join('.') : '';
  const show = (...nodes) => document.getElementById('main').replaceChildren(...nodes);
  const noAccess = (what) => show(h('div', { class: 'card stack' }, h('h1', { text: 'Kein Zugang' }),
    h('p', { text: 'Dieser Link ist ungültig oder abgelaufen. ' + what })));
  return { token, api, h, logo, dt, dateCh, show, noAccess };
})();
