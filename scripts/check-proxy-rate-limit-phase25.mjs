import assert from 'node:assert/strict';

const base = 'http://nginx:8080';
async function login(email, password, claimedIp) {
  return fetch(`${base}/auth/login`, { method: 'POST',
    headers: { 'content-type': 'application/json', 'X-Client-IP': claimedIp },
    body: JSON.stringify({ email, password }) });
}

if (process.argv[2] === 'flood') {
  let limited = false;
  for (let attempt = 0; attempt < 65; attempt++) {
    const response = await login('nonexistent-phase25@example.test', 'wrong-password', '198.51.100.7');
    if (response.status === 429) { limited = true; break; }
    assert.equal(response.status, 401, `Unexpected bad-login response on attempt ${attempt + 1}`);
  }
  assert.ok(limited, 'The first client did not reach its login limit');
  assert.equal((await login('nonexistent-phase25@example.test', 'wrong-password', '198.51.100.8')).status,
    429, 'A forged client-IP header bypassed the limit');
  console.log('READY: first Nginx client is limited even after changing its claimed IP.');
  await new Promise(resolve => setTimeout(resolve, 60000));
} else if (process.argv[2] === 'probe') {
  assert.ok(process.env.ADMIN_SEED_EMAIL && process.env.ADMIN_SEED_PASSWORD);
  const response = await login(process.env.ADMIN_SEED_EMAIL, process.env.ADMIN_SEED_PASSWORD, '198.51.100.8');
  assert.equal(response.status, 200, `Second Nginx client was blocked: ${response.status}`);
  console.log('Phase 25 separate client retained login access after the first client reached 429.');
} else throw new Error('Use flood or probe');
