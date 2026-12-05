import assert from 'node:assert/strict';

const gateway = 'http://gateway:8080';
const mode = process.argv[2];
async function call(path, method = 'GET', body, token) {
  const response = await fetch(gateway + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}),
  }, body: body ? JSON.stringify(body) : undefined });
  return { status: response.status, data: await response.json().catch(() => null) };
}
const login = await call('/auth/login', 'POST', { email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD });
assert.equal(login.status, 200, JSON.stringify(login.data));
const admin = login.data.token;
if (mode === 'prepare') {
  const response = await call('/admin/accounts', 'POST', {
    email: process.env.PHASE7_FAULT_EMAIL, temporary_password: process.env.PHASE7_FAULT_PASSWORD, role: 'DRIVER',
  }, admin);
  assert.equal(response.status, 201, JSON.stringify(response.data));
  console.log('Driver account committed while Driver service is down');
} else if (mode === 'verify') {
  let found = false;
  for (let n = 0; n < 40; n++) {
    const response = await call('/admin/drivers', 'GET', undefined, admin);
    if (response.status === 200 && response.data.some(row => row.email === process.env.PHASE7_FAULT_EMAIL)) { found = true; break; }
    if (response.status !== 200 && response.status !== 502 && response.status !== 503)
      assert.equal(response.status, 200, JSON.stringify(response.data));
    await new Promise(resolve => setTimeout(resolve, 500));
  }
  assert.equal(found, true, 'Driver profile did not replay from Auth outbox');
  console.log('Driver profile replayed after outage');
} else throw new Error('Unknown mode');
