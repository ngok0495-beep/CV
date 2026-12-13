import assert from 'node:assert/strict';
import { randomBytes } from 'node:crypto';

const gateway = 'http://gateway:8080';
const fleet = 'http://fleet-api:3000';
const examples = [
  { from: 'Hà Nội', to: 'Hải Phòng', distance: 120, minutes: 130, price: 180000 },
  { from: 'Đà Nẵng', to: 'Huế', distance: 105, minutes: 150, price: 150000 },
  { from: 'TP. Hồ Chí Minh', to: 'Vũng Tàu', distance: 100, minutes: 145, price: 190000 },
];
async function call(base, path, method = 'GET', body, token, internal = false) {
  const response = await fetch(base + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}),
    ...(internal ? { 'x-api-key': process.env.INTERNAL_API_KEY } : {}),
  }, body: body ? JSON.stringify(body) : undefined });
  const data = await response.json().catch(() => null);
  assert.ok(response.ok, `${path}: HTTP ${response.status} ${JSON.stringify(data)}`);
  return data;
}
const existing = await call(gateway, '/trips/locations');
const missing = examples.filter(item => !existing.some(route => route.origin_city === item.from && route.destination_city === item.to));
if (missing.length === 0) { console.log('Human-readable synthetic demo routes already exist.'); process.exit(0); }
const admin = (await call(gateway, '/auth/login', 'POST', {
  email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
})).token;
const suffix = randomBytes(5).toString('hex');
const operator = await call(gateway, '/admin/operators', 'POST', { name: `BusBooking Demo ${suffix}` }, admin);
const bus = await call(fleet, '/buses', 'POST', {
  operator_id: Number(operator.id), plate_number: `DEMO-${suffix}`, bus_type: 'Demo 20 chỗ', total_seats: 20,
}, undefined, true);
for (let index = 1; index <= 20; index++)
  await call(fleet, '/seat_templates', 'POST', {
    bus_id: Number(bus.id), seat_code: `A${index}`, floor: 1,
    row_no: Math.ceil(index / 4), col_no: ((index - 1) % 4) + 1,
  }, undefined, true);
for (const [index, item] of missing.entries()) {
  const origin = await call(gateway, '/admin/stations', 'POST', {
    name: `Bến ${item.from}`, city: item.from, address: 'Địa điểm mô phỏng',
  }, admin);
  const destination = await call(gateway, '/admin/stations', 'POST', {
    name: `Bến ${item.to}`, city: item.to, address: 'Địa điểm mô phỏng',
  }, admin);
  const route = await call(gateway, '/admin/routes', 'POST', {
    origin_station_id: Number(origin.id), destination_station_id: Number(destination.id),
    distance_km: item.distance, duration_min: item.minutes,
  }, admin);
  const departure = new Date(Date.now() + (index + 1) * 86400000 + 3 * 3600000).toISOString();
  const trip = await call(gateway, '/admin/trips', 'POST', {
    route_id: Number(route.id), bus_id: Number(bus.id), departure_time: departure, base_price: item.price,
  }, admin);
  console.log(`${item.from} -> ${item.to}: synthetic trip #${trip.id}`);
}
