// Prüferseite: nur lesen. Kette prüfen, Nachweis-Paket laden, Zeitreise.
'use strict';
(async () => {
  const { api, h, logo, dt, dateCh, show, noAccess, token } = PUB;
  if (!token) return noAccess('Bitte öffnen Sie den Link, den Sie erhalten haben.');
  let d;
  try { d = await api('/api/public/audit'); } catch (e) { return noAccess(e.status === 401 ? 'Bitte fragen Sie beim Administrator nach einem neuen Link.' : e.message); }
  const result = h('div');
  // Fehler (Link abgelaufen, keine Verbindung) in der Seite zeigen, statt dass der Knopf scheinbar nichts tut.
  const failed = (e) => result.replaceChildren(h('div', { class: 'msg bad', role: 'alert',
    text: e && e.status === 401 ? 'Der Link gilt nicht mehr. Bitte fragen Sie beim Administrator nach einem neuen.' : 'Das hat nicht geklappt: ' + ((e && e.message) || 'keine Verbindung') + '. Bitte später erneut versuchen.' }));
  const safe = (f) => async (...a) => { try { await f(...a); } catch (e) { failed(e); } };
  const verify = async () => {
    const v = await api('/api/public/audit/verify');
    const bad = v.seals.filter(s => !s.ok);
    result.replaceChildren(h('div', { class: 'msg ' + (v.audit.ok && !bad.length ? 'ok' : 'bad'), role: 'status',
      text: (v.audit.ok ? 'Audit-Trail intakt: ' + v.audit.count + ' Einträge.' : 'Audit-Trail gebrochen bei Eintrag ' + v.audit.brokenAt + '.') + ' ' +
        (bad.length ? 'Versiegelte Fassungen verändert: ' + bad.map(s => '#' + s.id).join(', ') : 'Alle ' + v.seals.length + ' versiegelten Fassungen stimmen.') }));
  };
  const download = async (r) => {
    const res = await fetch('/api/public/audit/releases/' + r.id + '/evidence', { headers: { 'X-Access-Token': token } });
    if (!res.ok) { result.replaceChildren(h('div', { class: 'msg bad', text: 'Download nicht möglich (' + res.status + ').' })); return; }
    const a = h('a', { href: URL.createObjectURL(await res.blob()), download: 'Nachweis-' + r.name.replace(/[^\w.-]+/g, '_') + '-' + r.version + '.zip' });
    document.body.append(a); a.click(); a.remove();
  };
  const travel = h('div');
  const pick = (r) => travel.replaceChildren(timeTravel(h, (ts) => api('/api/public/audit/releases/' + r.id + '/at?ts=' + encodeURIComponent(ts)), dt));
  show(
    h('div', { class: 'banner', role: 'note' }, logo(), h('span', null, 'Prüfer-Zugang für ', h('strong', { text: d.name }), ' · Kunde ' + d.customer + ' · nur lesen · gültig bis ' + dt(d.expires) + ' · jeder Aufruf wird protokolliert')),
    h('div', { class: 'head' }, h('div', null, h('div', { class: 'kicker', text: 'Prüfer-Modus' }), h('h1', { text: 'Alles, was die Revision sehen will' })),
      h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn p', text: 'Siegel und Kette prüfen', onclick: safe(verify) }))),
    result,
    h('section', { class: 'card stack' }, h('h2', { text: 'Versiegelte Releases' }),
      d.releases.length ? h('div', { class: 'scroll' }, h('table', null,
        h('thead', null, h('tr', null, ...['Release', 'Fassung', 'Freigegeben', 'Prüfwert', ''].map(t => h('th', { text: t })))),
        h('tbody', null, ...d.releases.map(r => h('tr', null,
          h('td', null, h('strong', { text: r.name }), h('div', { class: 'muted', text: r.customer + (r.planned ? ' · Einführung ' + dateCh(r.planned) : '') })),
          h('td', { text: r.version }), h('td', null, dt(r.ts), h('div', { class: 'muted', text: r.approvedBy })),
          h('td', { class: 'mono', title: r.hash, text: r.hash.slice(0, 8) + ' … ' + r.hash.slice(-8) }),
          h('td', null, h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn s', text: 'Nachweis-Paket', onclick: () => safe(download)(r) }),
            h('button', { type: 'button', class: 'btn s', text: 'Zeitreise', onclick: () => pick(r) })))))))) : h('p', { class: 'muted', text: 'Noch keine versiegelten Releases.' })),
    travel);
})();
