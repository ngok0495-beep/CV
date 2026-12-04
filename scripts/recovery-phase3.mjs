import assert from 'node:assert/strict';

const gateway = 'http://gateway:8080';
const mode = process.argv[2];
const email = process.env.PHASE3_FAULT_EMAIL;
const password = process.env.PHASE3_FAULT_PASSWORD;
const tripId = process.env.TRIP_ID;
const key = process.env.PHASE3_FAULT_KEY;
assert.ok(email && password && tripId && key);

async function call(path, method = 'GET', body, token) {
  const response = await fetch(`${gateway}${path}`, {
    method,
    headers: { ...(body ? { 'content-type': 'application/json' } : {}),
      ...(token ? { authorization: `Bearer ${token}` } : {}),
      ...(method === 'POST' && path === '/bookings' ? { 'Idempotency-Key': key } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  });
  return { status: response.status, data: await response.json().catch(() => null) };
}
const body = { trip_id: Number(tripId), seats: [{ seat_code: 'A4', passenger_name: 'Recovery Passenger', passenger_phone: '0000000000' }] };
if (mode === 'prepare') {
  const registered = await call('/auth/register', 'POST', { email, password, full_name: 'Recovery User' });
  assert.equal(registered.status, 201, JSON.stringify(registered.data));
  const login = await call('/auth/login', 'POST', { email, password });
  assert.equal(login.status, 200);
  const booking = await call('/bookings', 'POST', body, login.data.token);
  assert.equal(booking.status, 202, JSON.stringify(booking.data));
  assert.equal(booking.data.status, 'PENDING_HOLD');
  console.log(`BOOKING_ID=${booking.data.id}`);
} else if (mode === 'verify') {
  const login = await call('/auth/login', 'POST', { email, password });
  assert.equal(login.status, 200);
  let booking;
  for (let attempt = 0; attempt < 40; attempt++) {
    const result = await call('/bookings', 'POST', body, login.data.token).catch(() => ({ status: 503, data: null }));
    if ([502, 503, 504].includes(result.status)) {
      await new Promise(resolve => setTimeout(resolve, 500));
      continue;
    }
    assert.ok([200, 202].includes(result.status), JSON.stringify(result));
    booking = result.data;
    if (booking.status === 'AWAITING_PAYMENT') break;
    await new Promise(resolve => setTimeout(resolve, 500));
  }
  assert.equal(booking.status, 'AWAITING_PAYMENT');
  assert.equal(Number(booking.total_amount), 200000);
  const seats = await call(`/trips/${tripId}/seats`);
  assert.equal(seats.status, 200);
  assert.equal(seats.data.find(seat => seat.seat_code === 'A4').status, 'HELD');
  console.log(`Booking crash/restart recovery passed for booking ${booking.id}.`);
} else throw new Error('mode must be prepare or verify');
