import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const credentials = JSON.parse(readFileSync(fileURLToPath(new URL('./.role-demo-credentials.json', import.meta.url)), 'utf8'));
const base = 'http://127.0.0.1:8080';
const suffix = randomBytes(5).toString('hex');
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
const admin = expect(await call('/auth/login', 'POST', credentials.ADMIN), 200).token;
const operatorId = Number(expect(await call('/admin/operators', 'POST', { name: `Replacement test ${suffix}` }, admin), 201).id);
async function station(label) {
  return Number(expect(await call('/admin/stations', 'POST', {
    name: `${label} ${suffix}`, city: `${label}-${suffix}`, address: 'Synthetic test'
  }, admin), 201).id);
}
const origin = await station('Origin'), destination = await station('Destination');
const routeId = Number(expect(await call('/admin/routes', 'POST', {
  origin_station_id: origin, destination_station_id: destination, distance_km: 80, duration_min: 90
}, admin), 201).id);
const vehicleId = Number(expect(await call('/admin/vehicles', 'POST', {
  operator_id: operatorId, plate_number: `RPL-${suffix}`, bus_type: 'Demo', total_seats: 1
}, admin), 201).id);
expect(await call('/admin/seat-layouts', 'POST', {
  vehicle_id: vehicleId, seat_code: 'A1', floor: 1, row_no: 1, col_no: 1
}, admin), 201);
const tripId = Number(expect(await call('/admin/trips', 'POST', {
  route_id: routeId, bus_id: vehicleId, departure_time: new Date(Date.now() + 3 * 86400000).toISOString(), base_price: 100000
}, admin), 201).id);
async function driver(label) {
  const email = `replacement-${label}-${suffix}@example.test`;
  const temporary = `Temp!${randomBytes(20).toString('base64url')}Aa1`;
  const password = `Final!${randomBytes(20).toString('base64url')}Aa1`;
  const account = expect(await call('/admin/accounts', 'POST', {
    email, temporary_password: temporary, role: 'DRIVER'
  }, admin), 201);
  const initial = expect(await call('/auth/login', 'POST', { email, password: temporary }), 200).token;
  expect(await call('/auth/change-password', 'POST', {
    current_password: temporary, new_password: password
  }, initial), 204);
  const token = expect(await call('/auth/login', 'POST', { email, password }), 200).token;
  await poll(() => call('/drivers/me', 'GET', undefined, token), result => result.status === 200, 'driver profile');
  expect(await call(`/admin/drivers/${account.id}/operator`, 'PATCH', { operator_id: operatorId }, admin), 200);
  expect(await call(`/admin/drivers/${account.id}/licenses`, 'POST', {
    license_number: `RPL-${label}-${suffix}`, license_class: 'D',
    expires_on: new Date(Date.now() + 30 * 86400000).toISOString().slice(0, 10)
  }, admin), 201);
  return { id: Number(account.id), token };
}
const first = await driver('first'), second = await driver('second');
const assignment = expect(await call(`/admin/trips/${tripId}/assignment`, 'PUT', {
  driver_id: first.id, vehicle_id: vehicleId
}, admin, randomUUID()), 201);
expect(await call(`/assignments/${assignment.id}/accept`, 'POST', undefined, first.token), 200);
await poll(() => call(`/trips/${tripId}/seats`), result => result.status === 200, 'sale opening after first acceptance');
const replacement = expect(await call(`/admin/trips/${tripId}/assignment/replace`, 'POST', {
  driver_id: second.id
}, admin, randomUUID()), 201);
await poll(() => call(`/trips/${tripId}/seats`), result => result.status === 404, 'sale closing during replacement');
expect(await call(`/assignments/${assignment.id}/accept`, 'POST', undefined, first.token), 409);
expect(await call(`/assignments/${replacement.id}/accept`, 'POST', undefined, second.token), 200);
await poll(() => call(`/trips/${tripId}/seats`), result => result.status === 200, 'sale reopening after replacement acceptance');
console.log(`Driver replacement passed: trip #${tripId}, assignment #${assignment.id} -> #${replacement.id}.`);
