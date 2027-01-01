/* ---------- staff console (internal ticket queue) ---------- */
let staffSel = TICKETS[0].id;

function renderStaff(){
  const q = $('#sq').value.toLowerCase(), f = $('#sf').value;
  const rows = TICKETS.filter(t=>(!f||t.st===f)&&(!q||(t.id+t.who+t.email+t.cid+t.subj).toLowerCase().includes(q)));
  $('#staffRows').innerHTML = rows.map(t=>`<tr class="${t.id===staffSel?'sel':''}" data-id="${t.id}" tabindex="0"><td><b>${t.id}</b><br><span class="muted small">${t.subj.length>34?t.subj.slice(0,34)+'…':t.subj}</span></td><td>${t.who}<br><span class="muted small">${t.role}</span></td><td>${t.cat}</td><td><span class="pri ${t.pri}">${t.pri}</span></td><td>${chip(t.st)}</td><td class="muted small">${t.upd}</td></tr>`).join('') || `<tr><td colspan="6" class="muted" style="padding:24px">No tickets match your filters.</td></tr>`;
  $$('#staffRows tr[data-id]').forEach(r=>{ r.onclick=()=>{staffSel=r.dataset.id;renderStaff();}; r.onkeydown=e=>{if(e.key==='Enter'){staffSel=r.dataset.id;renderStaff();}}; });
  const t = TICKETS.find(x=>x.id===staffSel) || TICKETS[0];
  const opt = (arr,v)=>arr.map(a=>`<option ${a===v?'selected':''}>${a}</option>`).join('');
  $('#staffDetail').innerHTML = `
    <div class="detail-head"><div><span class="small muted">${t.id} · ${t.cat}</span><h2 style="margin:2px 0 0">${t.subj}</h2></div>${chip(t.st)}</div>
    <div class="acct"><span><b>Customer:</b> ${t.who} (${t.role})</span><span><b>Email:</b> ${t.email}</span><span><b>Customer ID:</b> ${t.cid}</span></div>
    <div class="controls">
      <div><label for="s1">Status</label><select id="s1">${opt(['Open','In Progress','Waiting on Customer','Resolved'],t.st)}</select></div>
      <div><label for="s2">Assignee</label><select id="s2">${opt(['Unassigned','Dana K.','Luis M.','Sam T.'],t.asg)}</select></div>
      <div><label for="s3">Priority</label><select id="s3">${opt(['Low','Normal','High','Urgent'],t.pri)}</select></div>
    </div>
    ${thread(t,true)}
    <div class="replybox">
      <div class="tabs"><button class="on" data-tab="r">Reply to customer</button><button data-tab="n">Internal note</button></div>
      <textarea placeholder="Write your reply…"></textarea>
      <div style="display:flex;justify-content:space-between;margin-top:8px;flex-wrap:wrap;gap:8px"><button class="btn sm">Insert KB article</button><div style="display:flex;gap:8px"><button class="btn sm">Send</button><button class="btn sm primary">Send &amp; resolve</button></div></div>
    </div>`;
  $$('#staffDetail .tabs button').forEach(b=>b.onclick=()=>{ $$('#staffDetail .tabs button').forEach(x=>x.classList.toggle('on',x===b)); $('#staffDetail textarea').placeholder = b.dataset.tab==='n'?'Only visible to the support team…':'Write your reply…'; });
  $('#s1').onchange=e=>{t.st=e.target.value;renderStaff();renderCust();};
}
$('#sq').oninput=renderStaff; $('#sf').onchange=renderStaff;
renderStaff();
