import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const credentials = JSON.parse(readFileSync(fileURLToPath(new URL('./.role-demo-credentials.json', import.meta.url)), 'utf8'));
const base = 'http://127.0.0.1:8080';
async function call(path, method = 'GET', body, token, key) {
  const response = await fetch(base + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}),
    ...(key ? { 'Idempotency-Key': key } : {})
  }, body: body ? JSON.stringify(body) : undefined, signal: AbortSignal.timeout(15000) });
  return { status: response.status, data: await response.json().catch(() => null) };
}
function expect(result, status) { assert.equal(result.status, status, JSON.stringify(result.data)); return result.data; }
async function poll(action, wanted, label) {
  for (let attempt = 0; attempt < 50; attempt++) {
    const result = await action();
    if (wanted(result)) return result;
    await new Promise(resolve => setTimeout(resolve, 500));
  }
  throw new Error(`Timed out: ${label}`);
}
const login = async role => expect(await call('/auth/login', 'POST', credentials[role]), 200).token;
const admin = await login('ADMIN');
const user = await login('USER');
let candidate;
for (let offset = 0; offset < 6000 && !candidate; offset += 200) {
  const page = expect(await call(`/admin/trips?limit=200&offset=${offset}`, 'GET', undefined, admin), 200);
  for (const trip of page) {
    if (trip.status !== 'SCHEDULED' || trip.assignment_status !== 'ACCEPTED'
        || new Date(trip.departure_time).getTime() < Date.now() + 3 * 3600000) continue;
    const result = await call(`/trips/${trip.id}/seats`);
    if (result.status !== 200) continue;
    const seats = result.data.filter(seat => seat.status === 'AVAILABLE').slice(0, 4);
    if (seats.length === 4) { candidate = { trip, seats }; break; }
  }
  if (page.length < 200) break;
}
assert.ok(candidate, 'No accepted demo trip with four free seats');
const passengers = candidate.seats.map((seat, index) => ({
  seat_code: seat.seat_code, passenger_name: `Synthetic Passenger ${index + 1}`, passenger_phone: '0000000000'
}));
const booking = expect(await call('/bookings', 'POST', {
  trip_id: Number(candidate.trip.id), seats: passengers
}, user, randomUUID()), 201);
const held = await poll(() => call(`/bookings/${booking.id}`, 'GET', undefined, user),
  result => result.status === 200 && result.data.status === 'AWAITING_PAYMENT', 'four-seat hold');
assert.deepEqual(held.data.seats.map(seat => seat.seat_code).sort(), passengers.map(item => item.seat_code).sort());
assert.equal(held.data.seats.reduce((sum, seat) => sum + Number(seat.price), 0), Number(held.data.total_amount));
const checkout = expect(await call(`/bookings/${booking.id}/checkout`, 'POST', undefined, user), 200);
assert.ok(checkout.checkout_url.startsWith('/sandbox/checkout/'), 'Mock sandbox checkout expected');
expect(await call(checkout.checkout_url + '/confirm', 'POST'), 200);
await poll(() => call(`/bookings/${booking.id}`, 'GET', undefined, user),
  result => result.status === 200 && result.data.status === 'CONFIRMED', 'four-seat confirmation');
const quote = expect(await call(`/bookings/${booking.id}/cancellation-quote`, 'GET', undefined, user), 200);
expect(await call(`/bookings/${booking.id}/cancel`, 'POST', {
  expectedFeeVnd: quote.fee_vnd, expectedRefundAmountVnd: quote.refund_amount_vnd
}, user), 202);
await poll(() => call(`/bookings/${booking.id}`, 'GET', undefined, user),
  result => result.status === 200 && result.data.status === 'REFUNDED', 'four-seat refund');
await poll(() => call(`/trips/${candidate.trip.id}/seats`),
  result => result.status === 200 && passengers.every(item => result.data.some(seat =>
    seat.seat_code === item.seat_code && seat.status === 'AVAILABLE')), 'four-seat release');
console.log(`Four-seat hold, payment and refund passed: booking #${booking.id}, trip #${candidate.trip.id}.`);
