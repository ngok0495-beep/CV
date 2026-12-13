import assert from 'node:assert/strict';

const base = process.env.SERVICE_BASE ?? 'http://driver-api:3000';
const profilePath = process.env.PROFILE_PATH ?? '/drivers/me';
async function profile() {
  const response = await fetch(base + profilePath, {
    headers: { authorization: `Bearer ${process.env.SESSION_TOKEN}` },
  });
  return response.status;
}
async function metrics(key = process.env.INTERNAL_API_KEY) {
  const response = await fetch(base + '/internal/metrics/auth-session', {
    headers: key ? { 'x-api-key': key } : {},
  });
  return { status: response.status, body: response.ok ? await response.json() : null };
}
assert.equal((await metrics()).status, 200);
assert.equal((await metrics('invalid')).status, 401);
if (process.env.MODE === 'outage') {
  for (let attempt = 0; attempt < 7; attempt++)
    assert.equal(await profile(), 401, `Auth outage attempt ${attempt + 1}`);
  const { body } = await metrics();
  assert.equal(body.state, 'OPEN');
  assert.ok(body.total_failures >= 5 && body.short_circuits >= 1, JSON.stringify(body));
  console.log(`Auth outage stayed fail-closed; circuit opened after ${body.total_failures} failures and short-circuited ${body.short_circuits} request(s).`);
} else if (process.env.MODE === 'recover') {
  assert.equal(await profile(), 200, 'Auth session did not recover');
  const { body } = await metrics();
  assert.equal(body.state, 'CLOSED');
  assert.equal(body.consecutive_failures, 0);
  console.log('Auth session circuit closed after the upstream recovered.');
} else throw new Error('MODE must be outage or recover');
