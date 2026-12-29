import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const seedPath = fileURLToPath(new URL('./.demo-credentials.json', import.meta.url));
const outputPath = fileURLToPath(new URL('./.role-demo-credentials.json', import.meta.url));
assert.ok(existsSync(seedPath), 'Run the existing local demo setup before seeding role accounts');
const seed = JSON.parse(readFileSync(seedPath, 'utf8'));
assert.ok(seed.admin_email && seed.admin_password, 'Synthetic Admin credentials are missing');
const password = () => `${randomBytes(18).toString('base64url')}Aa1!`;
const state = existsSync(outputPath) ? JSON.parse(readFileSync(outputPath, 'utf8')) : {
  ADMIN: { email: seed.admin_email, password: seed.admin_password },
  USER: { email: 'demo.customer.busbooking@example.test', password: password() },
  DRIVER: { email: 'demo.driver.busbooking@example.test', password: password(), temporary_password: password() },
  EMPLOYEE: { email: 'demo.employee.busbooking@example.test', password: password(), temporary_password: password() },
};
function save() { writeFileSync(outputPath, JSON.stringify(state, null, 2) + '\n', { mode: 0o600 }); }
save();

async function call(path, method = 'GET', body, token, key) {
  const response = await fetch(`http://127.0.0.1:8080${path}`, {
    method,
    headers: { ...(body ? { 'content-type': 'application/json' } : {}),
      ...(token ? { authorization: `Bearer ${token}` } : {}),
      ...(key ? { 'Idempotency-Key': key } : {}) },
    body: body ? JSON.stringify(body) : undefined,
    signal: AbortSignal.timeout(15000),
  });
  return { status: response.status, data: await response.json().catch(() => null) };
}
function expect(result, status) {
  assert.equal(result.status, status, JSON.stringify(result.data));
  return result.data;
}
async function login(entry) {
  const result = await call('/auth/login', 'POST', { email: entry.email, password: entry.password });
  return result.status === 200 ? result.data.token : null;
}
async function waitForProfile(path, token) {
  for (let attempt = 0; attempt < 30; attempt++) {
    const result = await call(path, 'GET', undefined, token);
    if (result.status === 200) return result.data;
    await new Promise(resolve => setTimeout(resolve, 500));
  }
  throw new Error(`${path} profile did not become available`);
}
async function provisionStaff(role, admin) {
  const entry = state[role];
  let token = await login(entry);
  if (!token) {
    let temporary = await call('/auth/login', 'POST', { email: entry.email, password: entry.temporary_password });
    if (temporary.status !== 200) {
      expect(await call('/admin/accounts', 'POST', {
        email: entry.email, temporary_password: entry.temporary_password, role,
      }, admin), 201);
      temporary = await call('/auth/login', 'POST', { email: entry.email, password: entry.temporary_password });
    }
    const temporaryToken = expect(temporary, 200).token;
    expect(await call('/auth/change-password', 'POST', {
      current_password: entry.temporary_password, new_password: entry.password,
    }, temporaryToken), 204);
    token = await login(entry);
  }
  assert.ok(token, `${role} login failed`);
  const me = expect(await call('/auth/me', 'GET', undefined, token), 200);
  assert.equal(me.role, role);
  assert.equal(me.must_change_password, false);
  await waitForProfile(role === 'DRIVER' ? '/drivers/me' : '/employees/me', token);
  delete entry.temporary_password;
  entry.id = Number(me.id);
  save();
  return token;
}

const admin = await login(state.ADMIN);
assert.ok(admin, 'Synthetic Admin login failed');
assert.equal(expect(await call('/auth/me', 'GET', undefined, admin), 200).role, 'ADMIN');
let user = await login(state.USER);
if (!user) {
  const registered = await call('/auth/register', 'POST', {
    email: state.USER.email, password: state.USER.password, full_name: 'Khách demo', phone: '0900000000',
  });
  assert.ok([201, 202].includes(registered.status), JSON.stringify(registered.data));
  user = await login(state.USER);
}
assert.ok(user, 'Synthetic User login failed');
assert.equal(expect(await call('/auth/me', 'GET', undefined, user), 200).role, 'USER');
const driver = await provisionStaff('DRIVER', admin);
const employee = await provisionStaff('EMPLOYEE', admin);

let operator;
for (let offset = 0; !operator; offset += 100) {
  const page = expect(await call(`/operators?limit=100&offset=${offset}`, 'GET', undefined, admin), 200);
  operator = page.find(item => item.name === 'BusBooking Synthetic Express');
  if (page.length < 100) break;
}
assert.ok(operator, 'Synthetic route operator is missing');

if (!state.DRIVER.trip_id) {
  expect(await call(`/admin/drivers/${state.DRIVER.id}/operator`, 'PATCH', {
    operator_id: Number(operator.id),
  }, admin), 200);
  const expires = new Date(Date.now() + 730 * 86400000).toISOString().slice(0, 10);
  const license = await call(`/admin/drivers/${state.DRIVER.id}/licenses`, 'POST', {
    license_number: `BB-DEMO-${state.DRIVER.id}`, license_class: 'D', expires_on: expires,
  }, admin);
  assert.ok([201, 409].includes(license.status), JSON.stringify(license.data));

  const trips = expect(await call('/admin/trips?limit=200', 'GET', undefined, admin), 200);
  for (const trip of trips.filter(item => new Date(item.departure_time).getTime() > Date.now() + 3 * 3600000)) {
    const assigned = await call(`/admin/trips/${trip.id}/assignment`, 'GET', undefined, admin);
    if (assigned.status !== 404) continue;
    const result = await call(`/admin/trips/${trip.id}/assignment`, 'PUT', {
      driver_id: state.DRIVER.id, vehicle_id: Number(trip.bus_id),
    }, admin, randomUUID());
    if (result.status !== 201) continue;
    state.DRIVER.trip_id = Number(trip.id);
    save();
    expect(await call(`/assignments/${result.data.id}/accept`, 'POST', undefined, driver), 200);
    break;
  }
  assert.ok(state.DRIVER.trip_id, 'No suitable trip could be assigned to the demo Driver');
}
const assignments = expect(await call('/drivers/me/assignments', 'GET', undefined, driver), 200);
assert.ok(assignments.some(item => Number(item.trip_id) === state.DRIVER.trip_id), 'Demo Driver assignment is missing');
for (const assignment of assignments) {
  if (assignment.status === 'ASSIGNED') expect(await call(`/assignments/${assignment.id}/accept`, 'POST', undefined, driver), 200);
}

// One synthetic driver covers a varied, non-overlapping sample across many dates.
const allTrips = [];
for (let offset = 0; offset < 6000; offset += 200) {
  const page = expect(await call(`/admin/trips?limit=200&offset=${offset}`, 'GET', undefined, admin), 200);
  allTrips.push(...page);
  if (page.length < 200) break;
}
const byDay = new Map();
for (const trip of allTrips) {
  if (trip.status !== 'SCHEDULED' || Number(trip.operator_id) !== Number(operator.id)
      || new Date(trip.departure_time).getTime() <= Date.now() + 3 * 3600000) continue;
  const day = trip.departure_time.slice(0, 10);
  if (!byDay.has(day)) byDay.set(day, []);
  byDay.get(day).push(trip);
}
let acceptedDemoTrips = 0;
for (const [day, dayTrips] of byDay) {
  if (acceptedDemoTrips >= 60) break;
  const candidate = dayTrips[acceptedDemoTrips % dayTrips.length];
  if (candidate.assignment_status === 'ACCEPTED' || candidate.assignment_status === 'ASSIGNED') continue;
  const result = await call(`/admin/trips/${candidate.id}/assignment`, 'PUT', {
    driver_id: state.DRIVER.id, vehicle_id: Number(candidate.bus_id),
  }, admin, randomUUID());
  if (result.status !== 201) continue;
  expect(await call(`/assignments/${result.data.id}/accept`, 'POST', undefined, driver), 200);
  acceptedDemoTrips++;
}

if (!state.EMPLOYEE.shift_id) {
  expect(await call(`/admin/employees/${state.EMPLOYEE.id}/operator`, 'PATCH', {
    operator_id: Number(operator.id),
  }, admin), 200);
  const now = Date.now();
  const shift = expect(await call(`/admin/employees/${state.EMPLOYEE.id}/shifts`, 'POST', {
    operator_id: Number(operator.id), starts_at: new Date(now - 5 * 60000).toISOString(),
    ends_at: new Date(now + 8 * 3600000).toISOString(),
  }, admin), 201);
  state.EMPLOYEE.shift_id = Number(shift.id);
  save();
}
const shifts = expect(await call('/employees/me/shifts', 'GET', undefined, employee), 200);
assert.ok(shifts.some(item => Number(item.id) === state.EMPLOYEE.shift_id), 'Demo Employee shift is missing');

console.log(`Demo role accounts are ready. Credentials: ${outputPath}`);
console.log(`Roles: ADMIN, USER, DRIVER (trip #${state.DRIVER.trip_id}), EMPLOYEE (shift #${state.EMPLOYEE.shift_id}).`);
