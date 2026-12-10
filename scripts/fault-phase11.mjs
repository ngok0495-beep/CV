import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const fixture = JSON.parse(readFileSync(process.env.PHASE11_RESTART_STATE, 'utf8'));
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
async function call(path, method = 'GET', token, body) {
  const response = await fetch('http://gateway:8080' + path, { method, headers: {
    ...(token ? { authorization: `Bearer ${token}` } : {}),
    ...(body ? { 'content-type': 'application/json' } : {}),
  }, body: body ? JSON.stringify(body) : undefined });
  return { status: response.status, data: await response.json().catch(() => null) };
}
const login = await call('/auth/login', 'POST', undefined, {
  email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
});
assert.equal(login.status, 200);
const admin = login.data.token;
if (process.env.MODE === 'broker-outage') {
  const driverLogin = await call('/auth/login', 'POST', undefined, { email: fixture.driverEmail, password: fixture.driverPassword });
  assert.equal(driverLogin.status, 200);
  const completed = await call(`/driver/trips/${fixture.tripId}/complete`, 'POST', driverLogin.data.token);
  assert.equal(completed.status, 200, JSON.stringify(completed.data));
  console.log('Trip completed while RabbitMQ is unavailable');
  process.exit(0);
}
let progress;
for (let attempt = 0; attempt < 30; attempt++) {
  progress = await call(`/api/tracking/trips/${fixture.tripId}/progress`, 'GET', admin);
  if (progress.status === 200 && Number(progress.data.sequence) > Number(fixture.sequence)) break;
  await sleep(500);
}
assert.equal(progress.status, 200);
assert.ok(Number(progress.data.sequence) > Number(fixture.sequence), 'worker did not resume from checkpoint');
const driverLogin = await call('/auth/login', 'POST', undefined, { email: fixture.driverEmail, password: fixture.driverPassword });
assert.equal(driverLogin.status, 200);
const completed = await call(`/driver/trips/${fixture.tripId}/complete`, 'POST', driverLogin.data.token);
assert.equal(completed.status, 200, JSON.stringify(completed.data));
let released = false;
for (let attempt = 0; attempt < 30; attempt++) {
  if ((await call(`/admin/trips/${fixture.tripId}/assignment`, 'GET', admin)).status === 404) { released = true; break; }
  await sleep(500);
}
assert.equal(released, true, 'Dispatch reservation was not released');
for (let attempt = 0; attempt < 30; attempt++) {
  progress = await call(`/api/tracking/trips/${fixture.tripId}/progress`, 'GET', admin);
  if (progress.status === 200 && progress.data.status === 'ENDED') break;
  await sleep(500);
}
assert.equal(progress.data.status, 'ENDED');
const endedSequence = progress.data.sequence;
await sleep(5500);
progress = await call(`/api/tracking/trips/${fixture.tripId}/progress`, 'GET', admin);
assert.equal(progress.data.sequence, endedSequence);
assert.equal((await call(`/api/tracking/trips/${fixture.tripId}/resume`, 'POST', driverLogin.data.token)).status, 404);
console.log('Phase 11 worker restart and TripCompleted stop passed');
