import { html, useState, useEffect } from './words.js';
import { Icon } from './icons.js';
import { memo } from './ui.js';

/**
 * A page or a dialog whose code is fetched the first time it's opened, not when the window starts:
 * const Files = page(() => import('./files.js'), 'FilesTab'). It draws again only when what it's given changes.
 */
export function page(get, name) {
  let Ready = null;
  return function Page(props) {
    const [state, set] = useState('');
    const fetchIt = () => {
      let here = true;
      // Only a slow way in (a phone, another computer) gets to see that it's loading.
      const slow = setTimeout(() => here && set('slow'), 250);
      get().then(m => { Ready ??= memo(m[name]); if (here) set('ready'); }, () => here && set('failed')).finally(() => clearTimeout(slow));
      return () => { here = false; clearTimeout(slow); };
    };
    useEffect(() => { if (!Ready) return fetchIt(); }, []);
    if (Ready) return html`<${Ready} ...${props} />`;
    if (state === 'failed') return html`<div class="empty-mini tab-error" role="alert"><b>This page couldn't be shown.</b>
      <div class="sub">HostPilot isn't answering. If it's restarting or updating, give it a few seconds and try again.</div>
      <button class="btn small" onClick=${() => location.reload()}><${Icon} name="restart" size=${13} /> Try again</button></div>`;
    return state === 'slow' && html`<div class="bones" role="status" aria-label="Loading"><i></i><i></i><i></i></div>`;
  };
}
