import assert from 'node:assert/strict';

const gateway = 'http://gateway:8080';
const mode = process.argv[2];
const trip = process.env.PHASE8_FAULT_TRIP_ID;
const body = { driver_id: Number(process.env.PHASE8_FAULT_DRIVER_ID), vehicle_id: Number(process.env.PHASE8_FAULT_VEHICLE_ID) };
assert.ok(trip && body.driver_id > 0 && body.vehicle_id > 0 && process.env.PHASE8_FAULT_KEY);
async function call(path, method, payload, token, key) {
  const response = await fetch(gateway + path, { method, headers: {
    ...(payload ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}),
    ...(key ? { 'Idempotency-Key': key } : {}),
  }, body: payload ? JSON.stringify(payload) : undefined });
  return { status: response.status, data: await response.json().catch(() => null) };
}
const admin = await call('/auth/login', 'POST', { email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD });
assert.equal(admin.status, 200, JSON.stringify(admin.data));
const path = `/admin/trips/${trip}/assignment`;
let result = await call(path, 'PUT', body, admin.data.token, process.env.PHASE8_FAULT_KEY);
if (mode === 'outage') {
  assert.equal(result.status, 503, JSON.stringify(result.data));
  assert.equal((await call(path, 'GET', undefined, admin.data.token)).status, 404);
  console.log('Driver gRPC outage fails closed without assignment');
} else if (mode === 'recover') {
  for (let n = 0; n < 30 && result.status === 503; n++) {
    await new Promise(resolve => setTimeout(resolve, 500));
    result = await call(path, 'PUT', body, admin.data.token, process.env.PHASE8_FAULT_KEY);
  }
  assert.equal(result.status, 201, JSON.stringify(result.data));
  assert.equal((await call(path, 'PUT', body, admin.data.token, process.env.PHASE8_FAULT_KEY)).status, 200);
  console.log('Assignment succeeds and replays after Driver gRPC recovery');
} else throw new Error('Unknown mode');
