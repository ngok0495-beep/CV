import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';

const gateway = 'http://gateway:8080';
const fleet = 'http://fleet-api:3000';
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));

async function call(base, path, method = 'GET', body, token, headers = {}) {
  const response = await fetch(base + path, {
    method,
    headers: { ...(body ? { 'content-type': 'application/json' } : {}),
      ...(token ? { authorization: `Bearer ${token}` } : {}), ...headers },
    body: body ? JSON.stringify(body) : undefined,
  });
  return { status: response.status, data: await response.json().catch(() => null),
    correlation: response.headers.get('x-correlation-id') };
}
function expect(result, status) {
  assert.equal(result.status, status, JSON.stringify(result.data));
  return result.data;
}

const admin = expect(await call(gateway, '/auth/login', 'POST',
  { email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD }), 200).token;
const suffix = randomBytes(6).toString('hex');
const origin = expect(await call(gateway, '/admin/stations', 'POST',
  { name: `P18 origin ${suffix}`, city: `P18-origin-${suffix}`, address: 'Synthetic station' }, admin), 201);
const destination = expect(await call(gateway, '/admin/stations', 'POST',
  { name: `P18 destination ${suffix}`, city: `P18-destination-${suffix}`, address: 'Synthetic station' }, admin), 201);
const route = expect(await call(gateway, '/admin/routes', 'POST',
  { origin_station_id: Number(origin.id), destination_station_id: Number(destination.id), distance_km: 100, duration_min: 120 }, admin), 201);
const operator = expect(await call(gateway, '/admin/operators', 'POST', { name: `P18 operator ${suffix}` }, admin), 201);
const key = { 'x-api-key': process.env.INTERNAL_API_KEY };
const bus = expect(await call(fleet, '/buses', 'POST',
  { operator_id: Number(operator.id), plate_number: `P18-${suffix}`, bus_type: 'Demo', total_seats: 1 }, undefined, key), 201);
expect(await call(fleet, '/seat_templates', 'POST',
  { bus_id: Number(bus.id), seat_code: 'A1', floor: 1, row_no: 1, col_no: 1 }, undefined, key), 201);
const trip = expect(await call(gateway, '/admin/trips', 'POST',
  { route_id: Number(route.id), bus_id: Number(bus.id), departure_time: new Date(Date.now() + 86400000).toISOString(), base_price: 100000 }, admin), 201);

const email = `phase18-${randomUUID()}@example.test`;
const password = `Phase18!${randomBytes(18).toString('base64url')}Aa1`;
expect(await call(gateway, '/auth/register', 'POST', { email, password, full_name: 'Phase 18 User' }), 201);
const user = expect(await call(gateway, '/auth/login', 'POST', { email, password }), 200).token;
const correlation = randomUUID();
const bookingResponse = await call(gateway, '/bookings', 'POST',
  { trip_id: Number(trip.id), seats: [{ seat_code: 'A1', passenger_name: 'Synthetic Passenger', passenger_phone: '0000000000' }] },
  user, { 'Idempotency-Key': randomUUID(), 'x-correlation-id': correlation });
const booking = expect(bookingResponse, 201);
assert.equal(booking.status, 'AWAITING_PAYMENT');
assert.equal(bookingResponse.correlation, correlation, 'REST correlation header was not returned');

let traces;
for (let attempt = 0; attempt < 60; attempt++) {
  const audit = await call(gateway, `/admin/audit/events?correlation_id=${correlation}&limit=100`, 'GET', undefined, admin);
  expect(audit, 200);
  traces = audit.data.items;
  const request = traces.find(row => row.source === 'booking' && row.resource === '/bookings' && row.action === 'POST');
  const worker = traces.find(row => row.source === 'reporting' && row.resource === '/broker/bookings.upserted' && row.actor_role === 'SYSTEM');
  if (request && worker) break;
  await pause(500);
}
assert.ok(traces.some(row => row.source === 'booking' && row.resource === '/bookings' && row.action === 'POST'),
  'Booking REST audit did not carry the correlation');
assert.ok(traces.some(row => row.source === 'reporting' && row.resource === '/broker/bookings.upserted' && row.actor_role === 'SYSTEM'),
  'Reporting broker audit did not carry the booking correlation');
assert.ok(traces.every(row => row.correlation_id === correlation));
console.log(`Phase 18 REST -> Booking -> Trip gRPC -> outbox -> RabbitMQ -> Reporting trace passed for booking ${booking.id}.`);
