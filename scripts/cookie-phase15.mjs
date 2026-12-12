import assert from 'node:assert/strict';

const base = process.env.BASE_URL ?? 'http://nginx:8080';
async function login(extra = {}) {
  const response = await fetch(base + '/auth/login', { method: 'POST', headers: {
    'content-type': 'application/json', ...extra,
  }, body: JSON.stringify({ email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD }) });
  assert.equal(response.status, 200);
  return { data: await response.json(), cookie: response.headers.get('set-cookie') ?? '' };
}
const local = await login();
assert.ok(local.data.refresh_token && !local.cookie, 'Local HTTP compatibility changed');
const https = await login({ 'x-forwarded-proto': 'https' });
assert.ok(https.data.token && !Object.hasOwn(https.data, 'refresh_token'));
assert.match(https.cookie, /^__Host-bus-refresh=/);
for (const flag of [/;\s*secure/i, /;\s*httponly/i, /;\s*samesite=strict/i])
  assert.match(https.cookie, flag);
const refresh = await fetch(base + '/auth/refresh', { method: 'POST', headers: {
  'content-type': 'application/json', 'x-forwarded-proto': 'https',
  cookie: https.cookie.split(';')[0],
}, body: '{}' });
assert.equal(refresh.status, 200);
const rotated = await refresh.json();
assert.ok(rotated.token && !Object.hasOwn(rotated, 'refresh_token'));
assert.match(refresh.headers.get('set-cookie') ?? '', /^__Host-bus-refresh=/);
console.log('Phase 15 HTTP compatibility and HTTPS Secure/HttpOnly/SameSite refresh rotation passed.');
