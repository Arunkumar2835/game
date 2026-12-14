// Mirror of com.rummy.engine.MeldValidator for client-side preview only; server stays authoritative.
const RANKS = 'A23456789TJQK';
const SUITS = 'SHDC';
const RANK_NAMES = ['ACE', 'TWO', 'THREE', 'FOUR', 'FIVE', 'SIX', 'SEVEN', 'EIGHT', 'NINE', 'TEN', 'JACK', 'QUEEN', 'KING'];

export const HAND_SIZE = 13;
export const MAX_POINTS = 80;

export function parseCard(code) {
  if (!code || code.length < 3) throw new Error('bad card ' + code);
  if (code.startsWith('PJ')) return { code, rank: 0, suit: -1, printed: true };
  const r = RANKS.indexOf(code[0]), s = SUITS.indexOf(code[1]);
  if (r < 0 || s < 0) throw new Error('bad card ' + code);
  return { code, rank: r + 1, suit: s, printed: false };
}

export const isJoker = (c, wild) => c.printed || c.rank === wild;
export const penalty = (c, wild) => (isJoker(c, wild) ? 0 : c.rank === 1 || c.rank >= 10 ? 10 : c.rank);

// Rank enum name ("ACE") or compact code; "PJ*" indicator => Aces wild.
export function wildRankOf(name, code) {
  const i = name ? RANK_NAMES.indexOf(name) : -1;
  if (i >= 0) return i + 1;
  if (!code) return 0;
  const c = parseCard(code);
  return c.printed ? 1 : c.rank;
}

function fitsRun(values, jokers) {
  if (new Set(values).size !== values.length) return false;
  const min = Math.min(...values), max = Math.max(...values);
  if (min < 1 || max > 14) return false;
  if (max - min + 1 - values.length > jokers) return false;
  return values.length + jokers <= 14;
}

// Ace -> 14 so Q-K-A runs; K-A-2 fits neither mapping.
const aceHigh = v => v.map(x => (x === 1 ? 14 : x));

function isPure(g) {
  if (g.length < 3 || g.some(c => c.printed)) return false;
  if (new Set(g.map(c => c.suit)).size !== 1) return false;
  const v = g.map(c => c.rank);
  return fitsRun(v, 0) || fitsRun(aceHigh(v), 0);
}

function isImpure(g, wild) {
  if (g.length < 3) return false;
  const real = g.filter(c => !isJoker(c, wild));
  const jokers = g.length - real.length;
  // All-joker groups are a SET, not a sequence.
  if (jokers === 0 || real.length === 0) return false;
  if (new Set(real.map(c => c.suit)).size !== 1) return false;
  const v = real.map(c => c.rank);
  return fitsRun(v, jokers) || fitsRun(aceHigh(v), jokers);
}

function isSet(g, wild) {
  if (g.length < 3 || g.length > 4) return false;
  const real = g.filter(c => !isJoker(c, wild));
  if (new Set(real.map(c => c.rank)).size > 1) return false;
  return new Set(real.map(c => c.suit)).size === real.length;
}

export function classify(g, wild) {
  if (!g || g.length < 3) return 'INVALID';
  if (isPure(g)) return 'PURE_SEQUENCE';
  if (isImpure(g, wild)) return 'IMPURE_SEQUENCE';
  if (isSet(g, wild)) return 'SET';
  return 'INVALID';
}

export function evaluate(groups, wild) {
  const parsed = groups.map(g => g.map(parseCard));
  const types = parsed.map(g => classify(g, wild));
  const pure = types.filter(t => t === 'PURE_SEQUENCE').length;
  const seqs = types.filter(t => t === 'PURE_SEQUENCE' || t === 'IMPURE_SEQUENCE').length;
  const cardCount = parsed.reduce((n, g) => n + g.length, 0);
  let total = 0;
  const out = parsed.map((g, i) => {
    const t = types[i];
    const counts = pure === 0 ? true : seqs < 2 ? t !== 'PURE_SEQUENCE' : t === 'INVALID';
    const pts = counts ? g.reduce((n, c) => n + penalty(c, wild), 0) : 0;
    total += pts;
    return { cards: groups[i], type: t, points: pts };
  });
  const points = Math.min(total, MAX_POINTS);
  const unique = new Set(groups.flat()).size === cardCount;
  const valid = pure >= 1 && seqs >= 2 && points === 0 && types.every(t => t !== 'INVALID')
    && cardCount === HAND_SIZE && unique;
  return { valid, points, pureCount: pure, sequenceCount: seqs, cardCount, groups: out };
}

export function sortBySuit(codes, wild, maxGroups) {
  const all = codes.map(parseCard);
  const jokers = all.filter(c => isJoker(c, wild));
  const rest = all.filter(c => !isJoker(c, wild));
  const groups = [];
  for (let s = 0; s < 4; s++) {
    const g = rest.filter(c => c.suit === s).sort((a, b) => a.rank - b.rank).map(c => c.code);
    if (g.length) groups.push(g);
  }
  if (jokers.length) groups.push(jokers.map(c => c.code));
  while (groups.length > maxGroups) groups[groups.length - 2].push(...groups.pop());
  return groups;
}

export function label(c) {
  if (c.printed) return { rank: 'JKR', suit: '★' };
  const r = c.rank === 1 ? 'A' : c.rank === 10 ? '10' : c.rank === 11 ? 'J' : c.rank === 12 ? 'Q' : c.rank === 13 ? 'K' : String(c.rank);
  return { rank: r, suit: '♠♥♦♣'[c.suit] };
}
