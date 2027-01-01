/* ---------- patient/provider login ---------- */
$('#pwToggle').onclick=()=>{
  const show = $('#loginPass').type==='password';
  $('#loginPass').type = show?'text':'password';
  $('#pwToggle').textContent = show?'Hide':'Show';
};
$('#forgotBtn').onclick=()=>{ $('#forgotOut').style.display='block'; };
$('#loginForm').onsubmit=e=>{
  e.preventDefault();
  const email=$('#loginEmail').value.trim(), pass=$('#loginPass').value;
  if(!email || !pass){ $('#loginErr').style.display='block'; return; }
  $('#loginErr').style.display='none';
  session = { name: mine.find(t=>t.email===email)?.who || 'Maria Alvarez', email, role:'Patient' };
  renderAccount();
  $('#lk').value = email;
  renderCust();
  const dest = pendingGo || 'tickets'; pendingGo = null;
  go(dest);
};

/* ---------- staff login ---------- */
$('#staffLoginForm').onsubmit=e=>{
  e.preventDefault();
  const id=$('#staffId').value.trim(), pass=$('#staffPass').value;
  if(!id || !pass){ $('#staffLoginErr').style.display='block'; return; }
  $('#staffLoginErr').style.display='none';
  staffSession = { name: id.toLowerCase().startsWith('dana') ? 'Dana K.' : id };
  $('#staffName').textContent = staffSession.name;
  go('staff');
};
$('#staffExit').onclick=()=>{ staffSession=null; go('home'); };
