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
const employee = await login('EMPLOYEE');
const userId = Number(expect(await call('/auth/me', 'GET', undefined, user), 200).id);
const page = expect(await call('/admin/trips?limit=200', 'GET', undefined, admin), 200);
let selected;
for (const trip of page) {
  if (trip.status !== 'SCHEDULED' || trip.assignment_status !== 'ACCEPTED'
      || new Date(trip.departure_time).getTime() < Date.now() + 3 * 3600000) continue;
  const seatResult = await call(`/trips/${trip.id}/seats`);
  if (seatResult.status !== 200) continue;
  const seat = seatResult.data.find(item => item.status === 'AVAILABLE');
  if (seat) { selected = { trip, seat }; break; }
}
assert.ok(selected, 'No accepted trip with an available seat');
const shift = expect(await call(`/admin/employees/${credentials.EMPLOYEE.id}/shifts`, 'POST', {
  operator_id: Number(selected.trip.operator_id), starts_at: new Date(Date.now() - 5 * 60000).toISOString(),
  ends_at: new Date(Date.now() + 2 * 3600000).toISOString()
}, admin), 201);
expect(await call(`/shifts/${shift.id}/clock-in`, 'POST', undefined, employee), 200);
const booking = expect(await call('/employee/bookings', 'POST', {
  customer_user_id: userId, trip_id: Number(selected.trip.id), seats: [{
    seat_code: selected.seat.seat_code, passenger_name: 'Synthetic Counter Cancellation', passenger_phone: '0000000000'
  }]
}, employee, randomUUID()), 201);
const checkout = expect(await call(`/employee/bookings/${booking.id}/checkout`, 'POST', undefined, employee), 200);
expect(await call(checkout.checkout_url + '/confirm', 'POST'), 200);
await poll(() => call(`/bookings/${booking.id}`, 'GET', undefined, user),
  result => result.status === 200 && result.data.status === 'CONFIRMED', 'counter booking confirmation');
const request = expect(await call(`/employee/bookings/${booking.id}/cancel-request`, 'POST',
  { reason: 'Synthetic cancellation review' }, employee, randomUUID()), 202);
const pending = expect(await call('/admin/cancellation-requests', 'GET', undefined, admin), 200);
assert.ok(pending.some(item => String(item.id) === String(request.request_id) && item.status === 'PENDING_REVIEW'));
expect(await call(`/admin/cancellation-requests/${request.request_id}/approve`, 'POST', undefined, admin), 202);
await poll(() => call(`/bookings/${booking.id}`, 'GET', undefined, user),
  result => result.status === 200 && result.data.status === 'REFUNDED', 'approved counter refund');
await poll(() => call('/tickets/me', 'GET', undefined, user),
  result => result.status === 200 && result.data.some(item => String(item.booking_id) === String(booking.id) && item.status === 'VOIDED'),
  'approved ticket void');
console.log(`Employee cancellation review passed: request #${request.request_id}, booking #${booking.id}.`);
