import assert from 'node:assert/strict';
import { randomBytes } from 'node:crypto';

const apiKey = process.env.INTERNAL_API_KEY;
assert.ok(apiKey, 'INTERNAL_API_KEY is required');

async function request(base, path, options = {}) {
  const response = await fetch(`http://${base}${path}`, options);
  return { response, body: await response.text() };
}

for (const service of ['auth', 'user', 'catalog', 'trip', 'booking', 'payment', 'notification']) {
  const { response, body } = await request(`${service}-api:3000`, '/health');
  assert.equal(response.status, 200, `${service} health: ${body}`);
  assert.equal(JSON.parse(body).database, 'ok', `${service} database check`);
  console.log(`${service}-api /health -> 200, database ok`);
}

{
  const { response } = await request('gateway:8080', '/health');
  assert.equal(response.status, 200, 'gateway health');
  console.log('gateway /health -> 200');
}

async function createCatalog(resource, body) {
  const result = await request('catalog-api:3000', `/${resource}`, {
    method: 'POST',
    headers: { 'content-type': 'application/json', 'x-api-key': apiKey },
    body: JSON.stringify(body),
  });
  assert.equal(result.response.status, 201, `${resource} create: ${result.body}`);
  return JSON.parse(result.body);
}

const suffix = Date.now().toString();
const origin = await createCatalog('stations', {
  name: `Phase 0 origin ${suffix}`, city: 'Ha Noi', address: 'Phase 0 test origin',
});
const destination = await createCatalog('stations', {
  name: `Phase 0 destination ${suffix}`, city: 'Hai Phong', address: 'Phase 0 test destination',
});
const route = await createCatalog('routes', {
  origin_station_id: origin.id,
  destination_station_id: destination.id,
  distance_km: 120,
  duration_min: 150,
});

const email = `phase0-${suffix}@example.test`;
const password = randomBytes(24).toString('hex');
{
  const registration = await request('gateway:8080', '/auth/register', {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ email, password, full_name: 'Phase 0 Test' }),
  });
  assert.equal(registration.response.status, 201, `Gateway registration: ${registration.body}`);
  const profileId = JSON.parse(registration.body).id;
  const login = await request('gateway:8080', '/auth/login', {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ email, password }),
  });
  assert.equal(login.response.status, 200, `Gateway login: ${login.body}`);
  const token = JSON.parse(login.body).token;
  assert.ok(token, 'login token');
  for (const path of ['/auth/me', '/api/locations', `/users/${profileId}`]) {
    const result = await request('gateway:8080', path, {
      headers: { authorization: `Bearer ${token}` },
    });
    assert.equal(result.response.status, 200, `Gateway GET ${path}: ${result.body}`);
  }
  const users = await request('gateway:8080', '/users', {
    headers: { authorization: `Bearer ${token}` },
  });
  assert.equal(users.response.status, 403, 'Customer cannot list users');
  console.log('Gateway REST register, login, me, locations, own profile -> 201/200; user list -> 403');
}

const rpcPath = `/internal/grpc/routes/${route.id}`;
{
  const { response } = await request('trip-api:3000', rpcPath);
  assert.equal(response.status, 401, 'Trip sample endpoint requires service key');
}
{
  const { response, body } = await request('trip-api:3000', rpcPath, {
    headers: { 'x-api-key': apiKey },
  });
  assert.equal(response.status, 200, `Trip to Catalog gRPC: ${body}`);
  const snapshot = JSON.parse(body);
  assert.equal(snapshot.routeId, String(route.id));
  assert.equal(snapshot.originCity, 'Ha Noi');
  assert.equal(snapshot.destinationCity, 'Hai Phong');
  assert.equal(snapshot.durationMinutes, 150);
  assert.equal(snapshot.distanceKm, '120.00');
  assert.ok(snapshot.version >= 1, 'route snapshot has a persisted version');
  console.log(`Trip -> Catalog gRPC RouteQuery(${route.id}) -> 200, snapshot verified`);
}
{
  const { response } = await request('gateway:8080', rpcPath, {
    headers: { 'x-api-key': apiKey },
  });
  assert.equal(response.status, 404, 'Gateway must not expose internal RPC trigger');
  console.log('gateway /internal/grpc/routes/{id} -> 404');
}

console.log('Phase 0 container integration checks passed.');
