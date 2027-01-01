// Zeitreise: Stand eines Release an einem früheren Zeitpunkt. Wird in der App und auf der Prüferseite verwendet.
'use strict';
function timeTravel(h, load, dt) {
  const box = h('section', { class: 'card stack' });
  const out = h('div', { class: 'stack' });
  const slider = h('input', { type: 'range', min: '0', max: '0', step: '1', value: '0', 'aria-label': 'Zeitpunkt wählen' });
  const label = h('strong');
  let marks = [];
  const show = async (ts) => {
    const d = await load(ts);
    label.textContent = dt(d.ts);
    out.replaceChildren(
      h('div', { class: 'tiles' }, ...[['Einträge', d.entries.length], ['Freigegeben', d.approved], ['Risiko', d.risk], ['Kenntnisnahmen', d.acks]]
        .map(([l, n]) => h('div', { class: 'tile' }, h('div', { class: 'kicker', text: l }), h('div', { class: 'n', text: n })))),
      d.seals.length ? h('p', { class: 'muted', text: 'Versiegelt: ' + d.seals.map(s => s.version + ' am ' + dt(s.ts) + ' durch ' + s.approvedBy).join(', ') }) : h('p', { class: 'muted', text: 'Zu diesem Zeitpunkt noch nicht versiegelt.' }),
      h('ul', { class: 'plain' }, ...d.entries.map(e => h('li', null, h('strong', { text: e.title }), ' · ' + e.status + ' · Risiko ' + e.risk,
        h('span', { class: 'muted', text: ' · zuletzt geändert ' + dt(e.changedAt) + ' von ' + e.changedBy })))));
    return d;
  };
  const failed = (e) => out.replaceChildren(h('div', { class: 'msg bad', role: 'alert', text: 'Der Stand liess sich nicht laden: ' + ((e && e.message) || 'keine Verbindung') + '.' }));
  slider.addEventListener('input', () => show(marks[+slider.value]).catch(failed));
  box.append(h('h2', null, 'Zeitreise: Stand am ', label), slider, out);
  (async () => {
    const now = await show(new Date().toISOString());
    marks = now.marks.length ? now.marks : [now.ts];
    slider.max = String(marks.length - 1); slider.value = String(marks.length - 1);
    if (!now.marks.length) slider.disabled = true;
  })().catch(failed);
  return box;
}
