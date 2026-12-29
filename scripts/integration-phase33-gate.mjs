import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const credentials = JSON.parse(readFileSync(fileURLToPath(new URL('./.role-demo-credentials.json', import.meta.url)), 'utf8'));
const base = 'http://127.0.0.1:8080';
const login = await fetch(base + '/auth/login', { method: 'POST', headers: { 'content-type': 'application/json' },
  body: JSON.stringify(credentials.ADMIN) });
assert.equal(login.status, 200);
const { token } = await login.json();
let accepted;
let unassigned;
for (let offset = 0; offset < 6000 && (!accepted || !unassigned); offset += 200) {
  const response = await fetch(base + `/admin/trips?limit=200&offset=${offset}`, { headers: { authorization: `Bearer ${token}` } });
  assert.equal(response.status, 200);
  const page = await response.json();
  for (const trip of page) {
    if (trip.status !== 'SCHEDULED' || new Date(trip.departure_time).getTime() < Date.now() + 3 * 3600000) continue;
    if (trip.assignment_status === 'ACCEPTED') accepted ??= trip;
    if (!trip.driver_id || trip.assignment_status !== 'ACCEPTED') unassigned ??= trip;
  }
  if (page.length < 200) break;
}
assert.ok(accepted && unassigned, 'Need both an accepted and an unassigned future trip');
const acceptedSeats = await fetch(base + `/trips/${accepted.id}/seats`);
const unassignedSeats = await fetch(base + `/trips/${unassigned.id}/seats`);
assert.equal(acceptedSeats.status, 200);
assert.equal(unassignedSeats.status, 404);
console.log(`Sale gate passed: accepted #${accepted.id} open, unassigned #${unassigned.id} closed.`);
