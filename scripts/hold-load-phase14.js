import http from 'k6/http';
import { check } from 'k6';
import { Trend, Rate } from 'k6/metrics';

const holdLatency = new Trend('hold_latency_ms', true);
const errors = new Rate('hold_errors');
export const options = {
  scenarios: { hold: { executor: 'per-vu-iterations', vus: 20, iterations: 1, maxDuration: '2m' } },
  thresholds: { hold_errors: ['rate<0.01'], hold_latency_ms: ['p(95)<500'] },
  summaryTrendStats: ['avg', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
};
export default function () {
  const tokens = JSON.parse(__ENV.HOLD_TOKENS);
  const response = http.post(`${__ENV.BASE_URL || 'http://nginx:8080'}/bookings`, JSON.stringify({
    trip_id: Number(__ENV.HOLD_TRIP_ID),
    seats: [{ seat_code: `A${__VU}`, passenger_name: 'Synthetic Passenger', passenger_phone: '0000000000' }],
  }), { headers: {
    'content-type': 'application/json', authorization: `Bearer ${tokens[__VU - 1]}`,
    'Idempotency-Key': `phase14-${__VU}-${Date.now()}`,
  }, timeout: '10s' });
  holdLatency.add(response.timings.duration);
  const ok = check(response, { 'distinct seat hold accepted': r => [201, 202].includes(r.status) });
  errors.add(!ok);
}
