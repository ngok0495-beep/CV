import assert from 'node:assert/strict';

const base = process.env.BASE_URL;
const tripId = Number(process.env.TRIP_ID);
assert.ok(base?.startsWith('https://') && tripId > 0, 'HTTPS BASE_URL and TRIP_ID are required');
async function call(path, method = 'GET', body, token) {
  const response = await fetch(base + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}),
  }, body: body ? JSON.stringify(body) : undefined });
  return { status: response.status, data: await response.json().catch(() => null) };
}
const login = await call('/auth/login', 'POST', {
  email: process.env.DRIVER_EMAIL, password: process.env.DRIVER_PASSWORD,
});
assert.equal(login.status, 200, JSON.stringify(login.data));
const token = login.data.token;
let latest = await call(`/api/tracking/trips/${tripId}/latest`, 'GET', undefined, token);
assert.equal(latest.status, 200, JSON.stringify(latest.data));
const wasPaused = latest.data.status === 'PAUSED';
if (wasPaused) {
  const resumed = await call(`/api/tracking/trips/${tripId}/resume`, 'POST', undefined, token);
  assert.ok([200, 202].includes(resumed.status), JSON.stringify(resumed.data));
}
async function collect(count) {
  const negotiation = await call('/hubs/tracking/negotiate?negotiateVersion=1', 'POST', undefined, token);
  assert.equal(negotiation.status, 200, JSON.stringify(negotiation.data));
  const wsUrl = base.replace(/^https:/, 'wss:') + '/hubs/tracking?id='
    + encodeURIComponent(negotiation.data.connectionToken) + '&access_token=' + encodeURIComponent(token);
  const ws = new WebSocket(wsUrl);
  const samples = [];
  try {
    await new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error('Timed out waiting for tunnel SignalR updates')), 30000);
      ws.addEventListener('error', event => { clearTimeout(timer); reject(event.error ?? new Error('WebSocket failed')); });
      ws.addEventListener('open', () => ws.send('{"protocol":"json","version":1}\x1e'));
      ws.addEventListener('message', event => {
        for (const frame of String(event.data).split('\x1e').filter(Boolean)) {
          const message = JSON.parse(frame);
          if (message.type === undefined)
            ws.send(JSON.stringify({ type: 1, invocationId: 'join', target: 'JoinTrip', arguments: [tripId] }) + '\x1e');
          if (message.type === 3 && message.invocationId === 'join' && message.error)
            reject(new Error(message.error));
          if (message.type === 1 && message.target === 'LocationUpdated') {
            const point = message.arguments[0];
            samples.push({ sequence: Number(point.sequence), lag: Date.now() - Date.parse(point.simulatedAt) });
            if (samples.length === count) { clearTimeout(timer); resolve(); }
          }
        }
      });
    });
  } finally { ws.close(); }
  assert.ok(samples.every(s => s.lag >= 0 && s.lag <= 4000), JSON.stringify(samples));
  return samples;
}
try {
  const before = await collect(3);
  const after = await collect(3);
  assert.ok(after[0].sequence > before.at(-1).sequence, 'SignalR reconnect did not advance');
  latest = await call(`/api/tracking/trips/${tripId}/latest`, 'GET', undefined, token);
  assert.equal(latest.status, 200);
  assert.ok(Number(latest.data.sequence) >= after.at(-1).sequence, 'Latest API fell behind the hub');
  const maxLag = Math.max(...before.map(item => item.lag), ...after.map(item => item.lag));
  console.log(`Phase 15 HTTPS WebSocket reconnect passed: sequences ${before.at(-1).sequence} → ${after[0].sequence}, latest ${latest.data.sequence}, max lag ${maxLag} ms.`);
} finally {
  if (wasPaused) await call(`/api/tracking/trips/${tripId}/pause`, 'POST', undefined, token);
}
