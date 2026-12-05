import assert from 'node:assert/strict';
import { randomBytes } from 'node:crypto';

const gateway = 'http://gateway:8080';
const driver = 'http://driver-api:3000';
const key = process.env.INTERNAL_API_KEY;
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
async function call(path, method = 'GET', body, token, base = gateway, internal = false) {
  const response = await fetch(base + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}),
    ...(internal ? { 'x-api-key': key } : {}),
  }, body: body ? JSON.stringify(body) : undefined });
  return { status: response.status, data: await response.json().catch(() => null) };
}
function expect(result, code) { assert.equal(result.status, code, JSON.stringify(result.data)); return result.data; }
async function provision(role, admin, suffix) {
  const email = `phase7-${role.toLowerCase()}-${suffix}@example.test`;
  const temporary = `Tmp!${randomBytes(20).toString('base64url')}Aa1`;
  const password = `Final!${randomBytes(20).toString('base64url')}Aa1`;
  const account = expect(await call('/admin/accounts', 'POST', { email, temporary_password: temporary, role }, admin), 201);
  const initial = expect(await call('/auth/login', 'POST', { email, password: temporary }), 200);
  expect(await call('/auth/change-password', 'POST', { current_password: temporary, new_password: password }, initial.token), 204);
  const token = expect(await call('/auth/login', 'POST', { email, password }), 200).token;
  const path = role === 'DRIVER' ? '/drivers/me' : '/employees/me';
  let profile;
  for (let n = 0; n < 30; n++) {
    profile = await call(path, 'GET', undefined, token);
    if (profile.status === 200) break;
    await sleep(500);
  }
  expect(profile, 200);
  assert.equal(String(profile.data.id), String(account.id));
  assert.equal(profile.data.operator_id, null);
  return { account, token, path };
}

assert.ok(key && process.env.ADMIN_SEED_EMAIL && process.env.ADMIN_SEED_PASSWORD);
const admin = expect(await call('/auth/login', 'POST', {
  email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
}), 200).token;
const suffix = randomBytes(6).toString('hex');
const operator = expect(await call('/admin/operators', 'POST', { name: `Phase7 ${suffix}` }, admin), 201);
const otherOperator = expect(await call('/admin/operators', 'POST', { name: `Phase7 other ${suffix}` }, admin), 201);
const op = Number(operator.id), otherOp = Number(otherOperator.id);
const d = await provision('DRIVER', admin, suffix);
const e = await provision('EMPLOYEE', admin, suffix);
const e2 = await provision('EMPLOYEE', admin, `${suffix}-other`);
expect(await call('/drivers/me', 'GET', undefined, e.token), 403);
expect(await call('/employees/me', 'GET', undefined, d.token), 403);
expect(await call('/admin/drivers', 'GET', undefined, d.token), 403);
expect(await call(`/admin/drivers/${d.account.id}/operator`, 'PATCH', { operator_id: op }, admin), 200);
expect(await call(`/admin/employees/${e.account.id}/operator`, 'PATCH', { operator_id: op }, admin), 200);
expect(await call(`/admin/employees/${e2.account.id}/operator`, 'PATCH', { operator_id: otherOp }, admin), 200);
const date = new Date();
const yesterday = new Date(date.getTime() - 86400000).toISOString().slice(0, 10);
const tomorrow = new Date(date.getTime() + 86400000).toISOString().slice(0, 10);
const eligible = async () => expect(await call(`/internal/drivers/${d.account.id}/eligibility?on=${date.toISOString().slice(0, 10)}`, 'GET', undefined, undefined, driver, true), 200);
assert.equal((await eligible()).eligible, false);
expect(await call(`/admin/drivers/${d.account.id}/licenses`, 'POST', { license_number: `P7-OLD-${suffix}`, license_class: 'D', expires_on: yesterday }, admin), 201);
assert.equal((await eligible()).eligible, false);
expect(await call(`/admin/drivers/${d.account.id}/licenses`, 'POST', { license_number: `P7-NEW-${suffix}`, license_class: 'D', expires_on: tomorrow }, admin), 201);
assert.equal((await eligible()).eligible, true);
const start = new Date(date.getTime() + 2 * 86400000).toISOString();
const end = new Date(date.getTime() + 2 * 86400000 + 3600000).toISOString();
expect(await call(`/admin/employees/${e.account.id}/shifts`, 'POST', { operator_id: otherOp, starts_at: start, ends_at: end }, admin), 409);
const shift = expect(await call(`/admin/employees/${e.account.id}/shifts`, 'POST', { operator_id: op, starts_at: start, ends_at: end }, admin), 201);
expect(await call(`/admin/employees/${e.account.id}/shifts`, 'POST', { operator_id: op, starts_at: start, ends_at: end }, admin), 409);
expect(await call(`/employees/me/shifts/${shift.id}`, 'GET', undefined, e.token), 200);
expect(await call(`/employees/me/shifts/${shift.id}`, 'GET', undefined, e2.token), 404);
expect(await call(`/admin/accounts/${d.account.id}/status`, 'PATCH', { is_active: false }, admin), 200);
expect(await call('/drivers/me', 'GET', undefined, d.token), 401);
for (let n = 0; n < 30; n++) { if (!(await eligible()).eligible) break; await sleep(500); }
assert.equal((await eligible()).eligible, false);
console.log('Phase 7 provisioning, operator scope, license expiry, shift overlap, tenant and disabled account checks passed');
