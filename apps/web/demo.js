// The mini SnapDo at the top of the page. It runs in the browser only: nothing is stored or sent.
{
  const $ = id => document.getElementById(id);
  const messages = $('messages'), popup = $('popup'), text = $('text'), tasks = $('tasks'), capture = $('capture');
  let picked = $('preset').textContent;

  const selectionInChat = () => {
    const s = getSelection();
    if (!s.rangeCount || s.isCollapsed || !messages.contains(s.getRangeAt(0).commonAncestorContainer)) return '';
    return s.toString().replace(/\s+/g, ' ').trim();
  };

  document.addEventListener('selectionchange', () => {
    const t = selectionInChat();
    if (t) { picked = t; messages.classList.add('picked'); }
  });

  // A plain click or tap picks the whole message, so the demo works without dragging.
  messages.addEventListener('click', e => {
    const body = e.target.closest('p')?.querySelector('span');
    if (body && !selectionInChat()) getSelection().selectAllChildren(body);
  });

  const open = () => {
    text.value = picked.slice(0, text.maxLength);
    popup.hidden = false;
    $('hint').textContent = 'Edit it if you like, then press Enter to save.';
    text.focus({ preventScroll: true });
  };
  const close = hint => {
    popup.hidden = true;
    $('hint').textContent = hint;
    capture.focus({ preventScroll: true });
  };
  const count = () => { $('count').textContent = tasks.querySelectorAll('input:not(:checked)').length + ' open'; };

  capture.addEventListener('mousedown', e => e.preventDefault()); // keep the selection visible
  capture.addEventListener('click', open);

  document.addEventListener('keydown', e => {
    if (e.ctrlKey && e.altKey && !e.shiftKey && e.code === 'KeyT') { e.preventDefault(); open(); }
  });

  popup.addEventListener('keydown', e => {
    if (e.key === 'Escape') close('Try it: select any text in the chat, then press the keys.');
    if (e.key === 'Enter' && !e.shiftKey && !e.isComposing && e.target === text) { e.preventDefault(); popup.requestSubmit(); }
  });

  popup.addEventListener('submit', e => {
    e.preventDefault();
    const value = text.value.trim();
    if (!value) return text.focus();
    const li = document.createElement('li'), label = document.createElement('label'), box = document.createElement('input');
    const body = document.createElement('span'), from = document.createElement('small');
    li.className = 'new';
    box.type = 'checkbox';
    from.textContent = 'Team chat · #office-move';
    body.append(value, from);
    label.append(box, body);
    li.append(label);
    tasks.prepend(li);
    while (tasks.children.length > 4) tasks.lastElementChild.remove();
    count();
    close('Saved. Select something else and try again.');
  });

  tasks.addEventListener('change', count);
}
