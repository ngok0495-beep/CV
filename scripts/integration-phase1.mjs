import assert from 'node:assert/strict';
import { createHmac, randomBytes } from 'node:crypto';

const gateway = 'http://gateway:8080';
const mailpit = 'http://mailpit:8025';
const email = `phase1-${Date.now()}@example.test`;
const password = `Demo!${randomBytes(18).toString('base64url')}Aa1`;
const nextPassword = `Next!${randomBytes(18).toString('base64url')}Aa1`;

async function call(path, method = 'GET', body, bearer) {
  const response = await fetch(`${gateway}${path}`, {
    method,
    headers: { ...(body ? { 'content-type': 'application/json' } : {}), ...(bearer ? { authorization: `Bearer ${bearer}` } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  });
  const data = response.status === 204 ? null : await response.json().catch(() => null);
  return { status: response.status, data };
}

const register = await call('/auth/register', 'POST', { email, password, full_name: 'Phase One Test', role: 'ADMIN' });
assert.equal(register.status, 201, JSON.stringify(register.data));
assert.equal(register.data.role, 'USER');
console.log('Public registration cannot create Admin -> USER');

async function mailToken(recipient, subject) {
  for (let attempt = 0; attempt < 20; attempt++) {
    const messages = await (await fetch(`${mailpit}/api/v1/messages?limit=100`)).json();
    const match = messages.messages?.find(m => m.Subject === subject && JSON.stringify(m.To).includes(recipient));
    if (match) {
      const detail = await (await fetch(`${mailpit}/api/v1/message/${match.ID}`)).json();
      const token = detail.Text?.match(/token.*?:\s*([A-Za-z0-9_-]{50,})/i)?.[1];
      assert.ok(token, 'mail token missing');
      return token;
    }
    await new Promise(resolve => setTimeout(resolve, 100));
  }
  assert.fail(`Mail not delivered: ${subject}`);
}

const verify = await mailToken(email, 'Verify your BusBooking email');
assert.equal((await call('/auth/verify-email', 'POST', { token: verify })).status, 204);
assert.equal((await call('/auth/verify-email', 'POST', { token: verify })).status, 400);
console.log('Email verification token is single use');

const login = await call('/auth/login', 'POST', { email, password });
assert.equal(login.status, 200, JSON.stringify(login.data));
assert.ok(login.data.refresh_token);
assert.equal(login.data.expires_in, 3600);
const initialExpiry = JSON.parse(Buffer.from(login.data.token.split('.')[1], 'base64url').toString()).exp;
assert.equal((await call('/auth/me', 'GET', undefined, login.data.token)).data.email_confirmed, true);
const own = await call('/users/me', 'GET', undefined, login.data.token);
assert.equal(own.status, 200);
assert.equal(String(own.data.id), String(register.data.id));
assert.equal((await call('/users/me', 'PATCH', { full_name: 'Phase One Updated', phone: null }, login.data.token)).status, 200);

if (process.env.JWT_SECRET) {
  const signed = payload => {
    const header = Buffer.from(JSON.stringify({ alg: 'HS256', typ: 'JWT' })).toString('base64url');
    const claims = Buffer.from(JSON.stringify(payload)).toString('base64url');
    const signature = createHmac('sha256', process.env.JWT_SECRET).update(`${header}.${claims}`).digest('base64url');
    return `${header}.${claims}.${signature}`;
  };
  const claims = {
    iss: process.env.JWT_ISSUER ?? 'bus-auth', aud: process.env.JWT_AUDIENCE ?? 'bus-api',
    sub: String(register.data.id), role: 'USER', sid: '00000000-0000-0000-0000-000000000001',
    iat: Math.floor(Date.now() / 1000) - 600,
  };
  const expired = signed({ ...claims, exp: Math.floor(Date.now() / 1000) - 180 });
  const wrongAudience = signed({ ...claims, aud: 'wrong-audience', exp: Math.floor(Date.now() / 1000) + 300 });
  assert.equal((await call('/auth/me', 'GET', undefined, expired)).status, 401);
  assert.equal((await call('/users/me', 'GET', undefined, expired)).status, 401);
  assert.equal((await call('/auth/me', 'GET', undefined, wrongAudience)).status, 401);
  console.log('Expired and wrong-audience JWTs are rejected');
}

const otherEmail = `phase1-other-${Date.now()}@example.test`;
const other = await call('/auth/register', 'POST', { email: otherEmail, password, full_name: 'Other User' });
assert.equal(other.status, 201);
assert.equal((await call(`/users/${other.data.id}`, 'GET', undefined, login.data.token)).status, 403);
assert.equal((await call('/users', 'GET', undefined, login.data.token)).status, 403);
assert.equal((await call('/admin/users', 'GET', undefined, login.data.token)).status, 403);
console.log('User can update own profile but cannot read another profile or list users');

const rotated = await call('/auth/refresh', 'POST', { refresh_token: login.data.refresh_token });
assert.equal(rotated.status, 200, JSON.stringify(rotated.data));
assert.notEqual(rotated.data.refresh_token, login.data.refresh_token);
const rotatedExpiry = JSON.parse(Buffer.from(rotated.data.token.split('.')[1], 'base64url').toString()).exp;
assert.equal(rotatedExpiry, initialExpiry, 'refresh must preserve the original one-hour deadline');
assert.ok(rotated.data.expires_in > 0 && rotated.data.expires_in <= 3600);
assert.equal((await call('/auth/refresh', 'POST', { refresh_token: login.data.refresh_token })).status, 401);
assert.equal((await call('/auth/refresh', 'POST', { refresh_token: rotated.data.refresh_token })).status, 401);
assert.equal((await call('/auth/me', 'GET', undefined, rotated.data.token)).status, 401);
console.log('Refresh replay revokes the token family');

const fresh = await call('/auth/login', 'POST', { email, password });
assert.equal(fresh.status, 200);
assert.equal((await call('/auth/logout-all', 'POST', undefined, fresh.data.token)).status, 204);
assert.equal((await call('/auth/me', 'GET', undefined, fresh.data.token)).status, 401);
assert.equal((await call('/auth/refresh', 'POST', { refresh_token: fresh.data.refresh_token })).status, 401);
console.log('Logout-all revokes active Auth sessions');

const single = await call('/auth/login', 'POST', { email, password });
assert.equal(single.status, 200);
assert.equal((await call('/auth/logout', 'POST', { refresh_token: single.data.refresh_token })).status, 204);
assert.equal((await call('/auth/refresh', 'POST', { refresh_token: single.data.refresh_token })).status, 401);
assert.equal((await call('/auth/me', 'GET', undefined, single.data.token)).status, 401);
console.log('Logout revokes one token family');

assert.equal((await call('/auth/forgot-password', 'POST', { email })).status, 202);
assert.equal((await call('/auth/forgot-password', 'POST', { email: 'missing@example.test' })).status, 202);
const reset = await mailToken(email, 'Reset your BusBooking password');
assert.equal((await call('/auth/reset-password', 'POST', { token: reset, new_password: nextPassword })).status, 204);
assert.equal((await call('/auth/reset-password', 'POST', { token: reset, new_password: nextPassword })).status, 400);
assert.equal((await call('/auth/login', 'POST', { email, password })).status, 401);
const afterReset = await call('/auth/login', 'POST', { email, password: nextPassword });
assert.equal(afterReset.status, 200);
console.log('Reset token is single use; old password rejected');

if (process.env.ADMIN_SEED_EMAIL && process.env.ADMIN_SEED_PASSWORD) {
  const admin = await call('/auth/login', 'POST', { email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD });
  assert.equal(admin.status, 200, JSON.stringify(admin.data));
  const adminMe = await call('/auth/me', 'GET', undefined, admin.data.token);
  assert.equal(adminMe.data.role, 'ADMIN');
  assert.equal((await call('/users', 'GET', undefined, admin.data.token)).status, 200);
  assert.equal((await call('/admin/users', 'GET', undefined, admin.data.token)).status, 200);

  for (const role of ['DRIVER', 'EMPLOYEE']) {
    const staffEmail = `phase1-${role.toLowerCase()}-${Date.now()}@example.test`;
    const temporaryPassword = `Temp!${randomBytes(18).toString('base64url')}Aa1`;
    const permanentPassword = `Final!${randomBytes(18).toString('base64url')}Aa1`;
    const staff = await call('/admin/accounts', 'POST', {
      email: staffEmail, temporary_password: temporaryPassword, role,
    }, admin.data.token);
    assert.equal(staff.status, 201, JSON.stringify(staff.data));
    assert.equal(staff.data.role, role);
    assert.equal((await call('/admin/accounts', 'POST', {
      email: `blocked-${Date.now()}@example.test`, temporary_password: temporaryPassword, role,
    }, login.data.token)).status, 403);
    const staffLogin = await call('/auth/login', 'POST', { email: staffEmail, password: temporaryPassword });
    assert.equal(staffLogin.status, 200, JSON.stringify(staffLogin.data));
    assert.equal((await call('/auth/me', 'GET', undefined, staffLogin.data.token)).data.must_change_password, true);
    assert.equal((await call('/users', 'GET', undefined, staffLogin.data.token)).status, 403);
    assert.equal((await call('/auth/change-password', 'POST', {
      current_password: temporaryPassword, new_password: permanentPassword,
    }, staffLogin.data.token)).status, 204);
    assert.equal((await call('/auth/me', 'GET', undefined, staffLogin.data.token)).status, 401);
    const changedLogin = await call('/auth/login', 'POST', { email: staffEmail, password: permanentPassword });
    assert.equal(changedLogin.status, 200);
    assert.equal((await call('/auth/me', 'GET', undefined, changedLogin.data.token)).data.must_change_password, false);
    assert.equal((await call(`/admin/accounts/${staff.data.id}/status`, 'PATCH', { is_active: false }, admin.data.token)).status, 200);
    assert.equal((await call('/auth/login', 'POST', { email: staffEmail, password: permanentPassword })).status, 401);
    assert.equal((await call('/auth/refresh', 'POST', { refresh_token: changedLogin.data.refresh_token })).status, 401);
    assert.equal((await call('/auth/me', 'GET', undefined, changedLogin.data.token)).status, 401);
  }
  assert.equal((await call(`/admin/accounts/${register.data.id}/status`, 'PATCH', { is_active: false }, admin.data.token)).status, 200);
  assert.equal((await call('/users/me', 'GET', undefined, afterReset.data.token)).status, 401);
  assert.equal((await call('/auth/me', 'GET', undefined, afterReset.data.token)).status, 401);
  assert.equal((await call(`/admin/accounts/${register.data.id}/status`, 'PATCH', { is_active: true }, admin.data.token)).status, 200);
  assert.equal((await call('/auth/login', 'POST', { email, password: nextPassword })).status, 200);
  console.log('Admin provisions Driver/Employee; temporary passwords change; disabled accounts lose sessions');
}

console.log('Phase 1 User/Auth integration checks passed');
