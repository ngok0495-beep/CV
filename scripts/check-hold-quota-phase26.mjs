import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';

const base = process.env.BASE_URL ?? 'http://nginx:8080';
const tripId = Number(process.env.HOLD_TRIP_ID);
const token = process.env.HOLD_TOKEN;
assert.ok(tripId > 0 && token, 'Synthetic quota fixture is required');

for (const [seat, accepted] of [['A21', true], ['A22', true], ['A23', false]]) {
  const response = await fetch(`${base}/bookings`, {
    method: 'POST',
    headers: { 'content-type': 'application/json', authorization: `Bearer ${token}`,
      'Idempotency-Key': randomUUID() },
    body: JSON.stringify({ trip_id: tripId, seats: [{ seat_code: seat,
      passenger_name: 'Synthetic Quota Test', passenger_phone: '0000000000' }] }),
  });
  assert.ok(accepted ? [201, 202].includes(response.status) : response.status === 409,
    `Seat ${seat}: unexpected HTTP ${response.status}`);
  if (!accepted) {
    const result = await response.json();
    assert.match(result.error, /at most 3 active bookings/);
  }
}
console.log('Phase 26 active-hold quota passed: 3 bookings accepted, fourth rejected.');
