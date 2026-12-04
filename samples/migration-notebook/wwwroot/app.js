const input = document.querySelector('#text');
const status = document.querySelector('#status');
async function load() {
  const response = await fetch('/api/note');
  if (!response.ok) throw new Error('Read failed');
  input.value = (await response.json()).text;
  status.textContent = 'Loaded';
}
document.querySelector('#editor').addEventListener('submit', async event => {
  event.preventDefault();
  try {
    const response = await fetch('/api/note', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text: input.value }) });
    if (!response.ok) throw new Error('Save failed');
    input.value = (await response.json()).text;
    status.textContent = 'Saved';
  } catch (error) { status.textContent = error.message; }
});
load().catch(error => { status.textContent = error.message; });
