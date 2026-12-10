import assert from 'node:assert/strict';
import { randomBytes } from 'node:crypto';

const base = process.env.BASE_URL ?? 'http://gateway:8080';
const suffix = randomBytes(5).toString('hex');
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
async function call(path, method = 'GET', body, token) {
  const response = await fetch(base + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}),
  }, body: body ? JSON.stringify(body) : undefined });
  return { status: response.status, data: await response.json().catch(() => null) };
}
function expect(result, status) { assert.equal(result.status, status, JSON.stringify(result.data)); return result.data; }
const admin = expect(await call('/auth/login', 'POST', {
  email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
}), 200).token;
const from = new Date(Date.now() - 30 * 86400000).toISOString();
const to = new Date(Date.now() + 86400000).toISOString();
const query = `from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`;
const revenuePath = `/admin/reports/revenue?${query}`;
expect(await call(revenuePath), 401);
expect(await call(`/admin/reports/trips?${query}`, 'GET', undefined, admin), 200);
const userEmail = `p12-user-${suffix}@example.test`;
const userPassword = `User!${randomBytes(20).toString('base64url')}Aa1`;
expect(await call('/auth/register', 'POST', { email: userEmail, password: userPassword, full_name: 'Phase 12 Test User' }), 201);
const user = expect(await call('/auth/login', 'POST', { email: userEmail, password: userPassword }), 200).token;
expect(await call(revenuePath, 'GET', undefined, user), 403);
expect(await call(`/admin/reports/rebuild`, 'POST', undefined, user), 403);
expect(await call(`/employee/reports/shifts/1`, 'GET', undefined, user), 403);
expect(await call(`/drivers/me/statistics?${query}`, 'GET', undefined, user), 403);
let reconciliation;
for (let attempt = 0; attempt < 80; attempt++) {
  const result = await call(`/admin/reports/reconciliation?${query}`, 'GET', undefined, admin);
  if (result.status === 200 && result.data.matches) { reconciliation = result.data; break; }
  await sleep(1000);
}
assert.ok(reconciliation, 'Payment and Reporting must reconcile after replay');
const before = expect(await call(revenuePath, 'GET', undefined, admin), 200);
assert.equal(Number(before.unmatched_payment_count), 0);
const rebuilt = expect(await call('/admin/reports/rebuild', 'POST', undefined, admin), 200);
assert.ok(Number(rebuilt.replayed_events) > 0);
const after = expect(await call(revenuePath, 'GET', undefined, admin), 200);
assert.deepEqual(after.currencies, before.currencies, 'Rebuild must preserve revenue');
expect(await call(`/admin/reports/reconciliation?${query}`, 'GET', undefined, admin), 200);
const operator = Number(expect(await call('/admin/operators', 'POST', { name: `Phase 12 ${suffix}` }, admin), 201).id);
const email = `p12-staff-${suffix}@example.test`;
const temporary = `Temp!${randomBytes(20).toString('base64url')}Aa1`;
const password = `Final!${randomBytes(20).toString('base64url')}Aa1`;
const account = expect(await call('/admin/accounts', 'POST', { email, temporary_password: temporary, role: 'EMPLOYEE' }, admin), 201);
const first = expect(await call('/auth/login', 'POST', { email, password: temporary }), 200);
expect(await call('/auth/change-password', 'POST', { current_password: temporary, new_password: password }, first.token), 204);
const employee = expect(await call('/auth/login', 'POST', { email, password }), 200).token;
for (let attempt = 0; attempt < 40; attempt++) {
  if ((await call('/employees/me', 'GET', undefined, employee)).status === 200) break;
  await sleep(500);
}
expect(await call(`/admin/employees/${account.id}/operator`, 'PATCH', { operator_id: operator }, admin), 200);
const shift = expect(await call(`/admin/employees/${account.id}/shifts`, 'POST', {
  operator_id: operator, starts_at: new Date(Date.now() - 300000).toISOString(),
  ends_at: new Date(Date.now() + 3600000).toISOString(),
}, admin), 201);
expect(await call(`/shifts/${shift.id}/clock-in`, 'POST', undefined, employee), 200);
let report;
for (let attempt = 0; attempt < 40; attempt++) {
  const result = await call(`/employee/reports/shifts/${shift.id}`, 'GET', undefined, employee);
  if (result.status === 200) { report = result.data; break; }
  await sleep(500);
}
assert.ok(report, 'Employee shift must appear in Reporting');
assert.equal(Number(report.operator_id), operator);
expect(await call(`/employee/reports/shifts/${shift.id}`, 'GET', undefined, user), 403);
const driverEmail = `p12-driver-${suffix}@example.test`;
const driverTemporary = `Temp!${randomBytes(20).toString('base64url')}Aa1`;
const driverPassword = `Final!${randomBytes(20).toString('base64url')}Aa1`;
const driverAccount = expect(await call('/admin/accounts', 'POST', { email: driverEmail, temporary_password: driverTemporary, role: 'DRIVER' }, admin), 201);
const driverFirst = expect(await call('/auth/login', 'POST', { email: driverEmail, password: driverTemporary }), 200);
expect(await call('/auth/change-password', 'POST', { current_password: driverTemporary, new_password: driverPassword }, driverFirst.token), 204);
const driver = expect(await call('/auth/login', 'POST', { email: driverEmail, password: driverPassword }), 200).token;
for (let attempt = 0; attempt < 40; attempt++) {
  if ((await call('/drivers/me', 'GET', undefined, driver)).status === 200) break;
  await sleep(500);
}
expect(await call(`/admin/drivers/${driverAccount.id}/operator`, 'PATCH', { operator_id: operator }, admin), 200);
const statistics = expect(await call(`/drivers/me/statistics?${query}`, 'GET', undefined, driver), 200);
assert.equal(statistics.assigned_trips, 0);
expect(await call(`/drivers/me/statistics?${query}`, 'GET', undefined, employee), 403);
console.log(`Phase 12 reporting passed: ${rebuilt.replayed_events} events rebuilt; Payment difference ${reconciliation.difference}; shift ${shift.id} scoped`);
