import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';
import { writeFileSync } from 'node:fs';

const gateway = 'http://gateway:8080';
const suffix = randomBytes(5).toString('hex');
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
async function call(path, method = 'GET', body, token) {
  const response = await fetch(gateway + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}),
  }, body: body ? JSON.stringify(body) : undefined });
  return { status: response.status, data: await response.json().catch(() => null) };
}
function expect(result, status) { assert.equal(result.status, status, JSON.stringify(result.data)); return result.data; }
async function checkoutWithRetry(bookingId, token) {
  for (let attempt = 0; attempt < 3; attempt++) {
    try {
      const response = await fetch(gateway + `/bookings/${bookingId}/checkout`, {
        method: 'POST', headers: { authorization: `Bearer ${token}` }, signal: AbortSignal.timeout(12000),
      });
      const data = await response.json().catch(() => null);
      if (response.status === 200) return data;
      if (![502, 503, 504].includes(response.status)) return expect({ status: response.status, data }, 200);
    } catch (error) {
      if (error.name !== 'TimeoutError') throw error;
    }
    await sleep(1000);
  }
  throw new Error(`Checkout unavailable after three attempts for booking ${bookingId}`);
}
async function until(action, predicate, description) {
  for (let i = 0; i < 50; i++) { const result = await action(); if (predicate(result)) return result; await sleep(500); }
  throw new Error(`Timed out: ${description}`);
}
async function hubJoin(token, tripId, shouldSucceed) {
  const negotiated = await fetch(gateway + '/hubs/tracking/negotiate?negotiateVersion=1', {
    method: 'POST', headers: { authorization: `Bearer ${token}` },
  });
  assert.equal(negotiated.status, 200);
  const { connectionToken } = await negotiated.json();
  const url = `ws://gateway:8080/hubs/tracking?id=${encodeURIComponent(connectionToken)}&access_token=${encodeURIComponent(token)}`;
  const ws = new WebSocket(url);
  try {
    return await new Promise((resolve, reject) => {
      const timeout = setTimeout(() => reject(new Error('SignalR join timeout')), 10000);
      ws.addEventListener('error', reject);
      ws.addEventListener('open', () => ws.send('{"protocol":"json","version":1}\x1e'));
      ws.addEventListener('message', event => {
        for (const frame of String(event.data).split('\x1e').filter(Boolean)) {
          const message = JSON.parse(frame);
          if (message.type === undefined) ws.send(JSON.stringify({ type: 1, invocationId: 'join', target: 'JoinTrip', arguments: [tripId] }) + '\x1e');
          if (message.type === 3 && message.invocationId === 'join') {
            clearTimeout(timeout);
            assert.equal(!message.error, shouldSucceed, JSON.stringify(message));
            resolve(message);
          }
        }
      });
    });
  } finally { ws.close(); }
}
const admin = expect(await call('/auth/login', 'POST', {
  email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
}), 200).token;
const operator = Number(expect(await call('/admin/operators', 'POST', { name: `P11 ${suffix}` }, admin), 201).id);
const otherOperator = Number(expect(await call('/admin/operators', 'POST', { name: `P11 other ${suffix}` }, admin), 201).id);
const origin = Number(expect(await call('/admin/stations', 'POST', { name: `P11 origin ${suffix}`, city: `P11-O-${suffix}`, address: 'Demo' }, admin), 201).id);
const destination = Number(expect(await call('/admin/stations', 'POST', { name: `P11 destination ${suffix}`, city: `P11-D-${suffix}`, address: 'Demo' }, admin), 201).id);
const route = Number(expect(await call('/admin/routes', 'POST', { origin_station_id: origin, destination_station_id: destination, distance_km: 80, duration_min: 90 }, admin), 201).id);
const vehicle = Number(expect(await call('/admin/vehicles', 'POST', { operator_id: operator, plate_number: `P11-${suffix}`, bus_type: 'Demo', total_seats: 1 }, admin), 201).id);
expect(await call('/admin/seat-layouts', 'POST', { vehicle_id: vehicle, seat_code: 'A1', floor: 1, row_no: 1, col_no: 1 }, admin), 201);
const trip = Number(expect(await call('/admin/trips', 'POST', {
  route_id: route, bus_id: vehicle, departure_time: new Date(Date.now() + 3 * 86400000).toISOString(), base_price: 100000,
}, admin), 201).id);
const email = `p11-driver-${suffix}@example.test`;
const temporary = `Temp!${randomBytes(18).toString('base64url')}Aa1`;
const password = `Final!${randomBytes(18).toString('base64url')}Aa1`;
const driver = expect(await call('/admin/accounts', 'POST', { email, temporary_password: temporary, role: 'DRIVER' }, admin), 201);
const firstToken = expect(await call('/auth/login', 'POST', { email, password: temporary }), 200).token;
expect(await call('/auth/change-password', 'POST', { current_password: temporary, new_password: password }, firstToken), 204);
const driverToken = expect(await call('/auth/login', 'POST', { email, password }), 200).token;
await until(() => call('/drivers/me', 'GET', undefined, driverToken), r => r.status === 200, 'driver projection');
expect(await call(`/admin/drivers/${driver.id}/operator`, 'PATCH', { operator_id: operator }, admin), 200);
expect(await call(`/admin/drivers/${driver.id}/licenses`, 'POST', { license_number: `P11-${suffix}`, license_class: 'D',
  expires_on: new Date(Date.now() + 30 * 86400000).toISOString().slice(0, 10) }, admin), 201);
const employeeEmail = `p11-employee-${suffix}@example.test`;
const employeeTemporary = `Temp!${randomBytes(18).toString('base64url')}Aa1`;
const employeePassword = `Final!${randomBytes(18).toString('base64url')}Aa1`;
const employee = expect(await call('/admin/accounts', 'POST', { email: employeeEmail, temporary_password: employeeTemporary, role: 'EMPLOYEE' }, admin), 201);
const employeeInitial = expect(await call('/auth/login', 'POST', { email: employeeEmail, password: employeeTemporary }), 200).token;
expect(await call('/auth/change-password', 'POST', { current_password: employeeTemporary, new_password: employeePassword }, employeeInitial), 204);
const employeeToken = expect(await call('/auth/login', 'POST', { email: employeeEmail, password: employeePassword }), 200).token;
await until(() => call('/employees/me', 'GET', undefined, employeeToken), r => r.status === 200, 'employee projection');
expect(await call(`/admin/employees/${employee.id}/operator`, 'PATCH', { operator_id: operator }, admin), 200);
const assignResponse = await fetch(gateway + `/admin/trips/${trip}/assignment`, { method: 'PUT', headers: {
  authorization: `Bearer ${admin}`, 'content-type': 'application/json', 'Idempotency-Key': randomUUID(),
}, body: JSON.stringify({ driver_id: driver.id, vehicle_id: vehicle }) });
const assignment = await assignResponse.json();
assert.equal(assignResponse.status, 201, JSON.stringify(assignment));
expect(await call(`/assignments/${assignment.id}/accept`, 'POST', undefined, driverToken), 200);
expect(await call(`/api/tracking/trips/${trip}/start`, 'POST', undefined, admin), 409);
const paidEmail = `p11-paid-${suffix}@example.test`, paidPassword = `User!${randomBytes(18).toString('base64url')}Aa1`;
expect(await call('/auth/register', 'POST', { email: paidEmail, password: paidPassword, full_name: 'Phase 11 Ticket Holder' }), 201);
const paidUser = expect(await call('/auth/login', 'POST', { email: paidEmail, password: paidPassword }), 200).token;
const bookingResponse = await fetch(gateway + '/bookings', { method: 'POST', headers: {
  authorization: `Bearer ${paidUser}`, 'content-type': 'application/json', 'Idempotency-Key': randomUUID(),
}, body: JSON.stringify({ trip_id: trip, seats: [{ seat_code: 'A1', passenger_name: 'Demo Passenger', passenger_phone: '0000000000' }] }) });
const booking = await bookingResponse.json();
assert.equal(bookingResponse.status, 201, JSON.stringify(booking));
const checkout = await checkoutWithRetry(booking.id, paidUser);
expect(await call(checkout.checkout_url + '/confirm', 'POST'), 200);
await until(() => call('/tickets/me', 'GET', undefined, paidUser), r => r.status === 200 && r.data.some(t => Number(t.trip_id) === trip), 'issued ticket');
expect(await call(`/admin/trips/${trip}/boarding/open`, 'POST', undefined, admin), 200);
await until(() => call(`/driver/trips/${trip}`, 'GET', undefined, driverToken), r => r.status === 200 && r.data.trip.status === 'BOARDING', 'boarding state');
expect(await call(`/admin/trips/${trip}/boarding/close`, 'POST', undefined, admin), 200);
await until(() => call(`/driver/trips/${trip}/depart`, 'POST', undefined, driverToken), r => r.status === 200, 'departure');
const first = await until(() => call(`/api/tracking/trips/${trip}/latest`, 'GET', undefined, admin), r => r.status === 200, 'first tracking point');
assert.equal(first.data.isSimulated, true);
if (process.env.PHASE11_PREVIEW_STATE) {
  expect(await call(`/api/tracking/trips/${trip}/pause`, 'POST', undefined, driverToken), 200);
  writeFileSync(process.env.PHASE11_PREVIEW_STATE, JSON.stringify({ tripId: trip, operatorId: operator,
    driverEmail: email, driverPassword: password }), { mode: 0o600 });
  console.log(`Phase 11 paused preview trip ready: ${trip}`);
  process.exit(0);
}
if (process.env.PHASE11_RESTART_STATE) {
  writeFileSync(process.env.PHASE11_RESTART_STATE, JSON.stringify({ tripId: trip, sequence: first.data.sequence,
    driverEmail: email, driverPassword: password }), { mode: 0o600 });
  console.log('Phase 11 restart fixture ready');
  process.exit(0);
}
await hubJoin(admin, trip, true);
await until(() => call(`/api/tracking/trips/${trip}/latest`, 'GET', undefined, paidUser), r => r.status === 200, 'ticket holder tracking access');
await hubJoin(paidUser, trip, true);
expect(await call(`/api/tracking/trips/${trip}/latest`, 'GET', undefined, employeeToken), 200);
await hubJoin(employeeToken, trip, true);
expect(await call(`/admin/employees/${employee.id}/operator`, 'PATCH', { operator_id: otherOperator }, admin), 200);
expect(await call(`/api/tracking/trips/${trip}/latest`, 'GET', undefined, employeeToken), 404);
const userEmail = `p11-user-${suffix}@example.test`, userPassword = `User!${randomBytes(18).toString('base64url')}Aa1`;
expect(await call('/auth/register', 'POST', { email: userEmail, password: userPassword, full_name: 'Phase 11 User' }), 201);
const user = expect(await call('/auth/login', 'POST', { email: userEmail, password: userPassword }), 200).token;
expect(await call(`/api/tracking/trips/${trip}/latest`, 'GET', undefined, user), 404);
await hubJoin(user, trip, false);
expect(await call(`/api/tracking/trips/${trip}/history`, 'GET', undefined, user), 404);
expect(await call(`/api/tracking/trips/${trip}/latest`), 401);
expect(await call(`/api/tracking/trips/${trip}/pause`, 'POST', undefined, admin), 403);
expect(await call(`/api/tracking/trips/${trip}/pause`, 'POST', undefined, paidUser), 403);
const paused = expect(await call(`/api/tracking/trips/${trip}/pause`, 'POST', undefined, driverToken), 200);
assert.equal(paused.status, 'PAUSED');
const before = expect(await call(`/api/tracking/trips/${trip}/progress`, 'GET', undefined, admin), 200).sequence;
await sleep(6500);
assert.equal(expect(await call(`/api/tracking/trips/${trip}/progress`, 'GET', undefined, admin), 200).sequence, before);
expect(await call(`/api/tracking/trips/${trip}/resume`, 'POST', undefined, driverToken), 200);
await until(() => call(`/api/tracking/trips/${trip}/progress`, 'GET', undefined, admin), r => r.status === 200 && r.data.sequence > before, 'resume checkpoint');
expect(await call(`/api/tracking/trips/${trip}/stop`, 'POST', undefined, admin), 200);
expect(await call(`/api/tracking/trips/${trip}/stop`, 'POST', undefined, admin), 200);
expect(await call(`/api/tracking/trips/${trip}/resume`, 'POST', undefined, driverToken), 409);
assert.equal(expect(await call(`/api/tracking/trips/${trip}/progress`, 'GET', undefined, admin), 200).status, 'ENDED');
const actions = expect(await call(`/api/tracking/trips/${trip}/actions`, 'GET', undefined, admin), 200);
for (const role of ['ADMIN', 'DRIVER', 'EMPLOYEE', 'USER']) assert.ok(actions.some(row => row.actor_role === role), `missing ${role} tracking log`);
expect(await call(`/api/tracking/trips/${trip}/actions`, 'GET', undefined, paidUser), 403);
for (let index = 0; index < 5; index++) {
  const event = { id: randomUUID(), source: 'trip', type: 'trip.departed', aggregateId: trip,
    occurredAt: new Date().toISOString(), payload: { trip_id: trip } };
  const response = await fetch('http://tracking-api:3000/internal/events', { method: 'POST', headers: {
    'content-type': 'application/json', 'x-api-key': process.env.INTERNAL_API_KEY,
  }, body: JSON.stringify(event) });
  assert.equal(response.status, 200, await response.text());
}
assert.equal(expect(await call(`/api/tracking/trips/${trip}/progress`, 'GET', undefined, admin), 200).status, 'ENDED');
console.log('Phase 11 start, authorization, simulation, pause, resume, stop and checkpoint passed');
