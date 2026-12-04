import assert from 'node:assert/strict';

const mode = process.argv[2];
const email = process.env.PHASE1_FAULT_EMAIL;
const password = process.env.PHASE1_FAULT_PASSWORD;
assert.ok(email && password, 'Fault test credentials are required');

async function request(path, body) {
  const response = await fetch(`http://gateway:8080${path}`, {
    method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body),
  });
  return { status: response.status, data: await response.json().catch(() => null) };
}

if (mode === 'register') {
  const result = await request('/auth/register', { email, password, full_name: 'Provisioning Fault Test' });
  assert.equal(result.status, 202, JSON.stringify(result.data));
  assert.equal(result.data.status, 'pending_profile');
  console.log('Auth committed account and returned pending_profile while User and broker were unavailable');
} else if (mode === 'verify') {
  let login;
  for (let attempt = 0; attempt < 30; attempt++) {
    login = await request('/auth/login', { email, password });
    if (login.status === 200) break;
    await new Promise(resolve => setTimeout(resolve, 1000));
  }
  assert.equal(login?.status, 200, JSON.stringify(login?.data));
  const profile = await fetch('http://gateway:8080/users/me', { headers: { authorization: `Bearer ${login.data.token}` } });
  assert.equal(profile.status, 200);
  const data = await profile.json();
  assert.equal(data.email, email);
  console.log('Outbox retry provisioned the User profile after recovery; login and ownership passed');
} else {
  throw new Error('Use register or verify');
}
