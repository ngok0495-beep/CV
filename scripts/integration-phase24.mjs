import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';

const gateway = 'http://gateway:8080';
const mailpit = 'http://mailpit:8025';
const email = `phase24-${randomUUID()}@example.test`;
const changedEmail = `phase24-changed-${randomUUID()}@example.test`;
const password = `Synthetic!${randomBytes(18).toString('base64url')}Aa1`;

async function call(path, method = 'GET', body, token) {
  const response = await fetch(`${gateway}${path}`, {
    method,
    headers: { ...(body ? { 'content-type': 'application/json' } : {}),
      ...(token ? { authorization: `Bearer ${token}` } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  });
  return { status: response.status, data: await response.json().catch(() => null) };
}
function expect(result, status) { assert.equal(result.status, status, JSON.stringify(result.data)); return result.data; }

expect(await call('/auth/register', 'POST', { email, password, full_name: 'Synthetic Profile' }), 201);
const token = expect(await call('/auth/login', 'POST', { email, password }), 200).token;
const original = expect(await call('/users/me', 'GET', undefined, token), 200);
assert.equal(original.address, null);
assert.equal(expect(await call('/users/me', 'PATCH', {
  full_name: 'Synthetic Updated', phone: null, address: 'Sample street, Demo City',
}, token), 200).address, 'Sample street, Demo City');
assert.equal(expect(await call('/users/me', 'GET', undefined, token), 200).full_name, 'Synthetic Updated');
expect(await call('/users/me', 'PATCH', { full_name: 'Synthetic Updated', address: 'x'.repeat(301) }, token), 400);
assert.equal(expect(await call('/users/me', 'PATCH', {
  full_name: 'Synthetic Updated', phone: '', address: '',
}, token), 200).address, null);

expect(await call('/auth/request-email-change', 'POST', { email: changedEmail, current_password: 'wrong' }, token), 400);
expect(await call('/auth/request-email-change', 'POST', { email: changedEmail, current_password: password }, token), 202);
let code;
for (let attempt = 0; attempt < 40; attempt++) {
  const messages = await (await fetch(`${mailpit}/api/v1/messages?limit=100`)).json();
  const message = messages.messages?.find(item => item.Subject === 'Confirm your new BusBooking email'
    && JSON.stringify(item.To).includes(changedEmail));
  if (message) {
    const detail = await (await fetch(`${mailpit}/api/v1/message/${message.ID}`)).json();
    code = detail.Text?.match(/token.*?:\s*([A-Za-z0-9_-]{50,})/i)?.[1];
    break;
  }
  await new Promise(resolve => setTimeout(resolve, 100));
}
assert.ok(code, 'Email change verification was not delivered');
expect(await call('/auth/confirm-email-change', 'POST', { token: code }, token), 204);
expect(await call('/auth/confirm-email-change', 'POST', { token: code }, token), 401);
expect(await call('/auth/login', 'POST', { email, password }), 401);
let newToken;
for (let attempt = 0; attempt < 40; attempt++) {
  const login = await call('/auth/login', 'POST', { email: changedEmail, password });
  if (login.status === 200) { newToken = login.data.token; break; }
  await new Promise(resolve => setTimeout(resolve, 150));
}
assert.ok(newToken, 'New email login did not become available');
assert.equal(expect(await call('/users/me', 'GET', undefined, newToken), 200).email, changedEmail);
console.log('Phase 24: profile fields and verified email change passed with synthetic account');
