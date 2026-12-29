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
  for (let attempt = 0; attempt < 40; attempt++) {
    const result = await action();
    if (wanted(result)) return result;
    await new Promise(resolve => setTimeout(resolve, 500));
  }
  throw new Error(`Timed out: ${label}`);
}
const login = async role => expect(await call('/auth/login', 'POST', credentials[role]), 200).token;
const admin = await login('ADMIN');
const user = await login('USER');
const driver = process.argv.includes('--partial') ? await login('DRIVER') : null;
let candidate;
for (let offset = 0; offset < 6000 && !candidate; offset += 200) {
  const page = expect(await call(`/admin/trips?limit=200&offset=${offset}`, 'GET', undefined, admin), 200);
  for (const trip of page) {
    if (trip.status !== 'SCHEDULED' || trip.assignment_status !== 'ACCEPTED'
        || new Date(trip.departure_time).getTime() < Date.now() + 3 * 3600000) continue;
    const seats = await call(`/trips/${trip.id}/seats`);
    if (seats.status !== 200) continue;
    const seat = seats.data.find(item => item.status === 'AVAILABLE');
    if (seat) { candidate = { trip, seat }; break; }
  }
  if (page.length < 200) break;
}
assert.ok(candidate, 'No accepted demo trip with a free seat');
if (driver) {
  const departure = new Date(Date.now() + 15 * 3600000).toISOString();
  const created = expect(await call('/admin/trips', 'POST', {
    route_id: Number(candidate.trip.route_id), bus_id: Number(candidate.trip.bus_id),
    departure_time: departure, base_price: Number(candidate.trip.base_price)
  }, admin), 201);
  const assignment = expect(await call(`/admin/trips/${created.id}/assignment`, 'PUT', {
    driver_id: Number(credentials.DRIVER.id), vehicle_id: Number(candidate.trip.bus_id)
  }, admin, randomUUID()), 201);
  expect(await call(`/assignments/${assignment.id}/accept`, 'POST', undefined, driver), 200);
  await poll(() => call(`/trips/${created.id}/seats`), result => result.status === 200,
    'new trip sale readiness');
  candidate = { trip: created, seat: { seat_code: candidate.seat.seat_code } };
}
const booking = expect(await call('/bookings', 'POST', {
  trip_id: Number(candidate.trip.id), seats: [{ seat_code: candidate.seat.seat_code,
    passenger_name: 'Synthetic Cancellation Test', passenger_phone: '0000000000' }]
}, user, randomUUID()), 201);
const checkout = expect(await call(`/bookings/${booking.id}/checkout`, 'POST', undefined, user), 200);
assert.ok(checkout.checkout_url.startsWith('/sandbox/checkout/'), 'Mock sandbox checkout expected');
expect(await call(checkout.checkout_url + '/confirm', 'POST'), 200);
await poll(() => call(`/bookings/${booking.id}`, 'GET', undefined, user),
  result => result.status === 200 && result.data.status === 'CONFIRMED', 'booking confirmation');
await poll(() => call('/tickets/me', 'GET', undefined, user),
  result => result.status === 200 && result.data.some(item => String(item.booking_id) === String(booking.id) && item.status === 'ISSUED'),
  'ticket issue');
const quote = expect(await call(`/bookings/${booking.id}/cancellation-quote`, 'GET', undefined, user), 200);
if (driver) assert.equal(Number(quote.fee_vnd), Math.ceil(Number(booking.total_amount) * 0.1));
expect(await call(`/bookings/${booking.id}/cancel`, 'POST', {
  expectedFeeVnd: quote.fee_vnd, expectedRefundAmountVnd: quote.refund_amount_vnd
}, user), 202);
await poll(() => call(`/bookings/${booking.id}`, 'GET', undefined, user),
  result => result.status === 200 && result.data.status === 'REFUNDED', 'booking refund');
await poll(() => call('/tickets/me', 'GET', undefined, user),
  result => result.status === 200 && result.data.some(item => String(item.booking_id) === String(booking.id) && item.status === 'VOIDED'),
  'ticket void');
await poll(() => call(`/trips/${candidate.trip.id}/seats`),
  result => result.status === 200 && result.data.some(item => item.seat_code === candidate.seat.seat_code && item.status === 'AVAILABLE'),
  'seat release');
if (driver) {
  const from = new Date(Date.now() - 86400000).toISOString();
  const to = new Date(Date.now() + 86400000).toISOString();
  await poll(() => call(`/admin/reports/trips?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`, 'GET', undefined, admin),
    result => result.status === 200 && result.data.trips.some(item => String(item.trip_id) === String(candidate.trip.id)
      && Number(item.net_revenue_vnd) === Number(quote.fee_vnd)), 'fee-aware reporting');
  expect(await call(`/admin/trips/${candidate.trip.id}/cancel`, 'POST',
    { reason: 'Synthetic partial refund test cleanup' }, admin), 202);
}
console.log(`Customer cancellation passed: booking #${booking.id}, fee ${quote.fee_vnd} VND, refund ${quote.refund_amount_vnd} VND.`);
