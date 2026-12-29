import assert from 'node:assert/strict';
import { randomBytes } from 'node:crypto';

const gateway = 'http://gateway:8080';
const catalog = 'http://fleet-api:3000';
const key = process.env.INTERNAL_API_KEY;
assert.ok(key && process.env.ADMIN_SEED_EMAIL && process.env.ADMIN_SEED_PASSWORD);

async function call(base, path, method = 'GET', body, token, internal = false) {
  const response = await fetch(`${base}${path}`, {
    method,
    headers: { ...(body ? { 'content-type': 'application/json' } : {}),
      ...(token ? { authorization: `Bearer ${token}` } : {}), ...(internal ? { 'x-api-key': key } : {}) },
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
const userEmail = `phase2-${suffix}@example.test`;
const userPassword = `Phase2!${randomBytes(18).toString('base64url')}Aa1`;
expect(await call(gateway, '/auth/register', 'POST', { email: userEmail, password: userPassword, full_name: 'Phase 2 User' }), 201);
const user = expect(await call(gateway, '/auth/login', 'POST', { email: userEmail, password: userPassword }), 200).token;

const origin = expect(await call(gateway, '/admin/stations', 'POST', {
  name: `Origin ${suffix}`, city: `Origin-${suffix}`, address: 'Test station',
}, admin), 201);
const destination = expect(await call(gateway, '/admin/stations', 'POST', {
  name: `Destination ${suffix}`, city: `Destination-${suffix}`, address: 'Test station',
}, admin), 201);
const route = expect(await call(gateway, '/admin/routes', 'POST', {
  origin_station_id: Number(origin.id), destination_station_id: Number(destination.id), distance_km: 120, duration_min: 150,
}, admin), 201);
assert.equal(Number(route.version), 1);
expect(await call(gateway, '/admin/routes', 'POST', {
  origin_station_id: Number(origin.id), destination_station_id: Number(destination.id), distance_km: 1, duration_min: 1,
}, user), 403);
expect(await call(gateway, '/admin/trips', 'POST', {
  route_id: Number(route.id), bus_id: 1, departure_time: new Date(Date.now() + 86400000).toISOString(), base_price: 200000,
}, user), 403);
assert.equal((await call('http://trip-api:3000', '/trips', 'POST', {
  route_id: Number(route.id), bus_id: 1, departure_time: new Date(Date.now() + 86400000).toISOString(),
  arrival_time: new Date(Date.now() + 86400000 + 3600000).toISOString(), base_price: 1,
}, undefined, true)).status, 405, 'legacy internal Trip write is disabled in demo');

const operator = expect(await call(gateway, '/admin/operators', 'POST', { name: `Operator ${suffix}` }, admin), 201);
const bus = expect(await call(catalog, '/buses', 'POST', {
  operator_id: Number(operator.id), plate_number: `P2-${suffix}`, bus_type: 'Demo', total_seats: 2,
}, undefined, true), 201);
for (const [index, code] of ['A1', 'A2'].entries())
  expect(await call(catalog, '/seat_templates', 'POST', {
    bus_id: Number(bus.id), seat_code: code, floor: 1, row_no: 1, col_no: index + 1,
  }, undefined, true), 201);

const departure = new Date(Date.now() + 86400000);
const created = expect(await call(gateway, '/admin/trips', 'POST', {
  route_id: Number(route.id), bus_id: Number(bus.id), departure_time: departure.toISOString(), base_price: 200000,
}, admin), 201);
assert.equal(created.origin_city, `Origin-${suffix}`);
assert.equal(created.destination_city, `Destination-${suffix}`);
assert.equal(Number(created.route_version), 1);
assert.ok(Number(created.bus_version) >= 3);
assert.equal(Number(created.base_price), 200000);
assert.equal(Number(created.available_seats), 2);
assert.equal(new Date(created.arrival_time).getTime() - new Date(created.departure_time).getTime(), 150 * 60000);
expect(await call(gateway, '/admin/trips', 'POST', {
  route_id: Number(route.id), bus_id: Number(bus.id), departure_time: departure.toISOString(), base_price: 210000,
}, admin), 409);
const seats = expect(await call(gateway, `/trips/${created.id}/seats`), 200);
assert.deepEqual(seats.map(s => s.seat_code), ['A1', 'A2']);
assert.ok(seats.every(s => Number(s.price) === 200000 && s.status === 'AVAILABLE'));

const vietnamDate = value => new Date(value.getTime() + 7 * 3600000).toISOString().slice(0, 10);
assert.equal(vietnamDate(new Date('2026-12-29T17:30:00Z')), '2026-12-30');
const query = `/trips/search?from=Origin-${suffix}&to=Destination-${suffix}&date=${vietnamDate(departure)}&passengers=2`;
const results = expect(await call(gateway, query), 200);
assert.ok(results.some(t => String(t.id) === String(created.id) && Number(t.available_seats) === 2));
const locations = expect(await call(gateway, '/trips/locations'), 200);
assert.ok(locations.some(item => item.origin_city === `Origin-${suffix}` && item.destination_city === `Destination-${suffix}`
  && item.next_departure && Number(item.trip_count) >= 1));
assert.deepEqual(expect(await call(gateway, query.replace('passengers=2', 'passengers=3')), 200), []);
const updated = expect(await call(gateway, `/admin/routes/${route.id}`, 'PATCH', { duration_min: 180 }, admin), 200);
assert.equal(Number(updated.version), 2);
const persisted = expect(await call(gateway, `/trips/${created.id}`, 'GET', undefined, admin), 200);
assert.equal(Number(persisted.duration_min), 150);
assert.equal(Number(persisted.route_version), 1);
assert.equal((await call(gateway, `/internal/grpc/routes/${route.id}`, 'GET', undefined, undefined, true)).status, 404);
console.log(`Phase 2: Admin Catalog/Trip, user denial, gRPC snapshots, immutable price/seats, public search and route version passed (trip ${created.id}).`);
