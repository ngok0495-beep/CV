import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const fixture = JSON.parse(readFileSync(process.env.PHASE11_RESTART_STATE, 'utf8'));
const base = process.env.BASE_URL ?? 'http://gateway:8080';
const login = await fetch(base + '/auth/login', { method: 'POST', headers: { 'content-type': 'application/json' },
  body: JSON.stringify({ email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD }) });
assert.equal(login.status, 200);
const { token } = await login.json();
const negotiation = await fetch(base + '/hubs/tracking/negotiate?negotiateVersion=1', {
  method: 'POST', headers: { authorization: `Bearer ${token}` },
});
assert.equal(negotiation.status, 200);
const { connectionToken } = await negotiation.json();
const ws = new WebSocket(`${base.replace(/^http/, 'ws')}/hubs/tracking?id=${encodeURIComponent(connectionToken)}&access_token=${encodeURIComponent(token)}`);
const samples = [];
try {
  await new Promise((resolve, reject) => {
    const timeout = setTimeout(() => reject(new Error('Timed out waiting for SignalR updates')), 30000);
    ws.addEventListener('error', reject);
    ws.addEventListener('open', () => ws.send('{"protocol":"json","version":1}\x1e'));
    ws.addEventListener('message', event => {
      for (const frame of String(event.data).split('\x1e').filter(Boolean)) {
        const message = JSON.parse(frame);
        if (message.type === undefined)
          ws.send(JSON.stringify({ type: 1, invocationId: 'join', target: 'JoinTrip', arguments: [fixture.tripId] }) + '\x1e');
        if (message.type === 3 && message.invocationId === 'join' && message.error) reject(new Error(message.error));
        if (message.type === 1 && message.target === 'LocationUpdated') {
          const point = message.arguments[0];
          samples.push({ sequence: point.sequence, at: Date.parse(point.simulatedAt), received: Date.now() });
          if (samples.length === 5) { clearTimeout(timeout); resolve(); }
        }
      }
    });
  });
} finally { ws.close(); }
const lags = samples.map(item => item.received - item.at);
const gaps = samples.slice(1).map((item, index) => item.at - samples[index].at);
assert.ok(samples.every((item, index) => index === 0 || item.sequence === samples[index - 1].sequence + 1));
assert.ok(lags.every(value => value >= 0 && value <= 4000), `SignalR delivery lag: ${lags}`);
assert.ok(gaps.every(value => value >= 2500 && value <= 4000), `Simulation tick gaps: ${gaps}`);
console.log(`Phase 11 SignalR via ${base}: max delivery lag ${Math.max(...lags)} ms; max tick gap ${Math.max(...gaps)} ms`);
