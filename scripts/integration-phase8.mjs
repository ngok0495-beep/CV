import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';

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
const admin = expect(await call('/auth/login', 'POST', {
  email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
}), 200).token;
const operator = expect(await call('/admin/operators', 'POST', { name: `Dispatch ${suffix}` }, admin), 201);
const otherOperator = expect(await call('/admin/operators', 'POST', { name: `Other dispatch ${suffix}` }, admin), 201);
const op = Number(operator.id);
const origin = expect(await call('/admin/stations', 'POST', { name: `P8 origin ${suffix}`, city: `P8-O-${suffix}`, address: 'Demo' }, admin), 201);
const destination = expect(await call('/admin/stations', 'POST', { name: `P8 destination ${suffix}`, city: `P8-D-${suffix}`, address: 'Demo' }, admin), 201);
const route = expect(await call('/admin/routes', 'POST', { origin_station_id: Number(origin.id), destination_station_id: Number(destination.id), distance_km: 80, duration_min: 90 }, admin), 201);
async function vehicle(name) {
  const v = expect(await call('/admin/vehicles', 'POST', { operator_id: op, plate_number: `P8-${name}-${suffix}`, bus_type: 'Demo', total_seats: 1 }, admin), 201);
  expect(await call('/admin/seat-layouts', 'POST', { vehicle_id: Number(v.id), seat_code: 'A1', floor: 1, row_no: 1, col_no: 1 }, admin), 201);
  return Number(v.id);
}
const v1 = await vehicle('A'), v2 = await vehicle('B'), v3 = await vehicle('C');
async function trip(vehicleId, departure) {
  return expect(await call('/admin/trips', 'POST', { route_id: Number(route.id), bus_id: vehicleId, departure_time: departure.toISOString(), base_price: 100000 }, admin), 201);
}
const departure = new Date(Date.now() + 3 * 86400000);
const t1 = await trip(v1, departure), t2 = await trip(v2, departure);
const t3 = await trip(v2, new Date(departure.getTime() + 86400000));
const t4 = await trip(v3, new Date(departure.getTime() + 2 * 86400000));
const t5 = await trip(v1, new Date(departure.getTime() + 3 * 86400000));

async function driver(name, operatorId, expires) {
  const email = `p8-${name}-${suffix}@example.test`;
  const temporary = `Temp!${randomBytes(20).toString('base64url')}Aa1`;
  const password = `Final!${randomBytes(20).toString('base64url')}Aa1`;
  const account = expect(await call('/admin/accounts', 'POST', { email, temporary_password: temporary, role: 'DRIVER' }, admin), 201);
  const initial = expect(await call('/auth/login', 'POST', { email, password: temporary }), 200);
  expect(await call('/auth/change-password', 'POST', { current_password: temporary, new_password: password }, initial.token), 204);
  const token = expect(await call('/auth/login', 'POST', { email, password }), 200).token;
  let profile;
  for (let n = 0; n < 30; n++) { profile = await call('/drivers/me', 'GET', undefined, token); if (profile.status === 200) break; await sleep(500); }
  expect(profile, 200);
  expect(await call(`/admin/drivers/${account.id}/operator`, 'PATCH', { operator_id: operatorId }, admin), 200);
  expect(await call(`/admin/drivers/${account.id}/licenses`, 'POST', {
    license_number: `P8-${name}-${suffix}`, license_class: 'D', expires_on: expires,
  }, admin), 201);
  return { id: Number(account.id), token };
}
const future = new Date(Date.now() + 30 * 86400000).toISOString().slice(0, 10);
const expired = new Date(Date.now() - 86400000).toISOString().slice(0, 10);
const d1 = await driver('main', op, future);
const d2 = await driver('expired', op, expired);
const d3 = await driver('other', Number(otherOperator.id), future);
const d4 = await driver('spare', op, future);
const body = { driver_id: d1.id, vehicle_id: v1 };
expect(await call(`/admin/trips/${t1.id}/assignment`, 'PUT', body, d1.token, randomUUID()), 403);
expect(await call(`/admin/trips/${t1.id}/assignment`, 'PUT', body, admin), 400);
const attempts = await Promise.all(Array.from({ length: 20 }, () => {
  const key = randomUUID(); return call(`/admin/trips/${t1.id}/assignment`, 'PUT', body, admin, key).then(result => ({ ...result, key }));
}));
console.log('Concurrent assignment responses:', attempts.map(x => x.status).join(','));
assert.equal(attempts.filter(result => result.status === 201).length, 1, JSON.stringify(attempts.map(x => x.status)));
assert.equal(attempts.filter(result => result.status === 409).length, 19);
const winner = attempts.find(result => result.status === 201);
expect(await call(`/admin/trips/${t1.id}/assignment`, 'PUT', body, admin, winner.key), 200);
expect(await call(`/admin/trips/${t1.id}/assignment`, 'PUT', { driver_id: d2.id, vehicle_id: v1 }, admin, winner.key), 409);
const stored = expect(await call(`/admin/trips/${t1.id}/assignment`, 'GET', undefined, admin), 200);
assert.equal(Number(stored.driver_id), d1.id);
assert.equal(expect(await call('/drivers/me/assignments', 'GET', undefined, d1.token), 200).filter(x => String(x.trip_id) === String(t1.id)).length, 1);
assert.equal(expect(await call('/drivers/me/assignments', 'GET', undefined, d2.token), 200).some(x => String(x.trip_id) === String(t1.id)), false);
expect(await call(`/admin/drivers/${d1.id}/operator`, 'PATCH', { operator_id: Number(otherOperator.id) }, admin), 200);
assert.equal((await call('/drivers/me/assignments', 'GET', undefined, d1.token)).data.length, 0, 'old operator assignment is hidden');
expect(await call(`/admin/drivers/${d1.id}/operator`, 'PATCH', { operator_id: op }, admin), 200);
expect(await call(`/admin/trips/${t2.id}/assignment`, 'PUT', { driver_id: d1.id, vehicle_id: v2 }, admin, randomUUID()), 409);
expect(await call(`/admin/trips/${t2.id}/assignment`, 'PUT', { driver_id: d2.id, vehicle_id: v2 }, admin, randomUUID()), 409);
expect(await call(`/admin/trips/${t2.id}/assignment`, 'PUT', { driver_id: d3.id, vehicle_id: v2 }, admin, randomUUID()), 409);
expect(await call(`/admin/accounts/${d1.id}/status`, 'PATCH', { is_active: false }, admin), 200);
expect(await call(`/admin/trips/${t3.id}/assignment`, 'PUT', { driver_id: d1.id, vehicle_id: v2 }, admin, randomUUID()), 409);
const maintenanceStart = new Date(t4.departure_time);
expect(await call(`/admin/vehicles/${v3}/maintenance`, 'POST', {
  starts_at: new Date(maintenanceStart.getTime() - 3600000).toISOString(),
  ends_at: new Date(maintenanceStart.getTime() + 3600000).toISOString(), reason: 'Phase 8 fixture',
}, admin), 201);
expect(await call(`/admin/trips/${t4.id}/assignment`, 'PUT', { driver_id: d4.id, vehicle_id: v3 }, admin, randomUUID()), 409);
expect(await call(`/admin/drivers/${d4.id}/unavailability`, 'POST', {
  starts_at: new Date(new Date(t5.departure_time).getTime() - 3600000).toISOString(),
  ends_at: new Date(new Date(t5.arrival_time).getTime() + 3600000).toISOString(),
}, admin), 201);
expect(await call(`/admin/trips/${t5.id}/assignment`, 'PUT', { driver_id: d4.id, vehicle_id: v1 }, admin, randomUUID()), 409);
assert.equal((await call('/internal/drivers/1/eligibility')).status, 404);
console.log('Phase 8 gRPC eligibility, operator scope, idempotency, 20-way contention, driver overlap, license, disable, unavailability and Fleet maintenance passed');
console.log(`PHASE8_FAULT_TRIP_ID=${t2.id}`);
console.log(`PHASE8_FAULT_DRIVER_ID=${d4.id}`);
console.log(`PHASE8_FAULT_VEHICLE_ID=${v2}`);
