import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const fixture = JSON.parse(readFileSync(process.env.PHASE9_FAULT_STATE, 'utf8'));
async function call(path, method = 'GET', body, token) {
  const response = await fetch('http://gateway:8080' + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}),
  }, body: body ? JSON.stringify(body) : undefined });
  return { status: response.status, data: await response.json().catch(() => null) };
}
const login = await call('/auth/login', 'POST', { email: fixture.email, password: fixture.password });
assert.equal(login.status, 200, JSON.stringify(login.data));
const token = login.data.token;
if (process.env.MODE === 'outage') {
  const accepted = await call(`/assignments/${fixture.assignmentId}/accept`, 'POST', undefined, token);
  assert.equal(accepted.status, 200, JSON.stringify(accepted.data));
  const duplicate = await call(`/assignments/${fixture.assignmentId}/accept`, 'POST', undefined, token);
  assert.equal(duplicate.status, 200, JSON.stringify(duplicate.data));
  console.log('Phase 9 Dispatch accepted assignment while Trip was offline');
} else {
  const detail = await call(`/driver/trips/${fixture.tripId}`, 'GET', undefined, token);
  assert.equal(detail.status, 200, JSON.stringify(detail.data));
  assert.equal(detail.data.assignment.status, 'ACCEPTED');
  console.log('Phase 9 Driver trip detail recovered after Trip restart');
}
