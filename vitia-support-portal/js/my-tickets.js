/* ---------- "My tickets" (patient/provider customer-facing view) ---------- */
const mine = TICKETS.filter(t=>t.mine);
let custSel = mine[0].id;

function renderCust(){
  $('#custList').innerHTML = mine.map(t=>`<button class="tk ${t.id===custSel?'sel':''}" data-id="${t.id}"><div class="top"><span>${t.id}</span><span>Updated ${t.upd}</span></div><b>${t.subj}</b><div class="bot"><span>${t.cat}</span>${chip(t.st)}</div></button>`).join('');
  $$('#custList .tk').forEach(b=>b.onclick=()=>{custSel=b.dataset.id;renderCust();});
  const t = mine.find(x=>x.id===custSel);
  const stage = {'Open':1,'In Progress':2,'Waiting on Customer':2,'Resolved':3}[t.st];
  $('#custDetail').innerHTML = `
    <div class="detail-head"><div><span class="small muted">${t.id} · ${t.cat}</span><h2 style="margin:2px 0 0">${t.subj}</h2></div>${chip(t.st)}</div>
    <div class="progress" aria-label="Ticket progress">
      <div class="on">Received</div><div class="${stage>=1?'on':''}">Assigned</div><div class="${stage>=2?'on':''}">In progress</div><div class="${stage>=3?'on':''}">Resolved</div>
    </div>
    ${thread(t,false)}
    ${t.st==='Resolved' ? `<div class="replybox"><p class="muted small">This ticket is resolved. Something still not right? <a href="#" data-go="new">Open a new ticket</a>.</p></div>` :
    `<div class="replybox"><label class="f small" for="cr">Add a reply</label><textarea id="cr" placeholder="Write a message to the support team…"></textarea><div style="display:flex;justify-content:space-between;margin-top:8px;flex-wrap:wrap;gap:8px"><button class="btn sm">Attach a file</button><button class="btn sm primary">Send reply</button></div></div>`}`;
}
renderCust();
