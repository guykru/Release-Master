// Seite für Empfänger: zeigt die Fassung für die eigene Zielgruppe und nimmt die Kenntnisnahme entgegen.
'use strict';
(async () => {
  const { api, h, logo, dt, dateCh, show, noAccess, token } = PUB;
  if (!token) return noAccess('Bitte öffnen Sie den Link aus Ihrer E-Mail.');
  let d;
  try { d = await api('/api/public/recipient'); } catch (e) { return noAccess(e.status === 401 ? 'Bitte fragen Sie beim Absender nach einem neuen Link.' : e.message); }
  const status = h('div');
  const actions = h('div', { class: 'row' });
  const drawAck = () => {
    if (d.ackAt) { actions.replaceChildren(); status.replaceChildren(h('div', { class: 'msg ok', role: 'status', text: 'Bestätigt am ' + dt(d.ackAt) + '. Danke, Ihre Kenntnisnahme ist vermerkt.' })); return; }
    actions.replaceChildren(
      h('button', { type: 'button', class: 'btn p', text: 'Gelesen und verstanden', onclick: async () => { try { d.ackAt = (await api('/api/public/recipient/ack', 'POST')).ackAt; drawAck(); } catch (e) { status.replaceChildren(h('div', { class: 'msg bad', text: e.message })); } } }),
      h('button', { type: 'button', class: 'btn', text: 'Frage stellen', onclick: () => q.hidden = !q.hidden }));
  };
  const qText = h('textarea', { rows: '3', 'aria-label': 'Ihre Frage', maxlength: '4000' });
  const q = h('form', { class: 'stack', hidden: true, onsubmit: async ev => { ev.preventDefault(); if (!qText.value.trim()) return;
    try { await api('/api/public/recipient/question', 'POST', { text: qText.value }); q.replaceChildren(h('div', { class: 'msg ok', role: 'status', text: 'Danke, Ihre Frage ist beim Release-Team angekommen.' })); } catch (e) { status.replaceChildren(h('div', { class: 'msg bad', text: e.message })); } } },
    h('label', { class: 'f' }, 'Ihre Frage an das Release-Team', qText), h('div', null, h('button', { class: 'btn', text: 'Frage senden' })));
  const r = d.release;
  show(h('article', { class: 'card stack pubcard' },
    h('div', { class: 'row' }, logo(), h('span', { class: 'muted', text: (r.customer ? r.customer + ' · ' : '') + 'Release-Info für ' + d.audienceLabel })),
    h('h1', { text: r.name }),
    h('p', { class: 'muted', text: 'Einführung ' + (dateCh(r.planned) || 'offen') + ' · Fassung ' + r.version + ' · freigegeben am ' + dt(r.ts) }),
    d.live ? h('div', { class: 'msg ' + (d.live.state === 'Abgeschlossen' ? 'ok' : 'warn'), role: 'status' }, h('strong', { text: d.live.title + '. ' }), d.live.text,
      d.live.hypercareContact ? h('div', { text: 'Bei Problemen' + (d.live.hypercareUntil ? ' bis ' + dateCh(d.live.hypercareUntil) : '') + ': ' + d.live.hypercareContact }) : null) : null,
    h('p', { text: 'Guten Tag ' + d.name + '. Hier steht, was sich für Sie ändert.' }),
    ...d.items.map(i => h('section', { class: 'item' },
      h('h2', { text: i.title }), h('p', { text: i.text }),
      i.tech ? h('p', { class: 'mono muted', text: i.tech }) : null,
      i.risk ? h('span', { class: 'pill r-' + i.risk, text: 'Risiko ' + i.risk }) : null)),
    d.items.length ? null : h('p', { class: 'muted', text: 'Für Ihre Zielgruppe gibt es in diesem Release keine Einträge.' }),
    status, actions, q));
  drawAck();
})();
