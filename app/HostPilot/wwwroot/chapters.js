// How a day of the story is named and cut up. The server only sends what happened.

const GOALS = { 'Free the End': 'The dragon falls', 'The End?': 'Into the End', 'We Need to Go Deeper': 'Into the Nether', 'Diamonds!': 'Diamonds!', 'Withering Heights': 'The Wither wakes',
  'Eye Spy': 'The stronghold is found', 'A Terrible Fortress': 'The fortress', 'Hero of the Village': 'The village is safe' };

/** What a chapter is called. */
export function titleOf({ title, a, b }) {
  switch (title) {
    case 'goal': return GOALS[b] ?? b;
    case 'start': return 'The first day';
    case 'new': return `${a} arrives`;
    case 'rivals': return `${a} against ${b}`;
    case 'again': return `${a}, again and again`;
    case 'rough': return 'A day full of deaths';
    case 'crashes': return 'The server has a bad day';
    case 'long': return 'One long day';
    case 'alone': return `${a}, all alone`;
    default: return 'A quiet day';
  }
}

/** Beats that belong together, as paragraphs: a new one after a quiet while, and around the big moments. */
export function paragraphs(beats) {
  const out = [];
  let last = null;
  for (const b of beats) {
    const gap = last && new Date(b.t) - new Date(last.t) > 45 * 60000;
    if (!last || gap || b.k === 'goal' && last.k !== 'goal' || b.k === 'end' || out.at(-1).length >= 5) out.push([]);
    out.at(-1).push(b);
    last = b;
  }
  return out;
}
