import assert from 'node:assert/strict';
import { createHmac, randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';

const base = process.env.BASE_URL;
assert.ok(base?.startsWith('https://') && base.endsWith('.trycloudflare.com'), 'Quick Tunnel HTTPS BASE_URL required');
const fixture = JSON.parse(readFileSync(process.env.PHASE15_FIXTURE_STATE, 'utf8'));
async function call(path, method = 'GET', body, token, extra = {}) {
  const response = await fetch(base + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}), ...extra,
  }, body: body ? JSON.stringify(body) : undefined });
  const type = response.headers.get('content-type') ?? '';
  return { status: response.status, type, data: type.includes('json') ? await response.json() : await response.text() };
}
function expect(result, status) { assert.equal(result.status, status, JSON.stringify(result.data)); return result.data; }
async function until(action, predicate, label) {
  for (let attempt = 0; attempt < 40; attempt++) {
    const result = await action();
    if (predicate(result)) return result;
    await new Promise(resolve => setTimeout(resolve, 500));
  }
  throw new Error(`${label} did not converge`);
}
const page = expect(await call('/'), 200);
assert.ok(page.includes('MÔI TRƯỜNG DEMO'), 'Demo disclosure missing');
expect(await call('/internal/events'), 404);
expect(await call('/rabbitmq'), 404);
const sessionResponse = await fetch(base + '/auth/login', { method: 'POST',
  headers: { 'content-type': 'application/json' },
  body: JSON.stringify({ email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD }),
});
assert.equal(sessionResponse.status, 200);
const session = await sessionResponse.json();
assert.ok(session.token && !Object.hasOwn(session, 'refresh_token'), 'HTTPS login exposed a refresh token in JSON');
const cookie = sessionResponse.headers.get('set-cookie') ?? '';
assert.match(cookie, /^__Host-bus-refresh=/);
assert.match(cookie, /;\s*secure/i);
assert.match(cookie, /;\s*httponly/i);
assert.match(cookie, /;\s*samesite=strict/i);
if (process.env.MODE === 'security-only') {
  console.log('Phase 15 HTTPS cookie, demo disclosure and private-path boundary passed.');
  process.exit(0);
}
const booked = expect(await call('/bookings', 'POST', {
  trip_id: fixture.tripId,
  seats: [{ seat_code: 'A1', passenger_name: 'Synthetic Passenger', passenger_phone: '0000000000' }],
}, fixture.token, { 'Idempotency-Key': randomUUID() }), 201);
const checkout = expect(await call(`/bookings/${booked.id}/checkout`, 'POST', undefined, fixture.token), 200);
expect(await call(checkout.checkout_url + '/confirm', 'POST'), 200);
const booking = await until(() => call(`/bookings/${booked.id}`, 'GET', undefined, fixture.token),
  result => result.status === 200 && result.data.status === 'CONFIRMED', 'Booking confirmation');
assert.equal(booking.data.status, 'CONFIRMED');
const tickets = await until(() => call('/tickets/me', 'GET', undefined, fixture.token),
  result => result.status === 200 && result.data.some(item => Number(item.booking_id) === Number(booked.id)),
  'Ticket issuance');
const ticket = tickets.data.find(item => Number(item.booking_id) === Number(booked.id));
const qr = await call(`/tickets/${ticket.id}/qr`, 'GET', undefined, fixture.token);
assert.equal(qr.status, 200);
assert.match(qr.type, /image\/svg\+xml/);
assert.match(qr.data, /<svg/);
assert.equal((await call(`/tickets/${ticket.id}/qr`)).status, 401);
const payment = expect(await call(`/payments/${checkout.payment_id}`, 'GET', undefined, fixture.token), 200);
assert.equal(payment.status, 'SUCCEEDED');
async function webhook(event, valid) {
  const body = JSON.stringify(event);
  const stamp = Math.floor(Date.now() / 1000);
  const signature = createHmac('sha256', process.env.MOCK_PAYMENT_SECRET)
    .update(`${stamp}.${body}`).digest('hex');
  const response = await fetch(base + '/payments/webhooks/mock', { method: 'POST', headers: {
    'content-type': 'application/json', 'x-mock-timestamp': String(stamp),
    'x-mock-signature': valid ? signature : '00',
  }, body });
  return response.status;
}
const event = { id: randomUUID(), payment_id: Number(checkout.payment_id),
  transaction_ref: `mock-${checkout.payment_id}`, amount_vnd: Number(checkout.amount_vnd),
  currency: 'VND', status: 'SUCCEEDED' };
assert.equal(await webhook(event, false), 401);
assert.equal(await webhook(event, true), 200);
assert.equal(await webhook({ ...event, id: randomUUID(), amount_vnd: 1 }, true), 409);
console.log(`Phase 15 tunnel checkout, QR ownership, signed mock webhook and demo disclosure passed; synthetic booking ${booked.id}.`);
