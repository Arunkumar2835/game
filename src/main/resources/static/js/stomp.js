// Minimal STOMP 1.2 over raw WebSocket (server endpoint is plain /ws, no SockJS).
const HB_MS = 10000;

const esc = v => String(v).replace(/\\/g, '\\\\').replace(/\r/g, '\\r').replace(/\n/g, '\\n').replace(/:/g, '\\c');
const unesc = v => v.replace(/\\(.)/g, (_, c) => (c === 'r' ? '\r' : c === 'n' ? '\n' : c === 'c' ? ':' : c));

export class StompClient {
  constructor(url, connectHeaders) {
    this.url = url;
    this.connectHeaders = connectHeaders;
    this.subs = new Map();
    this.nextId = 0;
    this.connected = false;
    this.closedByUser = false;
    this.retry = 0;
    this.onConnect = () => {};
    this.onStatus = () => {};
    this.onError = () => {};
  }

  open() {
    this.closedByUser = false;
    this.onStatus('connecting');
    const ws = new WebSocket(this.url);
    this.ws = ws;
    let buf = '';
    ws.onopen = () => {
      this.lastRx = Date.now();
      const h = { 'accept-version': '1.2', host: location.hostname || 'localhost', 'heart-beat': `${HB_MS},${HB_MS}`, ...this.connectHeaders };
      this.send('CONNECT', h, '', false);
    };
    ws.onmessage = e => {
      this.lastRx = Date.now();
      buf += typeof e.data === 'string' ? e.data : new TextDecoder().decode(e.data);
      let i;
      while ((i = buf.indexOf('\0')) >= 0) {
        const raw = buf.slice(0, i);
        buf = buf.slice(i + 1);
        this.frame(raw.replace(/^[\r\n]+/, ''));
      }
      if (/^[\r\n]+$/.test(buf)) buf = '';
    };
    ws.onclose = () => this.dropped();
    ws.onerror = () => {};
  }

  frame(raw) {
    if (!raw) return;
    const sep = raw.search(/\r?\n\r?\n/);
    const head = sep < 0 ? raw : raw.slice(0, sep);
    const body = sep < 0 ? '' : raw.slice(sep).replace(/^\r?\n\r?\n/, '');
    const lines = head.split(/\r?\n/);
    const command = lines.shift();
    const headers = {};
    for (const l of lines) {
      const k = l.indexOf(':');
      if (k < 0) continue;
      const name = command === 'CONNECTED' ? l.slice(0, k) : unesc(l.slice(0, k));
      if (!(name in headers)) headers[name] = command === 'CONNECTED' ? l.slice(k + 1) : unesc(l.slice(k + 1));
    }
    if (command === 'CONNECTED') {
      this.connected = true;
      this.retry = 0;
      const [sx, sy] = (headers['heart-beat'] || '0,0').split(',').map(Number);
      clearInterval(this.hb);
      if (sy > 0) this.hb = setInterval(() => this.ws.readyState === 1 && this.ws.send('\n'), Math.max(HB_MS, sy));
      const timeout = sx > 0 ? Math.max(HB_MS, sx) * 2.5 : 0;
      clearInterval(this.watch);
      if (timeout) this.watch = setInterval(() => Date.now() - this.lastRx > timeout && this.ws.close(), 2000);
      for (const [id, s] of this.subs) this.send('SUBSCRIBE', { id, destination: s.dest, ack: 'auto' });
      this.onStatus('connected');
      this.onConnect();
    } else if (command === 'MESSAGE') {
      const s = this.subs.get(headers.subscription);
      if (!s) return;
      let data = body;
      try { data = JSON.parse(body); } catch { /* non-JSON body */ }
      s.cb(data, headers);
    } else if (command === 'ERROR') {
      this.onError(headers.message || body || 'STOMP error');
    }
  }

  dropped() {
    const was = this.connected;
    this.connected = false;
    clearInterval(this.hb);
    clearInterval(this.watch);
    if (this.closedByUser) { this.onStatus('closed'); return; }
    this.onStatus('reconnecting', was);
    const delay = Math.min(15000, 500 * 2 ** this.retry++);
    clearTimeout(this.reTimer);
    this.reTimer = setTimeout(() => this.open(), delay);
  }

  close() {
    this.closedByUser = true;
    clearTimeout(this.reTimer);
    if (this.connected) this.send('DISCONNECT', {});
    this.ws?.close();
  }

  subscribe(dest, cb) {
    for (const [id, s] of this.subs) if (s.dest === dest) return id;
    const id = 'sub-' + this.nextId++;
    this.subs.set(id, { dest, cb });
    if (this.connected) this.send('SUBSCRIBE', { id, destination: dest, ack: 'auto' });
    return id;
  }

  unsubscribe(id) {
    if (!this.subs.delete(id)) return;
    if (this.connected) this.send('UNSUBSCRIBE', { id });
  }

  publish(dest, obj) {
    if (!this.connected) return false;
    this.send('SEND', { destination: dest, 'content-type': 'application/json' }, JSON.stringify(obj));
    return true;
  }

  send(command, headers, body = '', escape = true) {
    if (!this.ws || this.ws.readyState !== 1) return;
    let f = command + '\n';
    for (const [k, v] of Object.entries(headers)) f += (escape ? esc(k) : k) + ':' + (escape ? esc(v) : v) + '\n';
    if (body) f += 'content-length:' + new TextEncoder().encode(body).length + '\n';
    this.ws.send(f + '\n' + body + '\0');
  }
}
