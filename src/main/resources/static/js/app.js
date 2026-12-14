import { StompClient } from './stomp.js';
import { parseCard, isJoker, wildRankOf, evaluate, sortBySuit, label, HAND_SIZE, MAX_POINTS } from './meld.js';

const MAX_GROUPS = 6;
const TURN_MS = 30000;
const FILL_WAIT_MS = 20000;
const FIRST_DROP = 20;
const MIDDLE_DROP = 40;
const CLIENT_DEST = '/app/rummy';
const USER_QUEUE = '/user/queue/rummy';
const TABLE_TOPIC = '/topic/rummy.';
const BOTS = { 901: 'Aarav', 902: 'Diya', 903: 'Kabir', 904: 'Meera', 905: 'Rohan' };
const ERRORS = {
  INSUFFICIENT_COINS: 'Not enough coins for this buy-in. Tap + to add coins.',
  NOT_YOUR_TURN: 'Not your turn',
  JOKER_PICK: 'Jokers cannot be picked from the open pile',
  SAME_CARD: 'You cannot discard the card you just picked from the open pile',
  BAD_GROUPS: 'Groups must cover your 13 cards',
};
// Opponent positions on the oval (x%, y%), clockwise from my left; my seat is the dock.
const SPOTS = {
  L: [7, 50], LB: [9, 72], LT: [11, 25], T: [50, 4], RT: [89, 25], R: [93, 50], RB: [91, 72],
};
const LAYOUT = { 1: ['T'], 2: ['LT', 'RT'], 3: ['L', 'T', 'R'], 4: ['LB', 'LT', 'RT', 'RB'], 5: ['LB', 'LT', 'T', 'RT', 'RB'] };

const $ = id => document.getElementById(id);
const store = {
  get: (k, d = null) => { try { return JSON.parse(localStorage.getItem('rummy.' + k)) ?? d; } catch { return d; } },
  set: (k, v) => (v === null || v === undefined ? localStorage.removeItem('rummy.' + k) : localStorage.setItem('rummy.' + k, JSON.stringify(v))),
};
const rid = () => (crypto.randomUUID ? crypto.randomUUID() : Date.now().toString(36) + Math.random().toString(36).slice(2));
const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)').matches;

const S = {
  userId: store.get('userId'),
  client: null,
  everConnected: false,
  lostAt: 0,
  room: null, roomSub: null, cap: 0, buyIn: 0, mySeat: -1,
  phase: null, seats: [], curSeat: null, curUid: null,
  deadline: null, deadlineTotal: TURN_MS,
  pile: [], deck: null, wild: null, wildRank: 0,
  groups: [], selected: null, hasDrawn: false, out: false, pickedOpen: null,
  points: {}, gotTurn: false, resyncs: 0,
  lastJoin: store.get('lastJoin'), pendingJoin: false,
  betSel: store.get('lastJoin')?.buyIn || 1000,
  dropOpen: false,
  anims: [], landing: null, dealAnim: false,
};

// ------------------------------------------------------------------ server / transport

function apiBase() {
  const s = store.get('server');
  return s ? s.replace(/\/+$/, '') : location.origin;
}

function wsUrl() {
  const u = new URL(apiBase());
  return (u.protocol === 'https:' ? 'wss://' : 'ws://') + u.host + '/ws';
}

function connect() {
  const uid = parseInt($('userId').value, 10);
  if (!(uid > 0)) { toast('Enter a numeric player ID', true); return; }
  if (S.client) S.client.close();
  if (S.userId !== uid) { resetRoom(); S.everConnected = false; }
  S.userId = uid;
  store.set('userId', uid);
  renderBalance();
  renderProfile();
  const c = new StompClient(wsUrl(), { userId: String(uid) });
  S.client = c;
  c.onStatus = (st) => {
    if (c !== S.client) return;
    for (const id of ['conn', 'conn2']) {
      $(id).className = 'conn ' + (st === 'connected' ? 'on' : st === 'closed' ? 'off' : 'wait');
      $(id).title = st;
    }
    $('connectBtn').textContent = st === 'connected' ? 'Reconnect' : 'Connect';
    if (st === 'reconnecting' && !S.lostAt) S.lostAt = Date.now();
    renderLobby();
  };
  c.onError = msg => toast(msg, true);
  c.onConnect = () => {
    if (c !== S.client) return;
    c.subscribe(USER_QUEUE, onPrivate);
    const wasLost = S.lostAt && Date.now() - S.lostAt < 60000;
    S.lostAt = 0;
    // Server only re-attaches a seat on JOIN_TABLE; resend it after a short drop while a round is live.
    if (S.everConnected && wasLost && S.room && S.phase !== 'FINISHED' && S.lastJoin) send({ t: 'JOIN_TABLE', ...S.lastJoin });
    S.everConnected = true;
    renderLobby();
  };
  c.open();
}

function send(action) {
  if (!S.client || !S.client.publish(CLIENT_DEST, action)) { toast('Not connected', true); return false; }
  return true;
}

function join(seats) {
  const buyIn = S.betSel;
  S.lastJoin = { seats, buyIn };
  store.set('lastJoin', S.lastJoin);
  S.pendingJoin = true;
  if (send({ t: 'JOIN_TABLE', seats, buyIn })) $('lobbyInfo').textContent = 'Finding a table…';
}

async function topUp(pack) {
  if (!(S.userId > 0)) { toast('Enter your player ID first', true); return; }
  try {
    const res = await fetch(apiBase() + '/api/dev/coins/add', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ userId: S.userId, bundleId: pack, requestId: rid() }),
    });
    const body = await res.json().catch(() => ({}));
    if (!res.ok) { toast(body.error || `Top-up failed (${res.status})`, true); return; }
    setBalance(body.balance);
    $('store').classList.add('hidden');
    toast(`+${body.credited.toLocaleString()} coins added`);
  } catch (e) {
    toast('Top-up failed: ' + e.message, true);
  }
}

// ------------------------------------------------------------------ event handling

function onPrivate(e) {
  switch (e.t) {
    case 'ROOM_JOINED':
      enterRoom(e.room);
      S.cap = e.cap; S.buyIn = e.buyIn; S.mySeat = e.seat;
      S.phase = e.phase; S.seats = e.seats || [];
      setDeadline(e.deadline, FILL_WAIT_MS);
      S.groups = []; S.selected = null;
      break;
    case 'DEAL_HAND': {
      const fresh = S.room !== e.room || S.phase === 'WAITING' || S.phase === 'FINISHED' || !S.groups.length;
      enterRoom(e.room);
      S.mySeat = e.seat; S.seats = e.seats || []; S.cap = S.seats.length;
      S.wild = e.wild; S.wildRank = wildRankOf(e.wildRank, e.wild);
      S.pile = e.top ? [e.top] : [];
      if (fresh) {
        S.phase = 'DEALT'; S.hasDrawn = false; S.out = false; S.points = {}; S.pickedOpen = null;
        S.groups = []; S.selected = null; S.dealAnim = true;
      } else {
        S.hasDrawn = S.hasDrawn || e.hand.length > HAND_SIZE;
      }
      setHand(e.hand, !fresh);
      // A table that fills on our own join deals before we can subscribe; re-JOIN makes the server resend state.
      S.gotTurn = false;
      clearTimeout(S.resyncTimer);
      S.resyncTimer = setTimeout(resync, 1500);
      break;
    }
    case 'PLAYER_ACTION':
      if (e.uid === S.userId && e.a === 'DRAW_DECK' && e.card && e.room === S.room) {
        addCard(e.card);
        S.anims.push({ kind: 'toHand', code: e.card, from: takeDropRect() || rectOf($('deck')) });
      }
      break;
    case 'ERROR':
      S.pendingJoin = false;
      $('lobbyInfo').textContent = '';
      toast(ERRORS[e.code] || e.msg || e.code, true);
      break;
  }
  render();
}

function onTable(e) {
  if (e.room !== S.room) return;
  switch (e.t) {
    case 'TURN_UPDATE': {
      S.gotTurn = true;
      const newTurn = e.seat !== S.curSeat || e.phase !== S.phase;
      S.phase = e.phase; S.curSeat = e.seat ?? null; S.curUid = e.uid ?? null;
      S.seats = e.seats || S.seats;
      if (e.phase === 'WAITING') S.cap = Math.max(S.cap, S.seats.length);
      if (e.deck !== undefined && e.deck !== null) S.deck = e.deck;
      if (e.top && S.pile[S.pile.length - 1] !== e.top) S.pile = [e.top];
      if (e.wild && !S.wildRank) { S.wild = e.wild; S.wildRank = wildRankOf(null, e.wild); }
      setDeadline(e.deadline, e.phase === 'WAITING' ? FILL_WAIT_MS : TURN_MS);
      const mine = S.seats.find(s => s.uid === S.userId);
      if (mine && mine.st !== 'ACTIVE') S.out = true;
      if (newTurn && e.uid !== S.userId) { S.pickedOpen = null; S.dropOpen && closeModal(); }
      if (newTurn && e.uid === S.userId && e.phase === 'AWAIT_DRAW' && !S.out) navigator.vibrate?.(40);
      break;
    }
    case 'PLAYER_ACTION': {
      const me = e.uid === S.userId;
      const seatNode = me ? $('meSeat') : seatNodeOf(e.uid);
      switch (e.a) {
        case 'DRAW_DECK':
          if (S.deck) S.deck--;
          S.phase = 'AWAIT_DISCARD';
          if (me) S.hasDrawn = true;
          else { S.anims.push({ kind: 'move', code: null, from: rectOf($('deck')), to: () => rectOf(seatNodeOf(e.uid)?.querySelector('.ring')) }); bubble(e.uid, e.auto ? 'Auto draw' : 'Drew'); }
          break;
        case 'DRAW_DISCARD': {
          const from = rectOf($('discard'));
          S.pile.pop();
          S.phase = 'AWAIT_DISCARD';
          if (me) { S.hasDrawn = true; S.pickedOpen = e.card; addCard(e.card); S.anims.push({ kind: 'toHand', code: e.card, from: takeDropRect() || from }); }
          else { S.anims.push({ kind: 'move', code: e.card, from, to: () => rectOf(seatNodeOf(e.uid)?.querySelector('.ring')) }); bubble(e.uid, 'Picked ' + cardText(e.card), isRed(e.card)); }
          break;
        }
        case 'DISCARD':
        case 'DECLARE': {
          const handEl = me ? document.querySelector(`#hand .card[data-code="${e.card}"]`) : null;
          const from = (me && takeDropRect(e.card)) || (handEl ? rectOf(handEl) : rectOf(seatNode?.querySelector('.ring')));
          S.pile.push(e.card);
          S.landing = e.card;
          S.anims.push({ kind: 'toPile', code: e.card, from });
          if (me) { removeCard(e.card); S.pickedOpen = null; }
          if (e.a === 'DECLARE') {
            if (e.pts > 0) { S.points[e.uid] = e.pts; if (me) S.out = true; bubble(e.uid, `Wrong show · ${e.pts}`, true); }
            else bubble(e.uid, 'Declared!');
          } else if (!me && e.auto) bubble(e.uid, 'Timed out');
          break;
        }
        case 'DROP':
          S.points[e.uid] = e.pts;
          if (me) S.out = true;
          bubble(e.uid, (e.auto ? 'Auto-dropped' : 'Dropped') + ` · ${e.pts}`, true);
          break;
      }
      break;
    }
    case 'ROUND_RESULT':
      S.phase = 'FINISHED'; S.curSeat = null; S.curUid = null; S.deadline = null;
      if (e.winner === S.userId && e.payout && store.get('bal.' + S.userId) !== null) setBalance(store.get('bal.' + S.userId) + e.payout);
      store.set('lastRoom', null);
      S.seats = S.seats.map(v => (v.uid === e.winner ? { ...v, st: 'WON' } : v));
      setTimeout(() => showResult(e), 700);
      break;
  }
  render();
}

function resync() {
  if (S.gotTurn || !S.room || S.resyncs >= 2 || !S.lastJoin) return;
  S.resyncs++;
  send({ t: 'JOIN_TABLE', ...S.lastJoin });
}

function enterRoom(room) {
  if (S.room === room) return;
  if (S.roomSub) S.client.unsubscribe(S.roomSub);
  S.room = room;
  S.roomSub = S.client.subscribe(TABLE_TOPIC + room, onTable);
  S.resyncs = 0; S.deck = null; S.curSeat = null; S.curUid = null; S.wildRank = 0; S.wild = null; S.pile = [];
  if (S.pendingJoin && store.get('lastRoom') !== room) {
    const bal = store.get('bal.' + S.userId);
    if (bal !== null && S.lastJoin) setBalance(bal - S.lastJoin.buyIn);
  }
  S.pendingJoin = false;
  store.set('lastRoom', room);
  $('lobbyInfo').textContent = '';
  $('seats').innerHTML = '';
}

function resetRoom() {
  if (S.roomSub && S.client) S.client.unsubscribe(S.roomSub);
  Object.assign(S, {
    room: null, roomSub: null, phase: null, seats: [], curSeat: null, curUid: null, deadline: null,
    groups: [], selected: null, pile: [], deck: null, out: false, points: {}, anims: [], landing: null,
  });
  $('seats').innerHTML = '';
}

function setDeadline(d, total) {
  S.deadlineTotal = total;
  if (!d) { S.deadline = null; return; }
  const rem = d - Date.now();
  // Device clock skew: implausible server deadline -> local full countdown.
  S.deadline = rem > total + 5000 || rem < -5000 ? Date.now() + total : d;
}

// ------------------------------------------------------------------ hand model

const allCards = () => S.groups.flat();

function setHand(cards, keep) {
  if (!keep) {
    S.groups = sortBySuit(cards, S.wildRank, MAX_GROUPS);
    S.selected = null;
    return;
  }
  const set = new Set(cards);
  S.groups = S.groups.map(g => g.filter(c => set.has(c))).filter(g => g.length);
  const have = new Set(allCards());
  const missing = cards.filter(c => !have.has(c));
  if (missing.length) appendGroup(missing);
  if (S.selected && !set.has(S.selected)) S.selected = null;
}

function appendGroup(cards) {
  if (S.groups.length < MAX_GROUPS) S.groups.push(cards);
  else S.groups[S.groups.length - 1].push(...cards);
}

function addCard(code) {
  if (allCards().includes(code)) return;
  appendGroup([code]);
}

function removeCard(code) {
  S.groups = S.groups.map(g => g.filter(c => c !== code)).filter(g => g.length);
  if (S.selected === code) S.selected = null;
}

function moveCard(code, toGroup, slot) {
  const from = S.groups.findIndex(g => g.includes(code));
  if (from < 0) return false;
  const newGroup = toGroup >= S.groups.length;
  if (newGroup && S.groups.length >= MAX_GROUPS && S.groups[from].length > 1) return false;
  S.groups[from].splice(S.groups[from].indexOf(code), 1);
  if (newGroup) S.groups.push([code]);
  else S.groups[toGroup].splice(Math.max(0, Math.min(slot, S.groups[toGroup].length)), 0, code);
  S.groups = S.groups.filter(g => g.length);
  return true;
}

const layoutExcluding = code => S.groups.map(g => g.filter(c => c !== code)).filter(g => g.length);

function preview() {
  const excl = allCards().length > HAND_SIZE && S.selected ? S.selected : null;
  const idx = [];
  const layout = [];
  S.groups.forEach((g, i) => {
    const cards = g.filter(c => c !== excl);
    if (cards.length) { idx[i] = layout.length; layout.push(cards); } else idx[i] = -1;
  });
  const p = evaluate(layout, S.wildRank);
  p.byGroup = S.groups.map((_, i) => (idx[i] >= 0 ? p.groups[idx[i]] : null));
  return p;
}

// ------------------------------------------------------------------ derived state

const inPlay = () => S.phase === 'AWAIT_DRAW' || S.phase === 'AWAIT_DISCARD';
const myTurn = () => inPlay() && S.curUid === S.userId && !S.out;
const topCard = () => S.pile[S.pile.length - 1] || null;
const canDraw = () => myTurn() && S.phase === 'AWAIT_DRAW';
const canPickOpen = () => canDraw() && topCard() && !isJoker(parseCard(topCard()), S.wildRank);
const canDiscard = () => myTurn() && S.phase === 'AWAIT_DISCARD' && S.selected && allCards().length === HAND_SIZE + 1
  && S.selected !== S.pickedOpen;
const isBot = uid => uid in BOTS;
const nameOf = uid => (uid === S.userId ? 'You' : BOTS[uid] || 'Player ' + uid);
const initials = uid => (uid === S.userId ? 'You' : BOTS[uid] ? BOTS[uid][0] : 'P' + String(uid).slice(-2));
const hueOf = uid => (uid * 137) % 360;
const isRed = code => { const c = parseCard(code); return c.suit === 1 || c.suit === 2; };
const cardText = code => { if (!code) return ''; const l = label(parseCard(code)); return l.rank === 'JKR' ? 'Joker' : l.rank + l.suit; };
const rectOf = el => (el ? el.getBoundingClientRect() : null);
function takeDropRect(code) {
  const d = S.dropRect;
  if (!d || Date.now() - d.at > 3000 || (code && d.code !== code)) return null;
  S.dropRect = null;
  return d.rect;
}
const seatNodeOf = uid => document.querySelector(`#seats .seat[data-uid="${uid}"]`);

// ------------------------------------------------------------------ actions

function drawDeck() { if (canDraw()) send({ t: 'DRAW_DECK' }); }

function drawOpen() {
  if (canDiscard()) { discard(); return; }
  if (!canDraw()) return;
  if (!canPickOpen()) { toast(ERRORS.JOKER_PICK, true); return; }
  send({ t: 'DRAW_DISCARD' });
}

function discard() {
  if (S.selected && S.selected === S.pickedOpen) { toast(ERRORS.SAME_CARD, true); return; }
  if (canDiscard()) send({ t: 'DISCARD', card: S.selected, groups: layoutExcluding(S.selected) });
}

function declare() {
  if (!canDiscard() || !preview().valid) return;
  const card = S.selected;
  modal(`<div class="result-head"><div class="trophy">🃏</div><h2>Declare your hand?</h2></div>
    <p style="text-align:center">Finish with <b>${cardText(card)}</b> and show your 13 cards.</p>
    <div class="mini" style="justify-content:center">${layoutExcluding(card).map(g => `<div class="grp">${g.map(c => cardEl(c).outerHTML).join('')}</div>`).join('')}</div>`, [
    ['Cancel', 'ghost', closeModal],
    ['Declare', 'gold', () => { closeModal(); if (canDiscard()) send({ t: 'DECLARE', card, groups: layoutExcluding(card) }); }],
  ]);
}

function openDrop() {
  if (!canDraw()) return;
  const pts = S.hasDrawn ? MIDDLE_DROP : FIRST_DROP;
  S.dropOpen = true;
  modal(`<div class="result-head"><div class="trophy">🏳️</div><h2>Drop this hand?</h2></div>
    <p style="text-align:center">You leave the round with <b>${pts} points</b>. Your buy-in stays in the pot.</p>`, [
    ['Keep playing', 'ghost', closeModal],
    ['Drop', 'danger', () => { closeModal(); if (canDraw()) send({ t: 'DROP' }); }],
  ]);
}

function leave() {
  if (S.room && (inPlay() || S.phase === 'WAITING' || S.phase === 'DEALT')) {
    toast(S.phase === 'WAITING' ? 'Waiting for the table to start' : 'Finish or drop this round first', true);
    return;
  }
  closeModal(); resetRoom(); render();
}

// ------------------------------------------------------------------ rendering

function cardEl(code, extra = '') {
  const el = document.createElement('div');
  if (!code) { el.className = 'card back' + (extra ? ' ' + extra : ''); return el; }
  const c = parseCard(code);
  const l = label(c);
  const joker = isJoker(c, S.wildRank);
  el.className = 'card' + (c.suit === 1 || c.suit === 2 ? ' red' : '') + (joker ? ' joker' : '')
    + (c.printed ? ' printed' : '') + (extra ? ' ' + extra : '');
  el.dataset.code = code;
  if (c.printed) {
    el.innerHTML = '<div class="jk"><small>JOKER</small><b>★</b></div>';
  } else {
    const center = c.rank >= 11 ? `<span class="face">${l.rank}<small>${l.suit}</small></span>` : `<span class="pip">${l.suit}</span>`;
    el.innerHTML = `<span class="idx"><span class="r">${l.rank}</span><span class="s">${l.suit}</span></span>${center}${joker ? '<span class="jtag">J</span>' : ''}`;
  }
  return el;
}

function avatarHtml(uid) {
  return `<div class="avatar${isBot(uid) ? ' bot' : ''}" style="--hue:${hueOf(uid)}">${initials(uid)}</div>`;
}

function render() {
  const inRoom = !!S.room;
  $('lobby').classList.toggle('hidden', inRoom);
  $('table').classList.toggle('hidden', !inRoom);
  if (!inRoom) { renderLobby(); return; }
  renderSeats();
  renderMe();
  renderCenter();
  renderControls();
  if (!drag) renderHand(); else drag.dirty = true;
  renderTimers();
  runAnims();
}

function renderLobby() {
  const connected = !!S.client?.connected;
  document.querySelectorAll('[data-join]').forEach(b => (b.disabled = !connected));
  document.querySelectorAll('[data-buyin]').forEach(b => b.classList.toggle('on', +b.dataset.buyin === S.betSel));
  const info = $('lobbyInfo');
  if (!connected) info.textContent = S.userId ? 'Connecting…' : 'Enter your player ID and tap Connect';
  else if (!S.pendingJoin && store.get('lastRoom')) info.textContent = 'Left a table mid-round? Joining the same table size resumes it.';
  else if (!S.pendingJoin) info.textContent = 'Pick a buy-in and a table';
}

function renderProfile() {
  const a = $('profileAvatar');
  a.textContent = S.userId ? 'P' + String(S.userId).slice(-2) : '?';
  a.style.setProperty('--hue', S.userId ? hueOf(S.userId) : 150);
}

function seatStatus(v) {
  if (!v) return 'Open seat';
  if (v.st === 'DROPPED') return `Dropped${S.points[v.uid] !== undefined ? ' · ' + S.points[v.uid] : ''}`;
  if (v.st === 'WRONG_SHOW') return `Wrong show${S.points[v.uid] !== undefined ? ' · ' + S.points[v.uid] : ''}`;
  if (v.st === 'WON') return 'Winner';
  if (S.phase === 'WAITING') return 'Ready';
  return inPlay() && v.s === S.curSeat ? (S.phase === 'AWAIT_DRAW' ? 'Drawing…' : 'Thinking…') : 'Waiting';
}

function renderSeats() {
  const root = $('seats');
  const cap = Math.max(S.cap, S.seats.length);
  const bySeat = new Map(S.seats.map(v => [v.s, v]));
  const spots = LAYOUT[Math.max(1, Math.min(5, cap - 1))] || [];
  const keep = new Set();
  for (let i = 1; i < cap; i++) {
    const idx = (S.mySeat + i) % cap;
    const v = bySeat.get(idx);
    const key = 'seat-' + idx;
    keep.add(key);
    let el = root.querySelector(`[data-key="${key}"]`);
    const uid = v ? String(v.uid) : '';
    if (!el || el.dataset.uid !== uid) {
      el?.remove();
      el = document.createElement('div');
      el.dataset.key = key;
      el.dataset.uid = uid;
      el.innerHTML = v
        ? `<div class="ring">${avatarHtml(v.uid)}<span class="secs hidden"></span><span class="cnt"><i></i><i></i><i></i><b></b></span><span class="offline-tag hidden">OFFLINE</span></div><div class="plate"><div class="nm">${nameOf(v.uid)}</div><div class="st"></div></div>`
        : '<div class="ring"></div><div class="plate"><div class="nm">Open seat</div><div class="st">waiting…</div></div>';
      root.appendChild(el);
    }
    const [x, y] = SPOTS[spots[i - 1]] || [50, 4];
    el.style.left = x + '%';
    el.style.top = y + '%';
    const turn = !!v && inPlay() && v.s === S.curSeat;
    el.className = 'seat' + (spots[i - 1] === 'T' ? ' top' : '') + (v ? '' : ' empty') + (turn ? ' turn' : '') + (v && v.st !== 'ACTIVE' && v.st !== 'WON' ? ' out' : '') + (v?.st === 'WON' ? ' won' : '');
    if (!v) continue;
    el.querySelector('.st').textContent = seatStatus(v);
    el.querySelector('.cnt').classList.toggle('hidden', !(v.n > 0) || v.st !== 'ACTIVE' || S.phase === 'WAITING');
    el.querySelector('.cnt b').textContent = v.n;
    el.querySelector('.offline-tag').classList.toggle('hidden', v.on);
    el.querySelector('.secs').classList.toggle('hidden', !turn);
  }
  for (const el of [...root.children]) if (!keep.has(el.dataset.key)) el.remove();
  const kind = `${cap}-seat`;
  $('roomInfo').innerHTML = `<b>${kind}</b> · buy-in <b>${Number(S.buyIn || S.lastJoin?.buyIn || 0).toLocaleString()}</b> · #${S.room.slice(0, 6)}`;
}

function renderMe() {
  const host = $('meSeat');
  const mine = S.seats.find(v => v.s === S.mySeat);
  if (!host.dataset.uid || host.dataset.uid !== String(S.userId)) {
    host.dataset.uid = S.userId;
    host.innerHTML = `<div class="ring">${avatarHtml(S.userId)}<span class="secs hidden"></span></div><div class="who">You<small></small></div>`;
  }
  const turn = myTurn();
  host.className = 'me-seat' + (turn ? ' turn' : '') + (S.out ? ' out' : '') + (mine?.st === 'WON' ? ' won' : '');
  host.querySelector('.secs').classList.toggle('hidden', !turn);
  host.querySelector('small').textContent = mine ? `Seat ${mine.s + 1} · ${mine.st === 'ACTIVE' ? (S.phase === 'WAITING' ? 'Ready' : allCards().length + ' cards') : seatStatus(mine)}` : '';
}

function renderCenter() {
  const deck = $('deck');
  deck.classList.toggle('active', canDraw());
  $('deckCount').textContent = S.deck ?? '';
  $('deckCount').classList.toggle('hidden', S.deck === null);
  const open = $('discard');
  open.innerHTML = '';
  const top = topCard();
  const under = S.pile[S.pile.length - 2];
  if (under) open.appendChild(cardEl(under, 'under'));
  if (top) open.appendChild(cardEl(top, S.landing === top ? 'landing' : ''));
  open.classList.toggle('active', !!(canPickOpen() || canDiscard()));
  const finishOn = myTurn() && S.phase === 'AWAIT_DISCARD' && allCards().length === HAND_SIZE + 1;
  $('finishZone').classList.toggle('hidden', !finishOn);
  $('finish').classList.toggle('ready', finishOn && preview().valid);
  const wild = $('wild');
  if (wild.dataset.code !== (S.wild || '')) {
    wild.dataset.code = S.wild || '';
    wild.innerHTML = '';
    if (S.wild) wild.appendChild(cardEl(S.wild));
  }
  $('wildLabel').textContent = S.wild ? (parseCard(S.wild).printed ? 'Aces wild' : label(parseCard(S.wild)).rank + 's wild') : 'Wild';

  const b = $('banner');
  let text = '';
  let mine = false;
  if (S.phase === 'WAITING') text = S.deadline ? '' : 'Waiting for players… a bot joins in about 20s';
  else if (S.phase === 'DEALT') text = 'Dealing…';
  else if (S.phase === 'FINISHED') text = 'Round over';
  else if (S.out) text = 'You are out of this round';
  else if (myTurn()) { mine = true; text = S.phase === 'AWAIT_DRAW' ? 'Your turn · Drag a card into your hand' : 'Drag a card to Open to discard, or to Finish'; }
  else if (S.curUid) text = `${nameOf(S.curUid)}'s turn`;
  b.dataset.base = text;
  if (b.textContent !== text || b.classList.contains('mine') !== mine) {
    b.className = 'banner' + (mine ? ' mine' : '');
    b.textContent = text;
  }
}

function renderControls() {
  const p = preview();
  const cd = canDiscard();
  $('dropBtn').disabled = !canDraw();
  $('discardBtn').disabled = !cd;
  $('declareBtn').disabled = !(cd && p.valid);
  $('declareBtn').classList.toggle('ready', cd && p.valid);
  $('sortBtn').disabled = !allCards().length;
  const sum = $('summary');
  const n = allCards().length;
  sum.classList.toggle('ready', p.valid);
  if (!n) { sum.innerHTML = ''; return; }
  const msg = p.valid ? 'Ready to declare!' : p.pureCount === 0 ? 'Need a pure sequence' : p.sequenceCount < 2 ? 'Need a 2nd sequence' : 'Fix invalid groups';
  sum.innerHTML = p.valid ? `<b>★</b> ${msg}` : `<b>${p.points}</b> pts · ${msg}<div class="bar"><i style="width:${(p.points / MAX_POINTS) * 100}%"></i></div>`;
}

const BADGE = { PURE_SEQUENCE: 'Pure', IMPURE_SEQUENCE: 'Sequence', SET: 'Set', INVALID: 'Invalid' };

function renderHand() {
  const hand = $('hand');
  hand.innerHTML = '';
  const p = preview();
  let i = 0;
  S.groups.forEach((g, gi) => {
    const ge = document.createElement('div');
    ge.className = 'group';
    ge.dataset.group = gi;
    const gp = p.byGroup[gi];
    const t = gp ? gp.type : 'DISCARD';
    const badge = document.createElement('div');
    badge.className = 'badge ' + t;
    badge.textContent = gp ? BADGE[t] + (gp.points > 0 ? ' · ' + gp.points : '') : 'Finish card';
    ge.appendChild(badge);
    for (const code of g) {
      const el = cardEl(code, code === S.selected ? 'sel' : '');
      if (S.dealAnim && !reduceMotion) { el.classList.add('deal-in'); el.style.animationDelay = (i * 45) + 'ms'; }
      i++;
      ge.appendChild(el);
    }
    hand.appendChild(ge);
  });
  S.dealAnim = false;
  if (S.groups.length && S.groups.length < MAX_GROUPS) {
    const ng = document.createElement('div');
    ng.className = 'new-group';
    ng.textContent = '+';
    ng.title = 'Drop here for a new group';
    hand.appendChild(ng);
  }
}

function ringState(el, rem) {
  const ring = el?.querySelector('.ring');
  if (!ring) return;
  const frac = S.deadline ? Math.max(0, Math.min(1, rem / S.deadlineTotal)) : 0;
  ring.style.setProperty('--p', (frac * 100).toFixed(1));
  ring.style.setProperty('--ring', frac > 0.5 ? '#46d17a' : frac > 0.2 ? '#f2c14e' : '#e5484d');
  ring.classList.toggle('low', rem < 8000 && rem > 0);
  const secs = el.querySelector('.secs');
  if (secs) { secs.textContent = S.deadline ? Math.ceil(rem / 1000) : ''; secs.style.setProperty('--ring', ring.style.getPropertyValue('--ring')); }
}

function renderTimers() {
  const now = Date.now();
  const rem = S.deadline ? Math.max(0, S.deadline - now) : 0;
  if (S.phase === 'WAITING' && S.deadline) {
    const t = `Starting in ${Math.ceil(rem / 1000)}s…`;
    if ($('banner').textContent !== t) $('banner').textContent = t;
    return;
  }
  if (!inPlay() || S.curSeat === null) return;
  if (S.curUid === S.userId) ringState($('meSeat'), rem);
  else ringState(seatNodeOf(S.curUid), rem);
}

// ------------------------------------------------------------------ animations

function bubble(uid, text, red = false) {
  setTimeout(() => {
    const host = uid === S.userId ? null : seatNodeOf(uid);
    if (!host) return;
    host.querySelector('.bubble')?.remove();
    const b = document.createElement('div');
    b.className = 'bubble' + (red ? ' red' : '');
    b.textContent = text;
    host.appendChild(b);
    setTimeout(() => b.remove(), 2700);
  }, 0);
}

function fly(code, from, to, done) {
  if (!from || !to || reduceMotion) { done?.(); return; }
  const el = cardEl(code);
  const w = to.width, h = to.height;
  el.style.width = w + 'px';
  el.style.height = h + 'px';
  el.style.left = to.left + 'px';
  el.style.top = to.top + 'px';
  if (!code) el.style.setProperty('--pile-w', w + 'px');
  $('flyLayer').appendChild(el);
  const dx = from.left + from.width / 2 - (to.left + w / 2);
  const dy = from.top + from.height / 2 - (to.top + h / 2);
  const s = from.width / w || 1;
  const anim = el.animate([
    { transform: `translate(${dx}px, ${dy}px) scale(${s}) rotate(-8deg)`, opacity: 0.9 },
    { transform: `translate(${dx * 0.4}px, ${dy * 0.4 - 30}px) scale(${(s + 1) / 2 * 1.08}) rotate(4deg)`, opacity: 1, offset: 0.55 },
    { transform: 'translate(0, 0) scale(1) rotate(0)', opacity: 1 },
  ], { duration: 420, easing: 'cubic-bezier(.2,.8,.2,1)' });
  anim.onfinish = () => { el.remove(); done?.(); };
}

function runAnims() {
  const list = S.anims.splice(0);
  for (const a of list) {
    if (a.kind === 'toHand') {
      const target = document.querySelector(`#hand .card[data-code="${a.code}"]`);
      if (!target) continue;
      target.classList.add('hidden-fly');
      fly(a.code, a.from, rectOf(target), () => target.classList.remove('hidden-fly'));
    } else if (a.kind === 'toPile') {
      const target = document.querySelector('#discard .card:last-child');
      fly(a.code, a.from, rectOf(target), () => {
        if (S.landing === a.code) S.landing = null;
        target?.classList.remove('landing');
      });
    } else if (a.kind === 'move') {
      const to = a.to();
      if (!to) continue;
      const pile = rectOf($('discard'));
      const box = { left: to.left + to.width / 2 - pile.width / 2, top: to.top + to.height / 2 - pile.height / 2, width: pile.width, height: pile.height };
      fly(a.code, a.from, box, null);
    }
  }
}

function confetti() {
  if (reduceMotion) return;
  const colors = ['#f2c14e', '#e5484d', '#46d17a', '#4a78e0', '#fff'];
  for (let i = 0; i < 70; i++) {
    const c = document.createElement('div');
    c.className = 'confetti';
    c.style.left = Math.random() * 100 + 'vw';
    c.style.background = colors[i % colors.length];
    c.style.animationDuration = 1.8 + Math.random() * 1.6 + 's';
    c.style.animationDelay = Math.random() * 0.5 + 's';
    document.body.appendChild(c);
    setTimeout(() => c.remove(), 4200);
  }
}

// ------------------------------------------------------------------ result / modal / toast

function showResult(r) {
  if (S.room !== r.room) return;
  const won = r.winner === S.userId;
  const rows = [...r.scores].sort((a, b) => a.pts - b.pts).map(s => {
    const groups = s.groups ? s.groups.map(g => `<div class="grp">${g.map(c => cardEl(c).outerHTML).join('')}</div>`).join('') : '<span class="hint">Hand hidden</span>';
    const st = s.st === 'WON' ? 'Winner' : s.st === 'DROPPED' ? 'Dropped' : s.st === 'WRONG_SHOW' ? 'Wrong show' : 'Lost';
    return `<div class="score-row${s.uid === r.winner ? ' win' : ''}">${avatarHtml(s.uid)}
      <div class="nm">${nameOf(s.uid)}<small>${st}</small></div>
      <div class="pts">${s.pts}<small>points</small></div>
      <div class="mini">${groups}</div></div>`;
  }).join('');
  const payout = r.payout ? `<div class="pot"><span class="coin-ico"></span>${Number(r.payout).toLocaleString()}</div>` : '';
  modal(`<div class="result-head${won ? ' win' : ''}"><div class="trophy">${won ? '🏆' : '🎴'}</div>
    <h2>${won ? 'You won!' : nameOf(r.winner) + ' won'}</h2>${payout}
    <div class="hint">Wild joker: ${cardText(r.wild)}</div></div>${rows}`, [
    ['Lobby', 'ghost', () => { closeModal(); resetRoom(); render(); }],
    ['Play again', 'gold', () => { closeModal(); resetRoom(); render(); if (S.lastJoin) { S.betSel = S.lastJoin.buyIn; join(S.lastJoin.seats); } }],
  ]);
  if (won) confetti();
}

function modal(html, buttons) {
  const box = $('modalBox');
  box.innerHTML = html + '<div class="modal-actions"></div>';
  const actions = box.querySelector('.modal-actions');
  for (const [text, cls, fn] of buttons) {
    const b = document.createElement('button');
    b.className = 'btn ' + cls;
    b.textContent = text;
    b.onclick = fn;
    actions.appendChild(b);
  }
  $('modal').classList.remove('hidden');
}

function closeModal() {
  S.dropOpen = false;
  $('modal').classList.add('hidden');
}

let toastTimer;
function toast(msg, err = false) {
  const t = $('toast');
  t.textContent = msg;
  t.className = 'toast hidden';
  void t.offsetWidth;
  t.className = 'toast' + (err ? ' err' : '');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.add('hidden'), 2800);
}

function setBalance(b) {
  store.set('bal.' + S.userId, b);
  renderBalance();
}

function renderBalance() {
  const b = S.userId ? store.get('bal.' + S.userId) : null;
  const txt = b === null ? '—' : Number(b).toLocaleString();
  $('balance').textContent = txt;
  $('balance2').textContent = txt;
}

// ------------------------------------------------------------------ drag & drop (pointer events: mouse + touch)
// Sources: hand card (regroup / discard / finish), closed deck and open pile (draw). Tap stays as a fallback.

let drag = null;
const DRAG_PX = 7;

function clearTargets() {
  document.querySelectorAll('.drop-target').forEach(e => e.classList.remove('drop-target'));
}

const canDiscardCard = code => myTurn() && S.phase === 'AWAIT_DISCARD' && allCards().length === HAND_SIZE + 1 && code !== S.pickedOpen;

function dropTargetAt(x, y, src) {
  const el = document.elementFromPoint(x, y);
  if (!el) return null;
  if (src === 'hand') {
    if (el.closest('#finish')) return { kind: 'finish', el: $('finish') };
    if (el.closest('#discard')) return { kind: 'discard', el: $('discard') };
    const ng = el.closest('.new-group');
    if (ng) return { kind: 'group', el: ng, group: S.groups.length };
    const g = el.closest('.group');
    if (g) return { kind: 'group', el: g, group: +g.dataset.group };
    if (el.closest('#hand')) return { kind: 'group', el: null, group: S.groups.length, loose: true };
    return null;
  }
  // Drawing: anywhere in the dock (hand area) accepts the card.
  if (el.closest('.dock')) return { kind: 'draw', el: $('hand') };
  return null;
}

function startPointer(e, src, el, code) {
  if (drag || (e.button !== undefined && e.button > 0)) return;
  e.preventDefault();
  drag = { src, code, el, x0: e.clientX, y0: e.clientY, started: false, id: e.pointerId };
  el.setPointerCapture?.(e.pointerId);
}

function onHandDown(e) {
  const card = e.target.closest('.card');
  if (!card || !$('hand').contains(card)) return;
  startPointer(e, 'hand', card, card.dataset.code);
}

function onDeckDown(e) {
  if (!canDraw()) return;
  startPointer(e, 'deck', $('deck'), null);
}

function onPileDown(e) {
  const top = document.querySelector('#discard .card:last-child');
  if (!top || !canPickOpen()) return;
  startPointer(e, 'open', top, topCard());
}

function beginDrag() {
  drag.started = true;
  const base = drag.src === 'deck' ? $('deck').querySelector('.d1') : drag.el;
  const r = base.getBoundingClientRect();
  drag.ghost = drag.src === 'hand' ? drag.el.cloneNode(true) : cardEl(drag.code);
  drag.ghost.classList.add('ghost');
  drag.ghost.classList.remove('sel', 'deal-in', 'under', 'landing');
  drag.ghost.style.width = r.width + 'px';
  drag.ghost.style.height = r.height + 'px';
  if (drag.src === 'deck') drag.ghost.style.setProperty('--pile-w', r.width + 'px');
  drag.w = r.width; drag.h = r.height;
  document.body.appendChild(drag.ghost);
  if (drag.src === 'hand') {
    drag.el.classList.add('dragging');
    if (canDiscardCard(drag.code)) $('discard').classList.add('can-drop');
    if (canDiscardCard(drag.code)) $('finish').classList.add('can-drop');
  } else {
    if (drag.src === 'open') drag.el.classList.add('dragging');
    $('hand').classList.add('can-drop');
  }
  navigator.vibrate?.(10);
}

function onPointerMove(e) {
  if (!drag || e.pointerId !== drag.id) return;
  if (!drag.started) {
    if (Math.hypot(e.clientX - drag.x0, e.clientY - drag.y0) < DRAG_PX) return;
    beginDrag();
  }
  drag.ghost.style.left = e.clientX - drag.w / 2 + 'px';
  drag.ghost.style.top = e.clientY - drag.h * 0.7 + 'px';
  clearTargets();
  const t = dropTargetAt(e.clientX, e.clientY, drag.src);
  drag.ghost.classList.toggle('over', !!t && t.kind !== 'group');
  if (t?.el) t.el.classList.add('drop-target');
}

function endDrag(d) {
  clearTargets();
  document.querySelectorAll('.can-drop').forEach(x => x.classList.remove('can-drop'));
  d.el.classList?.remove('dragging');
  d.ghost?.remove();
}

function snapBack(d) {
  if (!d.ghost) return;
  const g = rectOf(d.ghost);
  const home = d.src === 'deck' ? rectOf($('deck')) : rectOf(d.el);
  fly(d.src === 'deck' ? null : d.code, g, home, null);
}

function onPointerUp(e) {
  if (!drag || e.pointerId !== drag.id) return;
  const d = drag;
  drag = null;
  const ghostRect = rectOf(d.ghost);
  endDrag(d);
  if (!d.started) {
    if (e.type !== 'pointerup') return;
    if (d.src === 'hand') { S.selected = S.selected === d.code ? null : d.code; render(); }
    else if (d.src === 'deck') drawDeck();
    else drawOpen();
    return;
  }
  const t = e.type === 'pointerup' ? dropTargetAt(e.clientX, e.clientY, d.src) : null;
  if (!t) { snapBack(d); render(); return; }
  switch (t.kind) {
    case 'draw':
      if (canDraw() && (d.src === 'deck' || canPickOpen())) {
        S.dropRect = { at: Date.now(), rect: ghostRect };
        send({ t: d.src === 'deck' ? 'DRAW_DECK' : 'DRAW_DISCARD' });
      } else snapBack(d);
      break;
    case 'discard':
      if (d.code === S.pickedOpen && myTurn()) { toast(ERRORS.SAME_CARD, true); snapBack(d); break; }
      if (!canDiscardCard(d.code)) { toast(myTurn() ? 'Draw a card first' : ERRORS.NOT_YOUR_TURN, true); snapBack(d); break; }
      S.dropRect = { at: Date.now(), rect: ghostRect, code: d.code };
      send({ t: 'DISCARD', card: d.code, groups: layoutExcluding(d.code) });
      break;
    case 'finish':
      if (!canDiscardCard(d.code)) { toast(myTurn() ? 'Draw a card first' : ERRORS.NOT_YOUR_TURN, true); snapBack(d); break; }
      S.selected = d.code;
      if (!preview().valid) {
        const p = preview();
        toast(`Not a valid show yet (${p.points} pts). Arrange your groups first.`, true);
        snapBack(d);
        break;
      }
      declare();
      break;
    case 'group':
      if (t.group >= S.groups.length) {
        if (!t.loose || S.groups.length < MAX_GROUPS) moveCard(d.code, S.groups.length, 0);
      } else {
        let slot = 0;
        for (const c of t.el.querySelectorAll('.card')) {
          if (c.dataset.code === d.code) continue;
          const r = c.getBoundingClientRect();
          if (r.left + r.width / 2 < e.clientX) slot++;
        }
        moveCard(d.code, t.group, slot);
      }
      break;
  }
  render();
}

// ------------------------------------------------------------------ wiring

function init() {
  if (S.userId) $('userId').value = S.userId;
  $('serverUrl').value = store.get('server') || '';
  renderBalance();
  renderProfile();

  $('connectBtn').onclick = connect;
  $('userId').addEventListener('keydown', e => e.key === 'Enter' && connect());
  $('storeBtn').onclick = () => $('store').classList.remove('hidden');
  $('storeClose').onclick = () => $('store').classList.add('hidden');
  $('store').addEventListener('click', e => e.target === $('store') && $('store').classList.add('hidden'));
  document.querySelectorAll('[data-pack]').forEach(b => (b.onclick = () => topUp(b.dataset.pack)));
  document.querySelectorAll('[data-join]').forEach(b => (b.onclick = () => join(+b.dataset.join)));
  document.querySelectorAll('[data-buyin]').forEach(b => (b.onclick = () => { S.betSel = +b.dataset.buyin; renderLobby(); }));
  $('serverSave').onclick = () => { store.set('server', $('serverUrl').value.trim() || null); toast('Server saved'); if (S.userId) connect(); };
  $('leaveBtn').onclick = leave;
  // Taps on the deck / open pile are handled in onPointerUp; plain clicks only cover discard-by-tap.
  $('discard').onclick = () => { if (!drag && canDiscard()) discard(); };
  $('finish').onclick = () => { if (canDiscard()) { if (preview().valid) declare(); else toast(`Not a valid show yet (${preview().points} pts)`, true); } };
  $('sortBtn').onclick = () => { S.groups = sortBySuit(allCards(), S.wildRank, MAX_GROUPS); render(); };
  $('dropBtn').onclick = openDrop;
  $('discardBtn').onclick = discard;
  $('declareBtn').onclick = declare;

  $('hand').addEventListener('pointerdown', onHandDown);
  $('deck').addEventListener('pointerdown', onDeckDown);
  $('discard').addEventListener('pointerdown', onPileDown);
  document.addEventListener('pointermove', onPointerMove);
  document.addEventListener('pointerup', onPointerUp);
  document.addEventListener('pointercancel', onPointerUp);
  document.addEventListener('contextmenu', e => e.target.closest('.card, .deck') && e.preventDefault());

  setInterval(renderTimers, 200);
  render();
  if (S.userId) connect();
}

init();
