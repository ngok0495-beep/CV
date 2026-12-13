import assert from 'node:assert/strict';
import { randomBytes } from 'node:crypto';

const base = process.env.BASE_URL ?? 'http://nginx:8080';
async function request(path, method = 'GET', body, token, extra = {}) {
  return fetch(base + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}), ...extra,
  }, body: body ? JSON.stringify(body) : undefined });
}
for (const path of ['/internal/events', '/internal/metrics/auth-session', '/internal/metrics/messaging', '/metrics', '/swagger', '/grpc', '/rabbitmq', '/grafana', '/prometheus', '/postgres', '/redis', '/mailpit']) {
  const response = await request(path);
  assert.equal(response.status, 404, `${path} was publicly reachable`);
}
const unauthenticated = await request('/admin/reports/revenue');
assert.equal(unauthenticated.status, 401);
const suffix = randomBytes(6).toString('hex');
const email = `phase14-security-${suffix}@example.test`;
const password = `Security!${randomBytes(18).toString('base64url')}Aa1`;
assert.equal((await request('/auth/register', 'POST', { email, password, full_name: 'Synthetic Security Test' })).status, 201);
const login = await request('/auth/login', 'POST', { email, password });
assert.equal(login.status, 200);
const { token } = await login.json();
assert.equal((await request('/admin/reports/revenue', 'GET', undefined, token)).status, 403);
const origin = 'https://untrusted.example.test';
const preflight = await request('/auth/refresh', 'OPTIONS', undefined, undefined, {
  origin, 'access-control-request-method': 'POST', 'access-control-request-headers': 'authorization',
});
assert.notEqual(preflight.headers.get('access-control-allow-origin'), origin);
const csrf = await request('/auth/refresh', 'POST', { refresh_token: 'not-a-session' }, undefined, { origin });
assert.ok([400, 401].includes(csrf.status), `Cross-origin refresh: ${csrf.status}`);
assert.notEqual(csrf.headers.get('access-control-allow-origin'), origin);
let limited = false;
for (let attempt = 0; attempt < 65; attempt++) {
  const response = await request('/auth/forgot-password', 'POST', { email: `unknown-${suffix}@example.test` });
  if (response.status === 429) { limited = true; break; }
  assert.equal(response.status, 202);
}
assert.ok(limited, 'Auth route did not rate-limit 65 attempts');
console.log('Phase 14 public boundary, role authorization, cross-origin refresh and 60/min auth rate limit passed.');
