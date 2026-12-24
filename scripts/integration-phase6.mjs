import assert from 'node:assert/strict';
import { randomBytes } from 'node:crypto';

const gateway = 'http://gateway:8080';
const catalog = 'http://catalog-api:3000';
const key = process.env.INTERNAL_API_KEY;
assert.ok(key && process.env.ADMIN_SEED_EMAIL && process.env.ADMIN_SEED_PASSWORD);

async function call(base, path, method = 'GET', body, token, internal = false) {
  const response = await fetch(base + path, {
    method,
    headers: { ...(body ? { 'content-type': 'application/json' } : {}),
      ...(token ? { authorization: `Bearer ${token}` } : {}),
      ...(internal ? { 'x-api-key': key } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  });
  const data = await response.json().catch(() => null);
  return { status: response.status, data };
}
function expect(result, status) { assert.equal(result.status, status, JSON.stringify(result.data)); return result.data; }

const admin = expect(await call(gateway, '/auth/login', 'POST', {
  email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
}), 200).token;
const suffix = randomBytes(6).toString('hex');
const userEmail = `phase6-${suffix}@example.test`;
const userPassword = `Phase6!${randomBytes(18).toString('base64url')}Aa1`;
expect(await call(gateway, '/auth/register', 'POST', {
  email: userEmail, password: userPassword, full_name: 'Phase 6 User',
}), 201);
const user = expect(await call(gateway, '/auth/login', 'POST', {
  email: userEmail, password: userPassword,
}), 200).token;

const origin = expect(await call(gateway, '/admin/stations', 'POST', {
  name: `P6 origin ${suffix}`, city: `P6-origin-${suffix}`, address: 'Demo station',
}, admin), 201);
const destination = expect(await call(gateway, '/admin/stations', 'POST', {
  name: `P6 destination ${suffix}`, city: `P6-destination-${suffix}`, address: 'Demo station',
}, admin), 201);
const route = expect(await call(gateway, '/admin/routes', 'POST', {
  origin_station_id: Number(origin.id), destination_station_id: Number(destination.id),
  distance_km: 80, duration_min: 90,
}, admin), 201);
const operator = expect(await call(gateway, '/admin/operators', 'POST', {
  name: `P6 operator ${suffix}`,
}, admin), 201);

assert.equal((await call(catalog, '/buses', 'POST', {
  operator_id: Number(operator.id), plate_number: `OLD-${suffix}`, bus_type: 'Demo', total_seats: 2,
}, undefined, true)).status, 405, 'Catalog vehicle write is disabled');
assert.equal((await call(gateway, '/admin/vehicles', 'POST', {
  operator_id: Number(operator.id), plate_number: `P6-${suffix}`, bus_type: 'Demo', total_seats: 2,
}, user)).status, 403, 'User cannot create a vehicle');

const vehicle = expect(await call(gateway, '/admin/vehicles', 'POST', {
  operator_id: Number(operator.id), plate_number: `P6-${suffix}`, bus_type: 'Demo', total_seats: 2,
}, admin), 201);
const vehicleId = Number(vehicle.id);
assert.ok(vehicleId > 0);
const byPlate = expect(await call(gateway, `/admin/vehicles?plate_number=P6-${suffix}`, 'GET', undefined, admin), 200);
assert.equal(byPlate.length, 1);
assert.equal(Number(byPlate[0].id), vehicleId);
const seat1 = expect(await call(gateway, '/admin/seat-layouts', 'POST', {
  vehicle_id: vehicleId, seat_code: 'A1', floor: 1, row_no: 1, col_no: 1,
}, admin), 201);
assert.equal((await call(gateway, '/admin/seat-layouts', 'POST', {
  vehicle_id: vehicleId, seat_code: 'A1', floor: 1, row_no: 1, col_no: 2,
}, admin)).status, 409, 'seat code must be unique');
assert.equal((await call(gateway, '/admin/seat-layouts', 'POST', {
  vehicle_id: vehicleId, seat_code: 'B1', floor: 1, row_no: 1, col_no: 1,
}, admin)).status, 409, 'seat position must be unique');
expect(await call(gateway, '/admin/seat-layouts', 'POST', {
  vehicle_id: vehicleId, seat_code: 'A2', floor: 1, row_no: 1, col_no: 2,
}, admin), 201);
assert.equal(expect(await call(gateway, `/vehicles/${vehicleId}`), 200).seats.length, 2);

const departure = new Date(Date.now() + 86400000);
const first = expect(await call(gateway, '/admin/trips', 'POST', {
  route_id: Number(route.id), bus_id: vehicleId, departure_time: departure.toISOString(), base_price: 180000,
}, admin), 201);
assert.equal(Number(first.bus_id), vehicleId);
assert.deepEqual(expect(await call(gateway, `/trips/${first.id}/seats`), 200).map(x => x.seat_code), ['A1', 'A2']);

expect(await call(gateway, `/admin/seat-layouts/${seat1.id}`, 'PATCH', { seat_code: 'B1' }, admin), 200);
assert.deepEqual(expect(await call(gateway, `/trips/${first.id}/seats`), 200).map(x => x.seat_code),
  ['A1', 'A2'], 'sold trip snapshot remains unchanged');
const second = expect(await call(gateway, '/admin/trips', 'POST', {
  route_id: Number(route.id), bus_id: vehicleId,
  departure_time: new Date(Date.now() + 2 * 86400000).toISOString(), base_price: 180000,
}, admin), 201);
assert.deepEqual(expect(await call(gateway, `/trips/${second.id}/seats`), 200).map(x => x.seat_code), ['A2', 'B1']);

const starts = new Date(Date.now() + 3 * 86400000);
const ends = new Date(starts.getTime() + 3 * 3600000);
expect(await call(gateway, `/admin/vehicles/${vehicleId}/maintenance`, 'POST', {
  starts_at: starts.toISOString(), ends_at: ends.toISOString(), reason: 'Demo inspection',
}, admin), 201);
assert.equal((await call(gateway, `/admin/vehicles/${vehicleId}/maintenance`, 'POST', {
  starts_at: new Date(starts.getTime() + 3600000).toISOString(),
  ends_at: new Date(ends.getTime() + 3600000).toISOString(), reason: 'Overlapping inspection',
}, admin)).status, 409, 'overlapping maintenance is rejected');
assert.equal((await call(gateway, '/admin/trips', 'POST', {
  route_id: Number(route.id), bus_id: vehicleId,
  departure_time: new Date(starts.getTime() + 1800000).toISOString(), base_price: 180000,
}, admin)).status, 409, 'Trip rejects maintenance overlap');
expect(await call(gateway, `/admin/vehicles/${vehicleId}`, 'PATCH', { status: 'RETIRED' }, admin), 200);
assert.equal((await call(gateway, '/admin/trips', 'POST', {
  route_id: Number(route.id), bus_id: vehicleId,
  departure_time: new Date(Date.now() + 4 * 86400000).toISOString(), base_price: 180000,
}, admin)).status, 409, 'retired vehicle cannot be scheduled');
console.log(`Phase 6 Fleet ownership, admin scope, unique seats, immutable Trip snapshot and maintenance checks passed (vehicle ${vehicleId}).`);
