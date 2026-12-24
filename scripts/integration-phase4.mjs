import assert from 'node:assert/strict';
import { createHmac, randomBytes, randomUUID } from 'node:crypto';

const gateway = 'http://gateway:8080';
const mode = process.env.MODE ?? 'prepare';
assert.ok(process.env.MOCK_PAYMENT_SECRET);
async function call(path, method = 'GET', body, token, headers = {}) {
  const response = await fetch(gateway + path, {
    method,
    headers: { ...(body ? { 'content-type': 'application/json' } : {}),
      ...(token ? { authorization: `Bearer ${token}` } : {}), ...headers },
    body: body ? JSON.stringify(body) : undefined,
  });
  const contentType = response.headers.get('content-type') || '';
  return { status: response.status, data: contentType.includes('json') ? await response.json() : await response.text() };
}
function expect(result, status) { assert.equal(result.status, status, JSON.stringify(result.data)); return result.data; }
async function checkout(id, token) {
  for (let attempt = 0; attempt < 3; attempt++) {
    let result;
    try {
      const response = await fetch(gateway + `/bookings/${id}/checkout`, {
        method: 'POST', headers: { authorization: `Bearer ${token}` }, signal: AbortSignal.timeout(15000),
      });
      result = { status: response.status, data: await response.json().catch(() => null) };
    } catch (error) {
      if (error.name !== 'TimeoutError' || attempt === 2) throw error;
      await new Promise(resolve => setTimeout(resolve, 500));
      continue;
    }
    if (![502, 503, 504].includes(result.status) || attempt === 2) return expect(result, 200);
    await new Promise(resolve => setTimeout(resolve, 500));
  }
}
async function signedWebhook(event, valid = true) {
  const body = JSON.stringify(event);
  const stamp = Math.floor(Date.now() / 1000);
  const signature = createHmac('sha256', process.env.MOCK_PAYMENT_SECRET)
    .update(`${stamp}.${body}`).digest('hex');
  const response = await fetch(gateway + '/payments/webhooks/mock', {
    method: 'POST', headers: { 'content-type': 'application/json',
      'x-mock-timestamp': String(stamp), 'x-mock-signature': valid ? signature : '00' }, body,
  });
  return { status: response.status, data: await response.json().catch(() => null) };
}
async function pollBooking(id, token, wanted) {
  for (let attempt = 0; attempt < 35; attempt++) {
    const result = expect(await call(`/bookings/${id}`, 'GET', undefined, token), 200);
    if (result.status === wanted) return result;
    await new Promise(resolve => setTimeout(resolve, 500));
  }
  throw new Error(`Booking ${id} did not reach ${wanted}`);
}
async function createTrip() {
  assert.ok(process.env.ADMIN_SEED_EMAIL && process.env.ADMIN_SEED_PASSWORD && process.env.INTERNAL_API_KEY);
  const admin = expect(await call('/auth/login', 'POST', {
    email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
  }), 200).token;
  const suffix = randomBytes(6).toString('hex');
  const origin = expect(await call('/admin/stations', 'POST', {
    name: `P4 origin ${suffix}`, city: `P4-origin-${suffix}`, address: 'Test station',
  }, admin), 201);
  const destination = expect(await call('/admin/stations', 'POST', {
    name: `P4 destination ${suffix}`, city: `P4-destination-${suffix}`, address: 'Test station',
  }, admin), 201);
  const route = expect(await call('/admin/routes', 'POST', {
    origin_station_id: Number(origin.id), destination_station_id: Number(destination.id), distance_km: 120, duration_min: 150,
  }, admin), 201);
  const operator = expect(await call('/admin/operators', 'POST', { name: `P4 operator ${suffix}` }, admin), 201);
  async function catalog(path, body) {
    const response = await fetch(`http://fleet-api:3000${path}`, {
      method: 'POST', headers: { 'content-type': 'application/json', 'x-api-key': process.env.INTERNAL_API_KEY },
      body: JSON.stringify(body),
    });
    return { status: response.status, data: await response.json() };
  }
  const bus = expect(await catalog('/buses', {
    operator_id: Number(operator.id), plate_number: `P4-${suffix}`, bus_type: 'Demo', total_seats: 2,
  }), 201);
  for (const [index, code] of ['A3', 'A4'].entries())
    expect(await catalog('/seat_templates', {
      bus_id: Number(bus.id), seat_code: code, floor: 1, row_no: 1, col_no: index + 1,
    }), 201);
  const trip = expect(await call('/admin/trips', 'POST', {
    route_id: Number(route.id), bus_id: Number(bus.id),
    departure_time: new Date(Date.now() + 86400000).toISOString(), base_price: 200000,
  }, admin), 201);
  return trip.id;
}

if (mode === 'late') {
  const paymentId = Number(process.env.PAYMENT_ID);
  assert.ok(paymentId > 0);
  const event = { id: randomUUID(), payment_id: paymentId, transaction_ref: `late-${paymentId}`,
    amount_vnd: Number(process.env.AMOUNT_VND), currency: 'VND', status: 'SUCCEEDED' };
  assert.equal((await signedWebhook(event, false)).status, 401);
  expect(await signedWebhook(event), 200);
  expect(await signedWebhook(event), 200);
  console.log(`Phase 4 signed late webhook accepted once for payment ${paymentId}.`);
} else {
  const tripId = process.env.TRIP_ID ?? await createTrip();
  const email = `phase4-${randomUUID()}@example.test`;
  const password = `Phase4!${randomBytes(18).toString('base64url')}Aa1`;
  expect(await call('/auth/register', 'POST', { email, password, full_name: 'Phase 4 User' }), 201);
  const token = expect(await call('/auth/login', 'POST', { email, password }), 200).token;
  const seat = code => ({ trip_id: Number(tripId),
    seats: [{ seat_code: code, passenger_name: 'Sandbox Passenger', passenger_phone: '0000000000' }] });
  const success = expect(await call('/bookings', 'POST', seat('A3'), token,
    { 'Idempotency-Key': randomUUID() }), 201);
  assert.equal(success.status, 'AWAITING_PAYMENT');
  assert.equal((await call(`/bookings/${success.id}/checkout`, 'POST')).status, 401);
  const checkoutResult = await checkout(success.id, token);
  const duplicate = await checkout(success.id, token);
  assert.equal(duplicate.payment_id, checkoutResult.payment_id);
  assert.equal(duplicate.checkout_url, checkoutResult.checkout_url);
  assert.equal(checkoutResult.currency, 'VND');
  assert.equal(Number(checkoutResult.amount_vnd), Number(success.total_amount));
  const checkoutPage = await call(checkoutResult.checkout_url);
  assert.equal(checkoutPage.status, 200);
  assert.ok(checkoutPage.data.includes(`${checkoutResult.checkout_url}/pay`));
  expect(await call(checkoutResult.checkout_url + '/confirm', 'POST'), 200);
  expect(await call(checkoutResult.checkout_url + '/confirm', 'POST'), 200);
  const returnPage = await fetch(gateway + checkoutResult.checkout_url + '/pay', { method: 'POST', redirect: 'manual' });
  assert.equal(returnPage.status, 302);
  assert.equal(returnPage.headers.get('location'), `/?booking_id=${success.id}&payment=return`);
  const confirmed = await pollBooking(success.id, token, 'CONFIRMED');
  assert.equal(confirmed.payment_id, checkoutResult.payment_id);
  const seatStates = expect(await call(`/trips/${tripId}/seats`), 200);
  assert.equal(seatStates.find(seat => seat.seat_code === 'A3')?.status, 'BOOKED');
  const paid = expect(await call(`/payments/${checkoutResult.payment_id}`, 'GET', undefined, token), 200);
  assert.equal(paid.status, 'SUCCEEDED');
  const duplicateEvent = { id: randomUUID(), payment_id: Number(checkoutResult.payment_id),
    transaction_ref: `mock-${checkoutResult.payment_id}`, amount_vnd: Number(checkoutResult.amount_vnd),
    currency: 'VND', status: 'SUCCEEDED' };
  assert.equal((await signedWebhook(duplicateEvent, false)).status, 401);
  expect(await signedWebhook(duplicateEvent), 200);
  assert.equal((await signedWebhook({ ...duplicateEvent, id: randomUUID(), amount_vnd: 1 })).status, 409);

  const late = expect(await call('/bookings', 'POST', seat('A4'), token,
    { 'Idempotency-Key': randomUUID() }), 201);
  assert.equal(late.status, 'AWAITING_PAYMENT');
  assert.ok(Date.parse(late.hold_expires_at) - Date.now() > 35 * 60_000,
    'New seat hold must allow the minimum Stripe Checkout lifetime and webhook margin');
  const lateCheckout = await checkout(late.id, token);
  console.log(`Phase 4 hosted sandbox, ownership, idempotent checkout, signed webhook and seat commit passed.`);
  console.log(`PHASE4_TRIP_ID=${tripId}`);
  console.log(`PHASE4_LATE_BOOKING_ID=${late.id}`);
  console.log(`PHASE4_LATE_PAYMENT_ID=${lateCheckout.payment_id}`);
  console.log(`PHASE4_LATE_AMOUNT_VND=${lateCheckout.amount_vnd}`);
}
