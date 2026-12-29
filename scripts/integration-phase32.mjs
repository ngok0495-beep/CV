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
const driver = await login('DRIVER');
const page = expect(await call('/admin/trips?limit=200', 'GET', undefined, admin), 200);
const template = page.find(item => item.status === 'SCHEDULED' && item.assignment_status === 'ACCEPTED'
  && new Date(item.departure_time).getTime() > Date.now() + 3 * 3600000);
assert.ok(template, 'No accepted demo template trip');
const trip = expect(await call('/admin/trips', 'POST', {
  route_id: Number(template.route_id), bus_id: Number(template.bus_id),
  departure_time: new Date(Date.now() + 15 * 3600000).toISOString(), base_price: Number(template.base_price)
}, admin), 201);
const assignment = expect(await call(`/admin/trips/${trip.id}/assignment`, 'PUT', {
  driver_id: Number(credentials.DRIVER.id), vehicle_id: Number(template.bus_id)
}, admin, randomUUID()), 201);
expect(await call(`/assignments/${assignment.id}/accept`, 'POST', undefined, driver), 200);
const seats = (await poll(() => call(`/trips/${trip.id}/seats`), result => result.status === 200,
  'accepted trip sale readiness')).data.filter(item => item.status === 'AVAILABLE').slice(0, 2);
assert.equal(seats.length, 2);
const bookings = [];
for (const seat of seats) {
  const booking = expect(await call('/bookings', 'POST', { trip_id: Number(trip.id), seats: [{
    seat_code: seat.seat_code, passenger_name: 'Synthetic Trip Cancellation', passenger_phone: '0000000000'
  }] }, user, randomUUID()), 201);
  const checkout = expect(await call(`/bookings/${booking.id}/checkout`, 'POST', undefined, user), 200);
  expect(await call(checkout.checkout_url + '/confirm', 'POST'), 200);
  await poll(() => call(`/bookings/${booking.id}`, 'GET', undefined, user),
    result => result.status === 200 && result.data.status === 'CONFIRMED', 'booking confirmation');
  bookings.push(booking.id);
}
expect(await call(`/admin/trips/${trip.id}/cancel`, 'POST', { reason: 'Synthetic bulk refund test' }, admin), 202);
for (const id of bookings) {
  await poll(() => call(`/bookings/${id}`, 'GET', undefined, user),
    result => result.status === 200 && result.data.status === 'REFUNDED', `booking ${id} refund`);
  await poll(() => call('/tickets/me', 'GET', undefined, user),
    result => result.status === 200 && result.data.some(item => String(item.booking_id) === String(id) && item.status === 'VOIDED'),
    `ticket ${id} void`);
}
await poll(() => call(`/admin/trips/${trip.id}/assignment`, 'GET', undefined, admin),
  result => result.status === 404, 'assignment release');
console.log(`Admin bulk trip cancellation passed: trip #${trip.id}, refunded ${bookings.length} bookings.`);
