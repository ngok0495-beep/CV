import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';

const gateway = 'http://gateway:8080';
const catalog = 'http://catalog-api:3000';
assert.ok(process.env.INTERNAL_API_KEY && process.env.ADMIN_SEED_EMAIL && process.env.ADMIN_SEED_PASSWORD);

async function call(base, path, method = 'GET', body, token, internal = false, idempotencyKey) {
  const response = await fetch(`${base}${path}`, {
    method,
    headers: { ...(body ? { 'content-type': 'application/json' } : {}),
      ...(token ? { authorization: `Bearer ${token}` } : {}),
      ...(internal ? { 'x-api-key': process.env.INTERNAL_API_KEY } : {}),
      ...(idempotencyKey ? { 'Idempotency-Key': idempotencyKey } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  });
  return { status: response.status, data: await response.json().catch(() => null) };
}
function expect(result, status) { assert.equal(result.status, status, JSON.stringify(result.data)); return result.data; }

const admin = expect(await call(gateway, '/auth/login', 'POST', {
  email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
}), 200).token;
const suffix = randomBytes(6).toString('hex');
const origin = expect(await call(gateway, '/admin/stations', 'POST', {
  name: `P3 origin ${suffix}`, city: `P3-origin-${suffix}`, address: 'Test station',
}, admin), 201);
const destination = expect(await call(gateway, '/admin/stations', 'POST', {
  name: `P3 destination ${suffix}`, city: `P3-destination-${suffix}`, address: 'Test station',
}, admin), 201);
const route = expect(await call(gateway, '/admin/routes', 'POST', {
  origin_station_id: Number(origin.id), destination_station_id: Number(destination.id), distance_km: 120, duration_min: 150,
}, admin), 201);
const operator = expect(await call(gateway, '/admin/operators', 'POST', { name: `P3 operator ${suffix}` }, admin), 201);
const bus = expect(await call(catalog, '/buses', 'POST', {
  operator_id: Number(operator.id), plate_number: `P3-${suffix}`, bus_type: 'Demo', total_seats: 5,
}, undefined, true), 201);
for (const [index, code] of ['A1', 'A2', 'A3', 'A4', 'A5'].entries())
  expect(await call(catalog, '/seat_templates', 'POST', {
    bus_id: Number(bus.id), seat_code: code, floor: 1, row_no: 1, col_no: index + 1,
  }, undefined, true), 201);
const departure = new Date(Date.now() + 86400000).toISOString();
const trip = expect(await call(gateway, '/admin/trips', 'POST', {
  route_id: Number(route.id), bus_id: Number(bus.id), departure_time: departure, base_price: 200000,
}, admin), 201);

async function user() {
  const email = `phase3-${randomUUID()}@example.test`;
  const password = `Phase3!${randomBytes(18).toString('base64url')}Aa1`;
  expect(await call(gateway, '/auth/register', 'POST', { email, password, full_name: 'Phase 3 User' }), 201);
  const login = expect(await call(gateway, '/auth/login', 'POST', { email, password }), 200);
  return login.token;
}
const first = await user();
const second = await user();
const body = seat => ({ trip_id: Number(trip.id), seats: [{ seat_code: seat, passenger_name: 'Test Passenger', passenger_phone: '0000000000' }] });
assert.equal((await call(gateway, '/bookings', 'POST', body('A1'))).status, 401);
const key = randomUUID();
let booked = expect(await call(gateway, '/bookings', 'POST', body('A1'), first, false, key), 201);
assert.equal(booked.status, 'AWAITING_PAYMENT');
assert.equal(Number(booked.total_amount), 200000);
assert.equal(booked.seats.length, 1);
assert.equal(Number(booked.seats[0].price), 200000);
assert.equal((await call(gateway, `/bookings/${booked.id}`, 'GET', undefined, second)).status, 403);
assert.equal((await call(gateway, `/bookings/${booked.id}`, 'GET', undefined, first)).status, 200);
const duplicate = expect(await call(gateway, '/bookings', 'POST', body('A1'), first, false, key), 200);
assert.equal(duplicate.id, booked.id);
assert.equal((await call(gateway, '/bookings', 'POST', body('A2'), first, false, key)).status, 409);
const sharedKey = randomUUID();
const sameKey = await Promise.all(Array.from({ length: 20 }, () =>
  call(gateway, '/bookings', 'POST', body('A5'), first, false, sharedKey)));
assert.ok(sameKey.every(result => [200, 201, 202].includes(result.status)), JSON.stringify(sameKey));
assert.equal(new Set(sameKey.map(result => result.data.id)).size, 1, 'same key created multiple bookings');
let sameKeyStatus;
for (let attempt = 0; attempt < 30; attempt++) {
  sameKeyStatus = (await call(gateway, `/bookings/${sameKey[0].data.id}`, 'GET', undefined, first)).data?.status;
  if (sameKeyStatus === 'AWAITING_PAYMENT') break;
  await new Promise(resolve => setTimeout(resolve, 200));
}
assert.equal(sameKeyStatus, 'AWAITING_PAYMENT');

const contest = await Promise.all(Array.from({ length: 100 }, () =>
  call(gateway, '/bookings', 'POST', body('A2'), first, false, randomUUID())));
assert.ok(contest.every(result => [201, 202, 409].includes(result.status)),
  JSON.stringify(contest.filter(result => ![201, 202, 409].includes(result.status)).slice(0, 5)));
const created = contest.filter(result => result.status === 201);
const pending = contest.filter(result => result.status === 202);
for (const item of pending) {
  let state;
  for (let attempt = 0; attempt < 30; attempt++) {
    const response = await call(gateway, `/bookings/${item.data.id}`, 'GET', undefined, first);
    if (response.status === 200 && response.data.status !== 'PENDING_HOLD') { state = response.data; break; }
    await new Promise(resolve => setTimeout(resolve, 200));
  }
  assert.ok(state, `booking ${item.data.id} remained pending`);
  if (state.status === 'AWAITING_PAYMENT') created.push({ data: state });
}
assert.equal(created.length, 1, 'exactly one request may hold A2');
assert.equal(contest.filter(result => result.status === 409).length, 99 - pending.length);
const seats = expect(await call(gateway, `/trips/${trip.id}/seats`), 200);
assert.equal(seats.find(seat => seat.seat_code === 'A1').status, 'HELD');
assert.equal(seats.find(seat => seat.seat_code === 'A2').status, 'HELD');
assert.equal(seats.find(seat => seat.seat_code === 'A3').status, 'AVAILABLE');
assert.equal(seats.find(seat => seat.seat_code === 'A5').status, 'HELD');
console.log(`Phase 3 booking idempotency, ownership, server price and 100-request seat race passed; trip ${trip.id}.`);
console.log(`PHASE3_TRIP_ID=${trip.id}`);
console.log(`PHASE3_BOOKING_ID=${booked.id}`);
