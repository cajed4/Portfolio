/* ---------- new ticket form ---------- */
$$('#idType button').forEach(b=>b.onclick=()=>{
  $$('#idType button').forEach(x=>x.setAttribute('aria-pressed',x===b));
  $('#idLbl').textContent=b.dataset.t;
  $('#idVal').placeholder = b.dataset.t==='Email address' ? 'you@example.com' : 'e.g. C-204518';
});
$('#subj').addEventListener('input',e=>{
  $('#subjHint').textContent = e.target.value.length>3 ? 'Showing articles related to “'+e.target.value+'”…' : 'Tip: start typing and we\'ll suggest articles that may help right away.';
});
$('#ticketForm').onsubmit=e=>{
  e.preventDefault();
  const ok = $('#idVal').value.trim() && $('#cat').value;
  $('#formErr').style.display = ok?'none':'block';
  if(!ok) return;
  $('#ticketForm').style.display='none'; $('#ticketOk').style.display='block';
  window.scrollTo(0,0);
};
