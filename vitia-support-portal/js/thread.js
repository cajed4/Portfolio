/* Renders a ticket's message thread. Shared by My Tickets (customer view)
   and the Staff console (internal view).
   Message kind: 'c' = customer, 's' = support reply, 'note' = internal-only. */
function thread(t, staff) {
  return `<div class="thread">` + t.msgs.filter(m=>staff||m[3]!=='note').map(m=>{
    const mineSide = staff ? m[3]==='s' : m[3]==='c';
    const kind = m[3]==='note' ? 'note' : (mineSide ? 'me' : '');
    return `<div class="msg ${kind}"><div class="who">${m[3]==='note'?'Internal note · ':''}${m[0]} · ${m[1]}</div>${m[2]}</div>`;
  }).join('') + `</div>`;
}
