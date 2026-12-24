import http from 'k6/http';
import { check, sleep } from 'k6';
import { Trend, Rate } from 'k6/metrics';

const base = __ENV.BASE_URL || 'http://nginx:8080';
const tripId = __ENV.TRIP_ID;
const query = `from=${encodeURIComponent(__ENV.FROM || '')}&to=${encodeURIComponent(__ENV.TO || '')}`
  + `&date=${encodeURIComponent(__ENV.DATE || '')}&passengers=1`;
if (!tripId || !__ENV.FROM || !__ENV.TO || !__ENV.DATE) throw new Error('TRIP_ID, FROM, TO and DATE are required');

const searchLatency = new Trend('search_latency_ms', true);
const seatLatency = new Trend('seat_latency_ms', true);
const errors = new Rate('phase14_errors');
export const options = {
  scenarios: { public_reads: { executor: 'constant-vus', vus: 20, duration: __ENV.DURATION || '15m' } },
  thresholds: {
    phase14_errors: ['rate<0.01'],
    search_latency_ms: ['p(95)<500'],
    seat_latency_ms: ['p(95)<500'],
  },
  summaryTrendStats: ['avg', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
};

export default function () {
  const search = http.get(`${base}/trips/search?${query}`, { tags: { endpoint: 'search' }, timeout: '10s' });
  searchLatency.add(search.timings.duration);
  const searchOk = check(search, { 'search returned 200': r => r.status === 200 });
  const seats = http.get(`${base}/trips/${tripId}/seats`, { tags: { endpoint: 'seats' }, timeout: '10s' });
  seatLatency.add(seats.timings.duration);
  const seatsOk = check(seats, { 'seats returned 200': r => r.status === 200 });
  errors.add(!(searchOk && seatsOk));
  sleep(2);
}
