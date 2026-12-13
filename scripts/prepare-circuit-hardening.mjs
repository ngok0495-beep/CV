import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';
import { writeFile } from 'node:fs/promises';

const email = `hardening-${randomUUID()}@example.test`;
const password = `Hardening!${randomBytes(20).toString('base64url')}Aa1`;
async function call(path, method = 'GET', body, token) {
  const response = await fetch('http://gateway:8080' + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}),
  }, body: body ? JSON.stringify(body) : undefined });
  return { status: response.status, body: await response.json().catch(() => null) };
}
assert.equal((await call('/auth/register', 'POST', { email, password, full_name: 'Synthetic Hardening User' })).status, 201);
const login = await call('/auth/login', 'POST', { email, password });
assert.equal(login.status, 200);
let ready = false;
for (let attempt = 0; attempt < 30; attempt++) {
  if ((await call('/users/me', 'GET', undefined, login.body.token)).status === 200) { ready = true; break; }
  await new Promise(resolve => setTimeout(resolve, 300));
}
assert.ok(ready, 'Synthetic User profile did not become ready');
await writeFile(process.env.CIRCUIT_TOKEN_FILE ?? '/state/token', login.body.token, { mode: 0o600 });
console.log('Synthetic User session is ready for Auth outage test.');
