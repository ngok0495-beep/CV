import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';
import { writeFile } from 'node:fs/promises';

const gateway = 'http://gateway:8080';
const fleet = 'http://fleet-api:3000';
const suffix = randomBytes(6).toString('hex');
async function call(base, path, body, token, internal = false) {
  const response = await fetch(base + path, { method: 'POST', headers: {
    'content-type': 'application/json',
    ...(token ? { authorization: `Bearer ${token}` } : {}),
    ...(internal ? { 'x-api-key': process.env.INTERNAL_API_KEY } : {}),
  }, body: JSON.stringify(body) });
  const data = await response.json().catch(() => null);
  assert.ok([200, 201].includes(response.status), `${path}: ${response.status} ${JSON.stringify(data)}`);
  return data;
}
const admin = (await call(gateway, '/auth/login', {
  email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
})).token;
const origin = await call(gateway, '/admin/stations', {
  name: `P14 origin ${suffix}`, city: `P14-origin-${suffix}`, address: 'Synthetic station',
}, admin);
const destination = await call(gateway, '/admin/stations', {
  name: `P14 destination ${suffix}`, city: `P14-destination-${suffix}`, address: 'Synthetic station',
}, admin);
const route = await call(gateway, '/admin/routes', {
  origin_station_id: Number(origin.id), destination_station_id: Number(destination.id),
  distance_km: 120, duration_min: 150,
}, admin);
const operator = await call(gateway, '/admin/operators', { name: `P14 operator ${suffix}` }, admin);
const bus = await call(fleet, '/buses', {
  operator_id: Number(operator.id), plate_number: `P14-${suffix}`, bus_type: 'Demo', total_seats: 23,
}, undefined, true);
for (let index = 1; index <= 23; index++)
  await call(fleet, '/seat_templates', {
    bus_id: Number(bus.id), seat_code: `A${index}`, floor: 1,
    row_no: Math.ceil(index / 4), col_no: ((index - 1) % 4) + 1,
  }, undefined, true);
const trip = await call(gateway, '/admin/trips', {
  route_id: Number(route.id), bus_id: Number(bus.id),
  departure_time: new Date(Date.now() + 86400000).toISOString(), base_price: 200000,
}, admin);
const tokens = [];
for (let index = 1; index <= 20; index++) {
  const email = `p14-hold-${index}-${randomUUID()}@example.test`;
  const password = `Hold!${randomBytes(20).toString('base64url')}Aa1`;
  await call(gateway, '/auth/register', { email, password, full_name: `Synthetic Hold Load ${index}` });
  tokens.push((await call(gateway, '/auth/login', { email, password })).token);
}
await writeFile(process.env.PHASE14_STATE ?? '/state/fixture.json',
  JSON.stringify({ tripId: Number(trip.id), tokens }), { mode: 0o600 });
console.log(`Phase 14 synthetic hold fixture ready: trip ${trip.id}, 20 customers and distinct seats.`);
