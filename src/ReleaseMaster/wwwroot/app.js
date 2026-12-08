// Die Kategorien müssen zu Limits.Categories in Program.cs passen.
const CATS=['Neu','Fehlerbehebung','Sicherheit','Breaking Change'];
const api=(u,m,b)=>fetch(u,{method:m||'GET',headers:{'Content-Type':'application/json'},body:b?JSON.stringify(b):undefined}).then(r=>r.ok?r.json().catch(()=>null):Promise.reject(r.status));
const el=(t,p,...k)=>{const e=Object.assign(document.createElement(t),p||{});k.forEach(c=>e.append(c));return e;};
let current=null;
async function loadRels(){
  const rows=await api('/api/releases');const tb=document.getElementById('rels');tb.replaceChildren();
  rows.forEach(r=>{const b=el('button',{className:'sec',textContent:'Öffnen'});b.onclick=()=>openRel(r);
    tb.append(el('tr',null,el('td',{textContent:r.name}),el('td',{textContent:r.customer}),el('td',{textContent:r.version}),el('td',{textContent:r.status}),el('td',{textContent:r.planned}),el('td',null,b)));});
}
async function loadAudit(){
  const rows=await api('/api/audit');const tb=document.getElementById('audit');tb.replaceChildren();
  rows.forEach(a=>tb.append(el('tr',null,el('td',{textContent:a.ts.slice(0,19).replace('T',' ')}),el('td',{textContent:a.user}),el('td',{textContent:a.action}),el('td',{textContent:a.detail}),el('td',{textContent:a.hash.slice(0,12)+'…'}))));
}
async function openRel(r){
  current=r;document.getElementById('detail').hidden=false;document.getElementById('dTitle').textContent=r.name+' · '+r.version;
  const list=await api('/api/releases/'+r.id+'/entries');const box=document.getElementById('entries');box.replaceChildren();
  list.forEach(e=>{
    const cat=el('select',{ariaLabel:'Kategorie'});CATS.forEach(c=>cat.append(el('option',{textContent:c,value:c,selected:c===e.category})));
    const title=el('input',{value:e.title,placeholder:'Titel',ariaLabel:'Titel'});
    const desc=el('input',{value:e.description,placeholder:'Beschreibung für den Kunden',ariaLabel:'Beschreibung'});
    const save=()=>api('/api/entries/'+e.id,'PUT',{category:cat.value,title:title.value,description:desc.value,impact:e.impact,reference:e.reference}).then(loadAudit);
    [cat,title,desc].forEach(i=>i.onchange=save);
    const del=el('button',{className:'sec',textContent:'Entfernen'});del.onclick=()=>api('/api/entries/'+e.id,'DELETE').then(()=>{openRel(r);loadAudit();});
    box.append(el('div',{className:'entry'},cat,title,desc,del));
  });
}
document.getElementById('addEntry').onclick=()=>api('/api/releases/'+current.id+'/entries','POST',{category:'Neu'}).then(()=>{openRel(current);loadAudit();});
document.getElementById('newRel').onsubmit=ev=>{ev.preventDefault();const f=new FormData(ev.target);
  api('/api/releases','POST',{name:f.get('name'),customer:f.get('customer'),planned:f.get('planned')}).then(()=>{ev.target.reset();loadRels();loadAudit();});};
loadRels();loadAudit();
