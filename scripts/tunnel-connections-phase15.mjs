import assert from 'node:assert/strict';

const base = process.env.BASE_URL;
const tripId = Number(process.env.TRIP_ID);
assert.ok(base?.startsWith('https://') && tripId > 0);
async function login(email, password) {
  const response = await fetch(base + '/auth/login', { method: 'POST',
    headers: { 'content-type': 'application/json' }, body: JSON.stringify({ email, password }) });
  assert.equal(response.status, 200);
  return (await response.json()).token;
}
const admin = await login(process.env.ADMIN_SEED_EMAIL, process.env.ADMIN_SEED_PASSWORD);
const driver = await login(process.env.DRIVER_EMAIL, process.env.DRIVER_PASSWORD);
async function driverAction(action) {
  const response = await fetch(`${base}/api/tracking/trips/${tripId}/${action}`, {
    method: 'POST', headers: { authorization: `Bearer ${driver}` },
  });
  assert.ok([200, 202].includes(response.status), `${action}: ${response.status}`);
}
const state = await fetch(`${base}/api/tracking/trips/${tripId}/latest`,
  { headers: { authorization: `Bearer ${driver}` } });
assert.equal(state.status, 200);
const wasPaused = (await state.json()).status === 'PAUSED';
async function connect() {
  const response = await fetch(base + '/hubs/tracking/negotiate?negotiateVersion=1', {
    method: 'POST', headers: { authorization: `Bearer ${admin}` },
  });
  assert.equal(response.status, 200);
  const { connectionToken } = await response.json();
  const ws = new WebSocket(base.replace(/^https:/, 'wss:') + '/hubs/tracking?id='
    + encodeURIComponent(connectionToken) + '&access_token=' + encodeURIComponent(admin));
  let nextResolve, nextReject;
  const next = new Promise((resolve, reject) => { nextResolve = resolve; nextReject = reject; });
  const joined = new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error('SignalR join timed out')), 20000);
    ws.addEventListener('error', () => { clearTimeout(timer); reject(new Error('WebSocket failed')); nextReject(new Error('WebSocket failed')); });
    ws.addEventListener('open', () => ws.send('{"protocol":"json","version":1}\x1e'));
    ws.addEventListener('message', event => {
      for (const frame of String(event.data).split('\x1e').filter(Boolean)) {
        const message = JSON.parse(frame);
        if (message.type === undefined)
          ws.send(JSON.stringify({ type: 1, invocationId: 'join', target: 'JoinTrip', arguments: [tripId] }) + '\x1e');
        if (message.type === 3 && message.invocationId === 'join') {
          clearTimeout(timer);
          if (message.error) reject(new Error(message.error)); else resolve();
        }
        if (message.type === 1 && message.target === 'LocationUpdated') {
          const point = message.arguments[0];
          nextResolve({ sequence: Number(point.sequence), lag: Date.now() - Date.parse(point.simulatedAt) });
        }
      }
    });
  });
  await joined;
  return { ws, next };
}
const clients = [];
try {
  clients.push(...await Promise.all(Array.from({ length: 20 }, () => connect())));
  if (wasPaused) await driverAction('resume');
  let timeoutId;
  const timer = new Promise((_, reject) => {
    timeoutId = setTimeout(() => reject(new Error('20 connections did not receive a tick')), 15000);
  });
  const samples = await Promise.race([Promise.all(clients.map(client => client.next)), timer]);
  clearTimeout(timeoutId);
  assert.equal(samples.length, 20);
  assert.ok(samples.every(item => item.lag >= 0 && item.lag <= 4000), JSON.stringify(samples));
  console.log(`Phase 15 tunnel broadcast passed: 20/20 WebSockets, max lag ${Math.max(...samples.map(item => item.lag))} ms.`);
} finally {
  for (const client of clients) client.ws.close();
  if (wasPaused) await driverAction('pause');
}
