import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';

const paymentId = Number(process.env.REFUND_PAYMENT_ID);
const bookingId = Number(process.env.REFUND_BOOKING_ID);
assert.ok(paymentId > 0 && bookingId > 0 && process.env.INTERNAL_API_KEY);
const body = JSON.stringify({ payment_id: paymentId, booking_id: bookingId,
  operation_id: randomUUID(), reason: 'Synthetic confirmed-booking refund test' });
for (let attempt = 0; attempt < 2; attempt++) {
  const response = await fetch('http://payment-api:3000/internal/refunds', {
    method: 'POST', headers: { 'content-type': 'application/json', 'x-api-key': process.env.INTERNAL_API_KEY }, body,
  });
  const result = await response.json().catch(() => null);
  assert.equal(response.status, 200, `Refund attempt ${attempt + 1}: ${JSON.stringify(result)}`);
  assert.equal(result.status, 'REFUNDED');
}
console.log(`Phase 27 synthetic refund accepted idempotently for booking ${bookingId}.`);
