/* ---------- article "was this helpful?" feedback ---------- */
$$('[data-vote]').forEach(b=>b.onclick=()=>{
  $$('[data-vote]').forEach(x=>x.style.outline='');
  b.style.outline='2px solid var(--brand)';
  $('#helpOut').style.display = b.dataset.vote==='n' ? 'block' : 'none';
});
