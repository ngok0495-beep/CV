import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';
import { writeFileSync } from 'node:fs';

const gateway = 'http://gateway:8080';
const suffix = randomBytes(6).toString('hex');
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
async function call(path, method = 'GET', body, token, key) {
  const response = await fetch(gateway + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}),
    ...(key ? { 'Idempotency-Key': key } : {}),
  }, body: body ? JSON.stringify(body) : undefined });
  return { status: response.status, data: await response.json().catch(() => null) };
}
function expect(result, status) { assert.equal(result.status, status, JSON.stringify(result.data)); return result.data; }
async function until(action, predicate, description) {
  for (let i = 0; i < 40; i++) { const result = await action(); if (predicate(result)) return result; await sleep(500); }
  throw new Error(`Timed out: ${description}`);
}
const admin = expect(await call('/auth/login', 'POST', {
  email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
}), 200).token;
const op = Number(expect(await call('/admin/operators', 'POST', { name: `P9 ${suffix}` }, admin), 201).id);
const otherOp = Number(expect(await call('/admin/operators', 'POST', { name: `P9 other ${suffix}` }, admin), 201).id);
const origin = Number(expect(await call('/admin/stations', 'POST', { name: `P9 origin ${suffix}`, city: `P9-O-${suffix}`, address: 'Demo' }, admin), 201).id);
const destination = Number(expect(await call('/admin/stations', 'POST', { name: `P9 destination ${suffix}`, city: `P9-D-${suffix}`, address: 'Demo' }, admin), 201).id);
const route = Number(expect(await call('/admin/routes', 'POST', { origin_station_id: origin, destination_station_id: destination, distance_km: 80, duration_min: 90 }, admin), 201).id);
async function vehicle(label) {
  const id = Number(expect(await call('/admin/vehicles', 'POST', { operator_id: op, plate_number: `P9-${label}-${suffix}`, bus_type: 'Demo', total_seats: 1 }, admin), 201).id);
  expect(await call('/admin/seat-layouts', 'POST', { vehicle_id: id, seat_code: 'A1', floor: 1, row_no: 1, col_no: 1 }, admin), 201);
  return id;
}
const v1 = await vehicle('A'), v2 = await vehicle('B');
const departure = new Date(Date.now() + 3 * 86400000).toISOString();
async function trip(vehicleId) {
  return Number(expect(await call('/admin/trips', 'POST', { route_id: route, bus_id: vehicleId, departure_time: departure, base_price: 100000 }, admin), 201).id);
}
const t1 = await trip(v1), t2 = await trip(v2);
async function driver(label, operatorId) {
  const email = `p9-${label}-${suffix}@example.test`;
  const temporary = `Temp!${randomBytes(20).toString('base64url')}Aa1`;
  const password = `Final!${randomBytes(20).toString('base64url')}Aa1`;
  const account = expect(await call('/admin/accounts', 'POST', { email, temporary_password: temporary, role: 'DRIVER' }, admin), 201);
  const initial = expect(await call('/auth/login', 'POST', { email, password: temporary }), 200);
  expect(await call('/auth/change-password', 'POST', { current_password: temporary, new_password: password }, initial.token), 204);
  const token = expect(await call('/auth/login', 'POST', { email, password }), 200).token;
  await until(() => call('/drivers/me', 'GET', undefined, token), result => result.status === 200, 'driver profile');
  expect(await call(`/admin/drivers/${account.id}/operator`, 'PATCH', { operator_id: operatorId }, admin), 200);
  expect(await call(`/admin/drivers/${account.id}/licenses`, 'POST', {
    license_number: `P9-${label}-${suffix}`, license_class: 'D', expires_on: new Date(Date.now() + 30 * 86400000).toISOString().slice(0, 10),
  }, admin), 201);
  return { id: Number(account.id), token, email, password };
}
const first = await driver('first', op), second = await driver('second', op), outsider = await driver('outsider', otherOp);
const a1 = expect(await call(`/admin/trips/${t1}/assignment`, 'PUT', { driver_id: first.id, vehicle_id: v1 }, admin, randomUUID()), 201);
const a1id = Number(a1.id);
expect(await call(`/driver/trips/${t1}`, 'GET', undefined, outsider.token), 404);
expect(await call(`/driver/trips/${t1}/manifest`, 'GET', undefined, outsider.token), 404);
expect(await call(`/assignments/${a1id}/decline`, 'POST', undefined, outsider.token), 404);
expect(await call(`/assignments/${a1id}/decline`, 'POST', undefined, first.token), 200);
expect(await call(`/assignments/${a1id}/decline`, 'POST', undefined, first.token), 200);
expect(await call(`/driver/trips/${t1}`, 'GET', undefined, first.token), 404);
const a2 = expect(await call(`/admin/trips/${t1}/assignment`, 'PUT', { driver_id: second.id, vehicle_id: v1 }, admin, randomUUID()), 201);
expect(await call(`/assignments/${a2.id}/accept`, 'POST', undefined, second.token), 200);
expect(await call(`/assignments/${a2.id}/accept`, 'POST', undefined, second.token), 200);
expect(await call(`/assignments/${a2.id}/decline`, 'POST', undefined, second.token), 409);
expect(await call(`/driver/trips/${t1}`, 'GET', undefined, second.token), 200);
expect(await call(`/driver/trips/${t1}/manifest`, 'GET', undefined, second.token), 200);
expect(await call(`/admin/drivers/${second.id}/operator`, 'PATCH', { operator_id: otherOp }, admin), 200);
expect(await call(`/driver/trips/${t1}`, 'GET', undefined, second.token), 404);
expect(await call(`/driver/trips/${t1}/manifest`, 'GET', undefined, second.token), 404);
expect(await call(`/admin/drivers/${second.id}/operator`, 'PATCH', { operator_id: op }, admin), 200);
const userEmail = `p9-user-${suffix}@example.test`;
const userPassword = `User!${randomBytes(20).toString('base64url')}Aa1`;
expect(await call('/auth/register', 'POST', { email: userEmail, password: userPassword, full_name: 'Phase 9 User' }), 201);
const userToken = expect(await call('/auth/login', 'POST', { email: userEmail, password: userPassword }), 200).token;
const booking = expect(await call('/bookings', 'POST', {
  trip_id: t1, seats: [{ seat_code: 'A1', passenger_name: 'Phase Nine Passenger', passenger_phone: '0000000000' }],
}, userToken, randomUUID()), 201);
const checkout = expect(await call(`/bookings/${booking.id}/checkout`, 'POST', undefined, userToken), 200);
expect(await call(checkout.checkout_url + '/confirm', 'POST'), 200);
const visible = await until(() => call(`/driver/trips/${t1}/manifest`, 'GET', undefined, second.token),
  result => result.status === 200 && result.data.some(row => row.passenger_name === 'Phase Nine Passenger'), 'manifest projection');
assert.deepEqual(Object.keys(visible.data[0]).sort(), ['passenger_name','seat_code','status']);
expect(await call(`/driver/trips/${t1}/depart`, 'POST', undefined, second.token), 409);
const incidentKey = randomUUID();
const incident = expect(await call(`/driver/trips/${t1}/incidents`, 'POST', { kind: 'DELAY', description: 'Traffic test' }, second.token, incidentKey), 200);
expect(await call(`/driver/trips/${t1}/incidents`, 'POST', { kind: 'DELAY', description: 'Traffic test' }, second.token, incidentKey), 200);
expect(await call(`/driver/trips/${t1}/incidents`, 'POST', { kind: 'OTHER', description: 'Different' }, second.token, incidentKey), 409);
assert.equal(expect(await call(`/admin/trips/${t1}/incidents`, 'GET', undefined, admin), 200).filter(x => String(x.id) === String(incident.id)).length, 1);
expect(await call(`/admin/trips/${t1}/boarding/close`, 'POST', undefined, admin), 409);
const openings = await Promise.all(Array.from({ length: 20 }, () => call(`/admin/trips/${t1}/boarding/open`, 'POST', undefined, admin)));
assert.ok(openings.every(result => result.status === 200), JSON.stringify(openings.map(result => result.status)));
await until(() => call(`/driver/trips/${t1}`, 'GET', undefined, second.token), result => result.status === 200 && result.data.trip.status === 'BOARDING', 'boarding opened projection');
expect(await call(`/driver/trips/${t1}/depart`, 'POST', undefined, second.token), 409);
const closings = await Promise.all(Array.from({ length: 20 }, () => call(`/admin/trips/${t1}/boarding/close`, 'POST', undefined, admin)));
assert.ok(closings.every(result => result.status === 200), JSON.stringify(closings.map(result => result.status)));
await until(() => call(`/driver/trips/${t1}/depart`, 'POST', undefined, second.token), result => result.status === 200, 'closed boarding barrier');
expect(await call(`/driver/trips/${t1}/depart`, 'POST', undefined, second.token), 200);
expect(await call(`/driver/trips/${t1}/complete`, 'POST', undefined, second.token), 200);
expect(await call(`/driver/trips/${t1}/complete`, 'POST', undefined, second.token), 200);
await until(() => call(`/admin/trips/${t1}/assignment`, 'GET', undefined, admin), result => result.status === 404, 'Dispatch completion inbox');
const faultAssignment = expect(await call(`/admin/trips/${t2}/assignment`, 'PUT', { driver_id: second.id, vehicle_id: v2 }, admin, randomUUID()), 201);
expect(await call(`/driver/trips/${t1}`, 'GET', undefined, second.token), 404);
assert.equal((await call('/internal/events', 'POST')).status, 404);
if (process.env.PHASE9_FAULT_STATE) writeFileSync(process.env.PHASE9_FAULT_STATE,
  JSON.stringify({ email: second.email, password: second.password, tripId: t2, assignmentId: Number(faultAssignment.id) }), { mode: 0o600 });
console.log('Phase 9 assignment, replacement, isolation, manifest, incident, boarding barrier, transitions, completion and reservation release passed');
