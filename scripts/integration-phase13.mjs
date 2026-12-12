import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';

const base = process.env.BASE_URL ?? 'http://gateway:8080';
const suffix = randomBytes(5).toString('hex');
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
async function call(path, method = 'GET', body, token, correlation) {
  const response = await fetch(base + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}),
    ...(correlation ? { 'x-correlation-id': correlation } : {}),
  }, body: body ? JSON.stringify(body) : undefined });
  return { status: response.status, correlation: response.headers.get('x-correlation-id'),
    data: await response.json().catch(() => null) };
}
function expect(result, status) { assert.equal(result.status, status, JSON.stringify(result.data)); return result.data; }
async function until(action, good, label) {
  for (let attempt = 0; attempt < 50; attempt++) {
    const result = await action();
    if (good(result)) return result;
    await sleep(300);
  }
  throw new Error(`Timed out: ${label}`);
}
const admin = expect(await call('/auth/login', 'POST', {
  email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
}), 200).token;
expect(await call('/admin/audit/events'), 401);
const from = new Date(Date.now() - 86400000).toISOString();
const to = new Date(Date.now() + 86400000).toISOString();
const query = `from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`;
const adminCorrelation = randomUUID();
const adminResult = await call(`/admin/reports/revenue?${query}`, 'GET', undefined, admin, adminCorrelation);
expect(adminResult, 200);
assert.equal(adminResult.correlation, adminCorrelation);
const userEmail = `p13-user-${suffix}@example.test`;
const userPassword = `User!${randomBytes(20).toString('base64url')}Aa1`;
expect(await call('/auth/register', 'POST', { email: userEmail, password: userPassword, full_name: 'Phase 13 Test User' }), 201);
const user = expect(await call('/auth/login', 'POST', { email: userEmail, password: userPassword }), 200).token;
const userCorrelation = randomUUID();
expect(await call('/tickets/me', 'GET', undefined, user, userCorrelation), 200);
expect(await call(`/admin/audit/events?${query}`, 'GET', undefined, user), 403);
const forbiddenCorrelation = randomUUID();
expect(await call(`/admin/reports/revenue?${query}`, 'GET', undefined, user, forbiddenCorrelation), 403);
const driverEmail = `p13-driver-${suffix}@example.test`;
const employeeEmail = `p13-employee-${suffix}@example.test`;
async function staff(email, role, profile) {
  const temporary = `Temp!${randomBytes(20).toString('base64url')}Aa1`;
  const password = `Final!${randomBytes(20).toString('base64url')}Aa1`;
  const account = expect(await call('/admin/accounts', 'POST', { email, temporary_password: temporary, role }, admin), 201);
  const first = expect(await call('/auth/login', 'POST', { email, password: temporary }), 200).token;
  expect(await call('/auth/change-password', 'POST', { current_password: temporary, new_password: password }, first), 204);
  const token = expect(await call('/auth/login', 'POST', { email, password }), 200).token;
  await until(() => call(profile, 'GET', undefined, token), value => value.status === 200, `${role} profile`);
  const correlation = randomUUID();
  expect(await call(profile, 'GET', undefined, token, correlation), 200);
  expect(await call(`/admin/audit/events?${query}`, 'GET', undefined, token), 403);
  return { token, correlation, id: account.id };
}
const driver = await staff(driverEmail, 'DRIVER', '/drivers/me');
const employee = await staff(employeeEmail, 'EMPLOYEE', '/employees/me');
const operator = expect(await call('/admin/operators', 'POST', { name: `P13 ${suffix}` }, admin), 201);
expect(await call(`/admin/drivers/${driver.id}/operator`, 'PATCH', { operator_id: operator.id }, admin), 200);
const expected = [
  [adminCorrelation, 'ADMIN', 'reporting', '/admin/reports/revenue'],
  [userCorrelation, 'USER', 'ticket', '/tickets/me'],
  [driver.correlation, 'DRIVER', 'driver', '/drivers/me'],
  [employee.correlation, 'EMPLOYEE', 'employee', '/employees/me'],
  [forbiddenCorrelation, 'USER', 'reporting', '/admin/reports/revenue'],
];
let firstAudit;
for (const [correlation, role, source, resource] of expected) {
  const result = await until(() => call(`/admin/audit/events?${query}&correlation_id=${correlation}`, 'GET', undefined, admin),
    value => value.status === 200 && value.data.items.length === 1, `${role} audit event`);
  const row = result.data.items[0];
  if (correlation === adminCorrelation) firstAudit = row;
  assert.equal(row.actor_role, role);
  assert.equal(row.source, source);
  assert.equal(row.resource, resource);
  assert.equal(row.correlation_id, correlation);
  assert.equal(row.status_code, correlation === forbiddenCorrelation ? 403 : 200);
  assert.ok(!JSON.stringify(row).includes(userEmail), 'Audit must not contain email');
  assert.ok(!JSON.stringify(row).includes(driverEmail) && !JSON.stringify(row).includes(employeeEmail));
}
const targetResult = await until(() => call(`/admin/audit/events?${query}&target_id=${driver.id}&source=driver`, 'GET', undefined, admin),
  value => value.status === 200 && value.data.items.length > 0, 'target filter');
assert.ok(targetResult.data.items.every(row => Number(row.target_id) === Number(driver.id)));
const actorResult = expect(await call(`/admin/audit/events?${query}&actor_id=${firstAudit.actor_id}&correlation_id=${adminCorrelation}`, 'GET', undefined, admin), 200);
assert.equal(actorResult.items.length, 1);
const pageOne = expect(await call(`/admin/audit/events?${query}&limit=1`, 'GET', undefined, admin), 200);
assert.equal(pageOne.items.length, 1);
assert.ok(pageOne.next_cursor);
const pageTwo = expect(await call(`/admin/audit/events?${query}&limit=1&before=${encodeURIComponent(pageOne.next_cursor.before)}&before_id=${pageOne.next_cursor.before_id}`, 'GET', undefined, admin), 200);
assert.equal(pageTwo.items.length, 1);
assert.notEqual(pageTwo.items[0].id, pageOne.items[0].id);
if (process.env.SKIP_INTERNAL_AUDIT_DUPLICATE !== '1') {
  const duplicate = await fetch('http://audit-api:3000/internal/events', { method: 'POST',
    headers: { 'content-type': 'application/json', 'x-api-key': process.env.INTERNAL_API_KEY },
    body: JSON.stringify({ id: firstAudit.id, source: firstAudit.source, type: 'audit.activity',
      aggregateId: Number(firstAudit.actor_id), occurredAt: firstAudit.occurred_at, payload: {} }) });
  assert.equal(duplicate.status, 200);
  const afterDuplicate = expect(await call(`/admin/audit/events?${query}&correlation_id=${adminCorrelation}`, 'GET', undefined, admin), 200);
  assert.equal(afterDuplicate.items.length, 1, 'Duplicate event must not create another audit row');
}
const invalid = await call('/admin/audit/events?actor_id=-1', 'GET', undefined, admin);
expect(invalid, 400);
const denied = await until(() => call(`/admin/audit/events?${query}&role=USER&source=audit`, 'GET', undefined, admin),
  value => value.status === 200, 'audit filter');
assert.ok(Array.isArray(denied.data.items));
console.log('Phase 13 audit passed: four roles, correlation filter, access control and safe fields');
