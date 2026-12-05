import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';

const gateway = 'http://gateway:8080';
const mode = process.env.MODE ?? 'prepare';
assert.ok(process.env.PHASE5_EMAIL && process.env.PHASE5_PASSWORD && process.env.INTERNAL_API_KEY);
async function call(base, path, method = 'GET', body, token, internal = false, key) {
  const response = await fetch(base + path, {
    method,
    headers: { ...(body ? { 'content-type': 'application/json' } : {}),
      ...(token ? { authorization: `Bearer ${token}` } : {}),
      ...(internal ? { 'x-api-key': process.env.INTERNAL_API_KEY } : {}),
      ...(key ? { 'Idempotency-Key': key } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  });
  const type = response.headers.get('content-type') || '';
  return { status: response.status, type, data: type.includes('json') ? await response.json() : await response.text() };
}
function expect(result, status) { assert.equal(result.status, status, JSON.stringify(result.data)); return result.data; }
async function poll(fn, predicate, label) {
  for (let attempt = 0; attempt < 40; attempt++) {
    const value = await fn();
    if (predicate(value)) return value;
    await new Promise(resolve => setTimeout(resolve, 500));
  }
  throw new Error(`${label} did not converge`);
}

if (mode === 'pay-only') {
  const bookingId = Number(process.env.BOOKING_ID);
  assert.ok(bookingId > 0);
  const token = expect(await call(gateway, '/auth/login', 'POST', {
    email: process.env.PHASE5_EMAIL, password: process.env.PHASE5_PASSWORD,
  }), 200).token;
  const checkout = expect(await call(gateway, `/bookings/${bookingId}/checkout`, 'POST', undefined, token), 200);
  expect(await call(gateway, checkout.checkout_url + '/confirm', 'POST'), 200);
  console.log(`Phase 5 sandbox payment recorded for booking ${bookingId}.`);
} else if (mode === 'confirm') {
  const bookingId = Number(process.env.BOOKING_ID);
  assert.ok(bookingId > 0);
  const token = expect(await call(gateway, '/auth/login', 'POST', {
    email: process.env.PHASE5_EMAIL, password: process.env.PHASE5_PASSWORD,
  }), 200).token;
  const prior = expect(await call(gateway, `/bookings/${bookingId}`, 'GET', undefined, token), 200);
  if (prior.status === 'AWAITING_PAYMENT') {
    const checkout = expect(await call(gateway, `/bookings/${bookingId}/checkout`, 'POST', undefined, token), 200);
    assert.ok([200, 409].includes((await call(gateway, checkout.checkout_url)).status));
    expect(await call(gateway, checkout.checkout_url + '/confirm', 'POST'), 200);
  } else assert.equal(prior.status, 'CONFIRMED');
  const booking = await poll(async () => expect(await call(gateway, `/bookings/${bookingId}`, 'GET', undefined, token), 200),
    value => value.status === 'CONFIRMED', 'booking confirmation');
  const tickets = await poll(async () => {
    const response = await call(gateway, '/tickets/me', 'GET', undefined, token);
    return [502, 503].includes(response.status) ? [] : expect(response, 200);
  },
    value => value.some(ticket => Number(ticket.booking_id) === bookingId), 'ticket issuance');
  const issued = tickets.filter(ticket => Number(ticket.booking_id) === bookingId);
  assert.equal(issued.length, 1);
  const ticketId = Number(issued[0].id);
  assert.equal(issued[0].status, 'ISSUED');
  const ticket = expect(await call(gateway, `/tickets/${ticketId}`, 'GET', undefined, token), 200);
  assert.equal(ticket.booking_id, String(bookingId));
  const qr = await call(gateway, `/tickets/${ticketId}/qr`, 'GET', undefined, token);
  assert.equal(qr.status, 200);
  assert.match(qr.type, /image\/svg\+xml/);
  assert.match(qr.data, /<svg/);
  assert.ok(!qr.data.includes(process.env.PHASE5_EMAIL));
  assert.equal((await call(gateway, `/tickets/${ticketId}/qr`)).status, 401);

  const otherEmail = `phase5-other-${randomUUID()}@example.test`;
  const otherPassword = `Phase5!${randomBytes(18).toString('base64url')}Aa1`;
  expect(await call(gateway, '/auth/register', 'POST', {
    email: otherEmail, password: otherPassword, full_name: 'Other User',
  }), 201);
  const otherToken = expect(await call(gateway, '/auth/login', 'POST', {
    email: otherEmail, password: otherPassword,
  }), 200).token;
  assert.equal((await call(gateway, `/tickets/${ticketId}`, 'GET', undefined, otherToken)).status, 404);
  assert.equal((await call(gateway, `/tickets/${ticketId}/qr`, 'GET', undefined, otherToken)).status, 404);
  const item = booking.seats[0];
  for (let n = 0; n < 5; n++) {
    const event = { id: randomUUID(), source: 'booking', type: 'booking.confirmed',
      aggregateId: bookingId, occurredAt: new Date().toISOString(),
      payload: { booking_id: bookingId, user_id: booking.user_id, trip_id: booking.trip_id,
        items: [{ booking_item_id: item.id, seat_code: item.seat_code, price: item.price }] } };
    expect(await call('http://ticket-api:3000', '/internal/events', 'POST', event, undefined, true), 200);
  }
  const afterReplay = expect(await call(gateway, '/tickets/me', 'GET', undefined, token), 200);
  assert.equal(afterReplay.filter(value => Number(value.booking_id) === bookingId).length, 1);
  console.log(`Phase 5 Booking → Ticket, owner-only QR SVG and five event replays passed; ticket ${ticketId}.`);
  console.log(`PHASE5_TICKET_ID=${ticketId}`);
} else {
  assert.ok(process.env.ADMIN_SEED_EMAIL && process.env.ADMIN_SEED_PASSWORD);
  const admin = expect(await call(gateway, '/auth/login', 'POST', {
    email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
  }), 200).token;
  const suffix = randomBytes(6).toString('hex');
  const origin = expect(await call(gateway, '/admin/stations', 'POST', {
    name: `P5 origin ${suffix}`, city: `P5-origin-${suffix}`, address: 'Test station',
  }, admin), 201);
  const destination = expect(await call(gateway, '/admin/stations', 'POST', {
    name: `P5 destination ${suffix}`, city: `P5-destination-${suffix}`, address: 'Test station',
  }, admin), 201);
  const route = expect(await call(gateway, '/admin/routes', 'POST', {
    origin_station_id: Number(origin.id), destination_station_id: Number(destination.id),
    distance_km: 120, duration_min: 150,
  }, admin), 201);
  const operator = expect(await call(gateway, '/admin/operators', 'POST', {
    name: `P5 operator ${suffix}`,
  }, admin), 201);
  const bus = expect(await call('http://catalog-api:3000', '/buses', 'POST', {
    operator_id: Number(operator.id), plate_number: `P5-${suffix}`, bus_type: 'Demo', total_seats: 1,
  }, undefined, true), 201);
  expect(await call('http://catalog-api:3000', '/seat_templates', 'POST', {
    bus_id: Number(bus.id), seat_code: 'A1', floor: 1, row_no: 1, col_no: 1,
  }, undefined, true), 201);
  const trip = expect(await call(gateway, '/admin/trips', 'POST', {
    route_id: Number(route.id), bus_id: Number(bus.id),
    departure_time: new Date(Date.now() + 86400000).toISOString(), base_price: 200000,
  }, admin), 201);
  expect(await call(gateway, '/auth/register', 'POST', {
    email: process.env.PHASE5_EMAIL, password: process.env.PHASE5_PASSWORD,
    full_name: 'Phase 5 User',
  }), 201);
  const token = expect(await call(gateway, '/auth/login', 'POST', {
    email: process.env.PHASE5_EMAIL, password: process.env.PHASE5_PASSWORD,
  }), 200).token;
  const booking = expect(await call(gateway, '/bookings', 'POST', {
    trip_id: Number(trip.id), seats: [{ seat_code: 'A1', passenger_name: 'Phase 5 Passenger', passenger_phone: '0000000000' }],
  }, token, false, randomUUID()), 201);
  assert.equal(booking.status, 'AWAITING_PAYMENT');
  const checkout = expect(await call(gateway, `/bookings/${booking.id}/checkout`, 'POST', undefined, token), 200);
  assert.equal(Number(checkout.amount_vnd), 200000);
  console.log(`Phase 5 checkout prepared for booking ${booking.id}.`);
  console.log(`PHASE5_BOOKING_ID=${booking.id}`);
}
