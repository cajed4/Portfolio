/* ---------- home hero + browse/documentation wiring ---------- */
$('#heroSearch').onsubmit=e=>{e.preventDefault(); go('browse');};
$('#artList').innerHTML = ARTICLES.map(a=>`<li><button data-go="article"><span><b>${a[0]}</b><br><span class="tag" style="margin-top:4px">${a[1]}</span></span><small>${a[2]}</small></button></li>`).join('');
$$('.audience button').forEach(b=>b.onclick=()=>{$$('.audience button').forEach(x=>x.setAttribute('aria-pressed',x===b));});
$$('#roleChips, #v-browse .chips, #v-tickets .chips').forEach(c=>$$('button',c).forEach(b=>b.onclick=()=>{$$('button',c).forEach(x=>x.setAttribute('aria-pressed',x===b));}));
