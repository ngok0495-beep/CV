import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';

const base = 'http://gateway:8080';
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
async function call(path, method = 'GET', body, token, extra = {}) {
  const response = await fetch(base + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}), ...extra,
  }, body: body ? JSON.stringify(body) : undefined });
  return { status: response.status, body: await response.json().catch(() => null) };
}
const login = await call('/auth/login', 'POST',
  { email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD });
assert.equal(login.status, 200);
const token = login.body.token;
async function audit(correlation, role) {
  for (let attempt = 0; attempt < 60; attempt++) {
    const response = await call(`/admin/audit/events?correlation_id=${correlation}&role=${role}&actor_id=0`, 'GET', undefined, token);
    assert.equal(response.status, 200);
    if (response.body.items.length) return response.body.items;
    await sleep(500);
  }
  assert.fail(`Audit event ${correlation} did not arrive`);
}
if (process.env.MODE === 'anonymous') {
  const correlation = randomUUID();
  const email = `unknown-${randomUUID()}@example.test`;
  const response = await call('/auth/login', 'POST', { email, password: 'Wrong!Password123' }, undefined,
    { 'x-correlation-id': correlation });
  assert.equal(response.status, 401);
  const rows = await audit(correlation, 'ANONYMOUS');
  assert.equal(rows.length, 1);
  const row = rows[0];
  assert.equal(row.source, 'auth');
  assert.equal(Number(row.actor_id), 0);
  assert.equal(row.action, 'POST');
  assert.equal(row.resource, '/auth/login');
  assert.equal(row.status_code, 401);
  assert.ok(!JSON.stringify(row).includes(email) && !JSON.stringify(row).includes('Wrong!Password123'));
  console.log('Anonymous failed login reached central Audit without credentials or email.');
} else if (process.env.MODE === 'worker') {
  const rows = await audit(process.env.EVENT_ID, 'SYSTEM');
  assert.equal(rows.length, 1);
  const row = rows[0];
  assert.equal(row.source, 'ticket');
  assert.equal(Number(row.actor_id), 0);
  assert.equal(row.action, 'CONSUME');
  assert.equal(row.resource, '/broker/booking.confirmed');
  assert.equal(row.status_code, 200);
  assert.equal(Number(row.target_id), Number(process.env.BOOKING_ID));
  console.log('Broker worker commit reached central Audit with source event correlation.');
} else throw new Error('MODE must be anonymous or worker');
