import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createHmac, randomUUID } from 'node:crypto';

const state = JSON.parse(readFileSync(process.env.PHASE10_FAULT_STATE, 'utf8'));
const base = 'http://gateway:8080';
async function call(path, method = 'GET', body, key) {
  const response = await fetch(base + path, { method, headers: {
    authorization: `Bearer ${state.token}`,
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(key ? { 'Idempotency-Key': key } : {}),
  }, body: body ? JSON.stringify(body) : undefined });
  return { status: response.status, data: await response.json().catch(() => null) };
}
const qr = `busbooking:v1:${state.secondTicket}:${createHmac('sha256', process.env.TICKET_QR_SECRET).update(`ticket:${state.secondTicket}`).digest('hex')}`;
const payload = { trip_id: state.trip, qr_payload: qr };
if (process.env.MODE === 'voided') {
  const voidQr = `busbooking:v1:${state.firstTicket}:${createHmac('sha256', process.env.TICKET_QR_SECRET).update(`ticket:${state.firstTicket}`).digest('hex')}`;
  const result = await call('/tickets/check-in', 'POST', { trip_id: state.trip, qr_payload: voidQr }, randomUUID());
  assert.equal(result.status, 409, JSON.stringify(result));
  assert.equal((await call(`/employee/trips/${state.trip}/boarding/close`, 'POST')).status, 200);
  assert.equal((await call(`/shifts/${state.shiftId}/clock-out`, 'POST')).status, 200);
  console.log('Phase 10 voided fixture ticket was rejected');
} else if (process.env.MODE === 'outage') {
  const result = await call('/tickets/check-in', 'POST', payload, randomUUID());
  assert.equal(result.status, 503, JSON.stringify(result));
  console.log('Phase 10 check-in failed closed while Employee was offline');
} else {
  const key = randomUUID();
  let result;
  for (let attempt = 0; attempt < 40; attempt++) {
    result = await call('/tickets/check-in', 'POST', payload, key);
    if (result.status === 200) break;
    await new Promise(resolve => setTimeout(resolve, 500));
  }
  assert.equal(result.status, 200, JSON.stringify(result));
  assert.equal((await call('/tickets/check-in', 'POST', payload, key)).status, 200);
  assert.equal((await call('/tickets/check-in', 'POST', payload, randomUUID())).status, 409);
  const report = await call(`/employee/reports/shift/${state.shiftId}`);
  assert.equal(report.status, 200, JSON.stringify(report));
  assert.equal(Number(report.data.checkin_count), 2);
  console.log('Phase 10 Employee recovery, same-key replay and shift report passed');
}
