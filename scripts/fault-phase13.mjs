import assert from 'node:assert/strict';

const base = 'http://gateway:8080';
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
const mode = process.env.MODE;
const correlation = process.env.CORRELATION_ID;
const login = await fetch(base + '/auth/login', { method: 'POST', headers: { 'content-type': 'application/json' },
  body: JSON.stringify({ email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD }) });
assert.equal(login.status, 200);
const token = (await login.json()).token;
const headers = { authorization: `Bearer ${token}` };
const from = encodeURIComponent(new Date(Date.now() - 86400000).toISOString());
const to = encodeURIComponent(new Date(Date.now() + 86400000).toISOString());
if (mode === 'audit-outage') {
  const response = await fetch(base + `/admin/reports/trips?from=${from}&to=${to}`, {
    headers: { ...headers, 'x-correlation-id': correlation } });
  assert.equal(response.status, 200);
  assert.ok(Array.isArray((await response.json()).trips));
  console.log('Business report remained available with Audit stopped');
} else if (mode === 'audit-recover') {
  let row;
  for (let attempt = 0; attempt < 80; attempt++) {
    const response = await fetch(base + `/admin/audit/events?from=${from}&to=${to}&correlation_id=${correlation}`, { headers });
    if (response.status === 502 || response.status === 503) { await sleep(500); continue; }
    assert.equal(response.status, 200);
    const data = await response.json();
    if (data.items.length === 1) { row = data.items[0]; break; }
    await sleep(500);
  }
  assert.ok(row, 'Queued audit event must arrive after recovery');
  assert.equal(row.actor_role, 'ADMIN');
  assert.equal(row.correlation_id, correlation);
  console.log('Audit replayed the queued event after restart');
} else if (mode === 'redis-outage') {
  const response = await fetch(base + `/admin/reports/trips?from=${from}&to=${to}`, { headers });
  assert.equal(response.status, 200);
  assert.ok(Array.isArray((await response.json()).trips));
  console.log('Reporting trip projection remained available with Redis stopped');
} else throw new Error(`Unknown MODE ${mode}`);
