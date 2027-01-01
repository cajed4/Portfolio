/* ---------- session / account state ---------- */
let session = null;       // {name, email, role} once logged in as patient/provider
let staffSession = null;  // {name} once logged in as staff
let pendingGo = null;     // view to jump to right after a successful login

function renderAccount(){
  const el = $('#acctArea');
  if(session){
    el.innerHTML = `<span class="small" style="color:#EDF7F9">Signed in as ${session.name}</span><button class="btn sm" id="logoutBtn">Log out</button>`;
    $('#logoutBtn').onclick=()=>{ session=null; renderAccount(); go('home'); };
  } else {
    el.innerHTML = `<button class="btn sm primary" data-go="login">Log In</button>`;
  }
}

/* ---------- view routing ---------- */
function go(v){
  if(v==='tickets' && !session){ pendingGo='tickets'; v='login'; }
  $$('.view').forEach(e=>e.classList.toggle('on',e.id==='v-'+v));
  $('#pubHeader').style.display = (v==='staff'||v==='stafflogin') ? 'none' : '';
  $$('[data-nav]').forEach(b=>{ if(b.dataset.nav===v) b.setAttribute('aria-current','page'); else b.removeAttribute('aria-current'); });
  $('#mainNav').classList.remove('open'); $('#burger').setAttribute('aria-expanded','false');
  $('#chat').classList.remove('on'); $('#fab').setAttribute('aria-expanded','false');
  window.scrollTo(0,0);
}
document.addEventListener('click',e=>{
  const g = e.target.closest('[data-go]'); if(g){ e.preventDefault(); go(g.dataset.go); return; }
  if(e.target.closest('[data-chat]')){ toggleChat(true); }
});
$('#burger').onclick=()=>{ const o=$('#mainNav').classList.toggle('open'); $('#burger').setAttribute('aria-expanded',o); };
renderAccount();
