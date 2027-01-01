/* ---------- AI assistant chat widget ---------- */
function toggleChat(force){
  const on = force === undefined ? !$('#chat').classList.contains('on') : force;
  $('#chat').classList.toggle('on',on); $('#fab').setAttribute('aria-expanded',on);
  if(on) setTimeout(()=>$('#chatIn').focus(),50);
}
$('#fab').onclick=()=>toggleChat(); $('#chatX').onclick=()=>toggleChat(false); $('#openChat2').onclick=()=>toggleChat(true);
$('#chatForm').onsubmit=e=>{
  e.preventDefault(); const v=$('#chatIn').value.trim(); if(!v) return;
  const log=$('#log'); log.insertAdjacentHTML('beforeend',`<div class="bub u"></div>`); log.lastChild.textContent=v; $('#chatIn').value='';
  setTimeout(()=>{ log.insertAdjacentHTML('beforeend',`<div class="bub">Here's what I found in our guides. <span class="src">Sources: <button data-go="article">Related article</button></span></div><div class="bub handoff">Not what you needed? I can hand this over to our support team. <span class="src"><button data-go="new">Create a ticket</button></span></div>`); log.scrollTop=log.scrollHeight; },600);
  log.scrollTop=log.scrollHeight;
};
