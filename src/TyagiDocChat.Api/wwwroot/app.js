const sessionId = localStorage.getItem('tyagi-session') || (() => {
  const id = Math.random().toString(36).slice(2) + Date.now().toString(36);
  localStorage.setItem('tyagi-session', id); return id;
})();
const $ = id => document.getElementById(id);
const esc = s => s.replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));

async function refresh() {
  const [stats, docs, health] = await Promise.all([
    fetch('/api/stats').then(r => r.json()),
    fetch('/api/documents').then(r => r.json()),
    fetch('/api/health').then(r => r.json())
  ]);
  $('stats').innerHTML = [['Documents', stats.documents], ['Chunks', stats.chunks], ['Chats', stats.chats]]
    .map(([k, v]) => `<div class="stat"><b>${v}</b><span>${k}</span></div>`).join('');
  $('provider').textContent = 'Answer provider: ' + health.provider;
  $('docs').innerHTML = docs.map(d =>
    `<li><div>${esc(d.title)}<small>${esc(d.source)} · ${d.chunks} chunks</small></div>
     <button class="del" data-id="${d.id}" title="Delete">✕</button></li>`).join('')
    || '<li>No documents yet.</li>';
  document.querySelectorAll('.del').forEach(b => b.onclick = async () => {
    await fetch('/api/documents/' + b.dataset.id, { method: 'DELETE' }); refresh();
  });
}

function addMsg(text, cls, citations) {
  const div = document.createElement('div');
  div.className = 'msg ' + cls;
  div.textContent = text;
  if (citations && citations.length) {
    const box = document.createElement('div'); box.className = 'cites';
    box.innerHTML = '<b>Sources</b>' + citations.map((c, i) =>
      `<div>[${i + 1}] <b>${esc(c.documentTitle)}</b> · chunk ${c.chunkIndex} · score ${c.score}<br>${esc(c.snippet)}</div>`).join('');
    div.appendChild(box);
  }
  $('messages').appendChild(div);
  div.scrollIntoView({ behavior: 'smooth' });
}

async function ask(question) {
  if (!question.trim()) return;
  addMsg(question, 'user');
  const res = await fetch('/api/chat', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ question, sessionId })
  });
  const data = await res.json();
  if (!res.ok) { addMsg(data.error || 'Something went wrong.', 'bot'); return; }
  addMsg(data.answer, 'bot', data.citations);
  refresh();
}

$('askForm').onsubmit = e => { e.preventDefault(); const q = $('question').value; $('question').value = ''; ask(q); };
document.querySelectorAll('.suggestions button').forEach(b => b.onclick = () => ask(b.textContent));

$('file').onchange = async e => {
  const file = e.target.files[0]; if (!file) return;
  const form = new FormData(); form.append('file', file);
  const res = await fetch('/api/documents', { method: 'POST', body: form });
  const data = await res.json();
  addMsg(res.ok ? `Indexed "${data.title}" into ${data.chunks} chunks. Ask me about it!`
                : (data.error || 'Upload failed.'), 'bot');
  e.target.value = ''; refresh();
};

$('pasteBtn').onclick = async () => {
  const res = await fetch('/api/documents/text', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ title: $('pasteTitle').value, content: $('pasteBody').value })
  });
  const data = await res.json();
  addMsg(res.ok ? `Indexed "${data.title}" into ${data.chunks} chunks.` : (data.error || 'Failed.'), 'bot');
  refresh();
};

(async () => {
  await refresh();
  const history = await fetch('/api/chat/history?sessionId=' + sessionId).then(r => r.json());
  if (history.length) history.forEach(m => { addMsg(m.question, 'user'); addMsg(m.answer, 'bot', m.citations); });
  else addMsg('Namaste! I answer questions from the documents on the left, with citations. Try a suggestion below or upload your own file.', 'bot');
})();
