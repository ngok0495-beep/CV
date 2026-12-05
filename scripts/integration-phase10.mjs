import assert from 'node:assert/strict';
import { createHmac, randomBytes, randomUUID } from 'node:crypto';
import { writeFileSync } from 'node:fs';

const base = 'http://gateway:8080';
const suffix = randomBytes(6).toString('hex');
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
async function call(path, method = 'GET', body, token, key) {
  const response = await fetch(base + path, { method, headers: {
    ...(body ? { 'content-type': 'application/json' } : {}),
    ...(token ? { authorization: `Bearer ${token}` } : {}),
    ...(key ? { 'Idempotency-Key': key } : {}),
  }, body: body ? JSON.stringify(body) : undefined });
  return { status: response.status, data: await response.json().catch(() => null) };
}
function expect(result, status) { assert.equal(result.status, status, JSON.stringify(result.data)); return result.data; }
async function until(action, good, label) {
  for (let i = 0; i < 50; i++) { const result = await action(); if (good(result)) return result; await sleep(500); }
  throw new Error(`Timed out: ${label}`);
}
const admin = expect(await call('/auth/login', 'POST', {
  email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
}), 200).token;
const op = Number(expect(await call('/admin/operators', 'POST', { name: `P10 ${suffix}` }, admin), 201).id);
const otherOp = Number(expect(await call('/admin/operators', 'POST', { name: `P10 other ${suffix}` }, admin), 201).id);
const origin = Number(expect(await call('/admin/stations', 'POST', { name: `P10 origin ${suffix}`, city: `P10-O-${suffix}`, address: 'Demo' }, admin), 201).id);
const destination = Number(expect(await call('/admin/stations', 'POST', { name: `P10 destination ${suffix}`, city: `P10-D-${suffix}`, address: 'Demo' }, admin), 201).id);
const route = Number(expect(await call('/admin/routes', 'POST', { origin_station_id: origin, destination_station_id: destination, distance_km: 80, duration_min: 90 }, admin), 201).id);
const vehicle = Number(expect(await call('/admin/vehicles', 'POST', {
  operator_id: op, plate_number: `P10-${suffix}`, bus_type: 'Demo', total_seats: 2,
}, admin), 201).id);
for (const [index, seat] of ['A1', 'A2'].entries()) expect(await call('/admin/seat-layouts', 'POST', {
  vehicle_id: vehicle, seat_code: seat, floor: 1, row_no: 1, col_no: index + 1,
}, admin), 201);
const trip = Number(expect(await call('/admin/trips', 'POST', {
  route_id: route, bus_id: vehicle, departure_time: new Date(Date.now() + 60 * 60000).toISOString(), base_price: 100000,
}, admin), 201).id);
const otherVehicle = Number(expect(await call('/admin/vehicles', 'POST', {
  operator_id: op, plate_number: `P10-OTHER-${suffix}`, bus_type: 'Demo', total_seats: 1,
}, admin), 201).id);
expect(await call('/admin/seat-layouts', 'POST', {
  vehicle_id: otherVehicle, seat_code: 'B1', floor: 1, row_no: 1, col_no: 1,
}, admin), 201);
const otherTrip = Number(expect(await call('/admin/trips', 'POST', {
  route_id: route, bus_id: otherVehicle, departure_time: new Date(Date.now() + 70 * 60000).toISOString(), base_price: 100000,
}, admin), 201).id);
async function employee(label, operatorId) {
  const email = `p10-${label}-${suffix}@example.test`;
  const temporary = `Temp!${randomBytes(20).toString('base64url')}Aa1`;
  const password = `Final!${randomBytes(20).toString('base64url')}Aa1`;
  const account = expect(await call('/admin/accounts', 'POST', { email, temporary_password: temporary, role: 'EMPLOYEE' }, admin), 201);
  const first = expect(await call('/auth/login', 'POST', { email, password: temporary }), 200);
  expect(await call('/auth/change-password', 'POST', { current_password: temporary, new_password: password }, first.token), 204);
  const token = expect(await call('/auth/login', 'POST', { email, password }), 200).token;
  await until(() => call('/employees/me', 'GET', undefined, token), value => value.status === 200, 'employee profile');
  expect(await call(`/admin/employees/${account.id}/operator`, 'PATCH', { operator_id: operatorId }, admin), 200);
  const shift = expect(await call(`/admin/employees/${account.id}/shifts`, 'POST', {
    operator_id: operatorId, starts_at: new Date(Date.now() - 5 * 60000).toISOString(),
    ends_at: new Date(Date.now() + 2 * 3600000).toISOString(),
  }, admin), 201);
  expect(await call(`/shifts/${shift.id}/clock-in`, 'POST', undefined, token), 200);
  expect(await call(`/shifts/${shift.id}/clock-in`, 'POST', undefined, token), 200);
  return { id: Number(account.id), token, shiftId: Number(shift.id) };
}
const staff = await employee('staff', op);
const otherStaff = await employee('other', otherOp);
assert.ok(expect(await call('/employee/trips', 'GET', undefined, staff.token), 200).some(row => Number(row.id) === trip));
assert.ok(!expect(await call('/employee/trips', 'GET', undefined, otherStaff.token), 200).some(row => Number(row.id) === trip));
expect(await call(`/employee/trips/${trip}`, 'GET', undefined, otherStaff.token), 404);
expect(await call('/employee/dispatch', 'GET', undefined, staff.token), 200);
assert.equal(expect(await call('/employees/me/attendance', 'GET', undefined, staff.token), 200).filter(row => Number(row.shift_id) === staff.shiftId).length, 1);
const userEmail = `p10-user-${suffix}@example.test`;
const userPassword = `User!${randomBytes(20).toString('base64url')}Aa1`;
expect(await call('/auth/register', 'POST', { email: userEmail, password: userPassword, full_name: 'Phase 10 Customer' }), 201);
const userToken = expect(await call('/auth/login', 'POST', { email: userEmail, password: userPassword }), 200).token;
const userId = Number(expect(await call('/auth/me', 'GET', undefined, userToken), 200).id);
const request = { customer_user_id: userId, trip_id: trip, seats: [
  { seat_code: 'A1', passenger_name: 'Counter Passenger A', passenger_phone: '0000000000' },
  { seat_code: 'A2', passenger_name: 'Counter Passenger B', passenger_phone: '0000000000' },
] };
expect(await call('/employee/bookings', 'POST', request, otherStaff.token, randomUUID()), 404);
const key = randomUUID();
const booking = expect(await call('/employee/bookings', 'POST', request, staff.token, key), 201);
assert.equal(Number(booking.user_id), userId);
assert.equal(Number(booking.created_by_employee_id), staff.id);
assert.equal(Number(booking.total_amount), 200000);
expect(await call('/employee/bookings', 'POST', request, staff.token, key), 200);
expect(await call('/employee/bookings', 'POST', { ...request, seats: [request.seats[0]] }, staff.token, key), 409);
expect(await call('/bookings', 'POST', { trip_id: trip, seats: [request.seats[0]] }, userToken, randomUUID()), 409);
assert.ok(expect(await call('/employee/bookings', 'GET', undefined, staff.token), 200).some(row => String(row.id) === String(booking.id)));
expect(await call(`/employee/bookings/${booking.id}`, 'GET', undefined, otherStaff.token), 404);
expect(await call(`/employee/bookings/${booking.id}/checkout`, 'POST', undefined, otherStaff.token), 404);
expect(await call('/tickets/check-in', 'POST', { trip_id: trip, qr_payload: 'invalid' }, staff.token, randomUUID()), 400);
assert.equal(expect(await call('/tickets/me', 'GET', undefined, userToken), 200)
  .some(ticket => String(ticket.booking_id) === String(booking.id)), false, 'unpaid booking has no ticket');
const checkout = expect(await call(`/employee/bookings/${booking.id}/checkout`, 'POST', undefined, staff.token), 200);
assert.equal(Number(checkout.amount_vnd), 200000);
expect(await call(checkout.checkout_url + '/confirm', 'POST'), 200);
const tickets = (await until(() => call('/tickets/me', 'GET', undefined, userToken),
  value => value.status === 200 && value.data.filter(ticket => String(ticket.booking_id) === String(booking.id)).length === 2,
  'counter tickets issued')).data.filter(ticket => String(ticket.booking_id) === String(booking.id));
const cancelKey = randomUUID();
expect(await call(`/employee/bookings/${booking.id}/cancel-request`, 'POST', { reason: 'Customer asks for policy review' }, otherStaff.token, randomUUID()), 404);
expect(await call(`/employee/bookings/${booking.id}/cancel-request`, 'POST', { reason: 'Customer asks for policy review' }, staff.token, cancelKey), 202);
expect(await call(`/employee/bookings/${booking.id}/cancel-request`, 'POST', { reason: 'Customer asks for policy review' }, staff.token, cancelKey), 200);
expect(await call(`/employee/bookings/${booking.id}/cancel-request`, 'POST', { reason: 'Different reason' }, staff.token, cancelKey), 409);
function qr(id) { return `busbooking:v1:${id}:${createHmac('sha256', process.env.TICKET_QR_SECRET).update(`ticket:${id}`).digest('hex')}`; }
const firstTicket = Number(tickets[0].id), secondTicket = Number(tickets[1].id);
const payload = { trip_id: trip, qr_payload: qr(firstTicket) };
expect(await call('/tickets/check-in', 'POST', payload, staff.token, randomUUID()), 409);
expect(await call(`/employee/trips/${trip}/boarding/open`, 'POST', undefined, otherStaff.token), 404);
expect(await call(`/employee/trips/${trip}/boarding/open`, 'POST', undefined, staff.token), 200);
await until(() => call(`/employee/trips/${trip}`, 'GET', undefined, staff.token),
  value => value.status === 200 && value.data.status === 'BOARDING', 'Trip boarding projection');
const wrong = { trip_id: trip, qr_payload: qr(secondTicket).slice(0, -1) + '0' };
if (wrong.qr_payload === qr(secondTicket)) wrong.qr_payload = wrong.qr_payload.slice(0, -1) + '1';
expect(await call('/tickets/check-in', 'POST', wrong, staff.token, randomUUID()), 409);
expect(await call('/tickets/check-in', 'POST', { trip_id: trip, qr_payload: qr(9000000000000) }, staff.token, randomUUID()), 404);
expect(await call('/tickets/check-in', 'POST', payload, otherStaff.token, randomUUID()), 404);
expect(await call(`/employee/trips/${otherTrip}/boarding/open`, 'POST', undefined, staff.token), 200);
await until(() => call(`/employee/trips/${otherTrip}`, 'GET', undefined, staff.token),
  value => value.status === 200 && value.data.status === 'BOARDING', 'second Trip boarding projection');
expect(await call('/tickets/check-in', 'POST', { trip_id: otherTrip, qr_payload: qr(firstTicket) }, staff.token, randomUUID()), 409);
expect(await call(`/employee/trips/${otherTrip}/boarding/close`, 'POST', undefined, staff.token), 200);
let results;
for (let retry = 0; retry < 20; retry++) {
  results = await Promise.all(Array.from({ length: 20 }, () => call('/tickets/check-in', 'POST', payload, staff.token, randomUUID())));
  if (results.some(value => value.status === 200)) break;
  await sleep(500);
}
assert.equal(results.filter(value => value.status === 200).length, 1, JSON.stringify(results.map(value => value.status)));
assert.equal(results.filter(value => value.status === 409).length, 19);
expect(await call('/tickets/check-in', 'POST', payload, staff.token, randomUUID()), 409);
expect(await call(`/employee/bookings/${booking.id}/cancel-request`, 'POST', { reason: 'Too late' }, staff.token, randomUUID()), 409);
if (process.env.PHASE10_FAULT_STATE) {
  writeFileSync(process.env.PHASE10_FAULT_STATE, JSON.stringify({ token: staff.token, trip, firstTicket, secondTicket, shiftId: staff.shiftId }));
  console.log('Phase 10 primary flow and wrong-trip check passed; outage fixture ready');
  process.exit(0);
}
expect(await call(`/employee/trips/${trip}/boarding/close`, 'POST', undefined, staff.token), 200);
expect(await call('/tickets/check-in', 'POST', { trip_id: trip, qr_payload: qr(secondTicket) }, staff.token, randomUUID()), 409);
const report = expect(await call(`/employee/reports/shift/${staff.shiftId}`, 'GET', undefined, staff.token), 200);
assert.equal(Number(report.sales_count), 1);
assert.equal(Number(report.confirmed_sales_count), 1);
assert.equal(Number(report.confirmed_amount_vnd), 200000);
assert.equal(Number(report.checkin_count), 1);
expect(await call(`/employee/reports/shift/${staff.shiftId}`, 'GET', undefined, otherStaff.token), 404);
expect(await call(`/shifts/${staff.shiftId}/clock-out`, 'POST', undefined, staff.token), 200);
expect(await call(`/shifts/${staff.shiftId}/clock-out`, 'POST', undefined, staff.token), 200);
console.log('Phase 10 attendance, tenant scope, counter sale, Payment/Ticket, QR check-in race and boarding closure passed');
