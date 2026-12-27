/** The way in for the owner's other computers: a link that works once, swapped for a key this browser keeps. */
const say = document.getElementById('say'), ask = document.getElementById('ask'), code = document.getElementById('code');

const show = text => {
  say.textContent = text;
  ask.hidden = false;
  code.focus();
};

async function signIn(text) {
  // The whole link pasted, or just what comes after its #.
  const value = text.trim().split('#').pop();
  if (!value) return show('Paste the link first.');
  try {
    const r = await fetch('/owner/in', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-HostPilot': '1' }, body: JSON.stringify({ code: value }) });
    if (r.ok) return location.replace('/');
    show((await r.json().catch(() => null))?.error || "That didn't work. Try again.");
  } catch { show("HostPilot didn't answer. Is that PC still on, and are you both on the same network?"); }
}

ask.addEventListener('submit', e => { e.preventDefault(); signIn(code.value); });

const given = location.hash.slice(1);
if (given) {
  history.replaceState(null, '', location.pathname); // the code is about to be used up, and has no business in the history
  signIn(given);
} else show('This computer needs a link to get in.');
