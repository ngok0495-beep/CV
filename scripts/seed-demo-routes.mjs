import assert from 'node:assert/strict';

// Synthetic timetables for the private demo stack. Fares and distances are illustrative.
const pairs = [
  ['Hà Nội', 'Hải Phòng', 120, 130, 180000],
  ['Hà Nội', 'Đà Nẵng', 780, 900, 550000],
  ['Hà Nội', 'Hạ Long', 155, 190, 220000],
  ['Hà Nội', 'Ninh Bình', 95, 120, 150000],
  ['Hà Nội', 'Thanh Hóa', 160, 200, 210000],
  ['Hà Nội', 'Vinh', 300, 360, 340000],
  ['Hà Nội', 'Sa Pa', 320, 390, 360000],
  ['Hà Nội', 'Lào Cai', 285, 340, 330000],
  ['Hà Nội', 'Huế', 670, 780, 490000],
  ['Hải Phòng', 'Hà Nội', 120, 130, 180000],
  ['Hạ Long', 'Hải Phòng', 50, 75, 120000],
  ['Sa Pa', 'Hà Nội', 320, 390, 360000],
  ['Ninh Bình', 'Hà Nội', 95, 120, 150000],
  ['Đà Nẵng', 'Huế', 105, 150, 150000],
  ['Đà Nẵng', 'Hội An', 32, 60, 90000],
  ['Đà Nẵng', 'Quảng Ngãi', 145, 190, 210000],
  ['Đà Nẵng', 'Nha Trang', 530, 620, 420000],
  ['Đà Nẵng', 'Đà Lạt', 650, 780, 480000],
  ['Huế', 'Hội An', 135, 180, 190000],
  ['Huế', 'Đà Nẵng', 105, 150, 150000],
  ['Quy Nhơn', 'Đà Nẵng', 300, 370, 310000],
  ['Quy Nhơn', 'Nha Trang', 220, 270, 250000],
  ['Nha Trang', 'Đà Lạt', 140, 220, 220000],
  ['Nha Trang', 'Phan Thiết', 250, 300, 290000],
  ['TP. Hồ Chí Minh', 'Vũng Tàu', 100, 145, 190000],
  ['TP. Hồ Chí Minh', 'Đà Lạt', 320, 410, 350000],
  ['TP. Hồ Chí Minh', 'Nha Trang', 440, 540, 420000],
  ['TP. Hồ Chí Minh', 'Cần Thơ', 170, 220, 220000],
  ['TP. Hồ Chí Minh', 'Biên Hòa', 35, 65, 90000],
  ['TP. Hồ Chí Minh', 'Tây Ninh', 95, 145, 150000],
  ['TP. Hồ Chí Minh', 'Phan Thiết', 190, 250, 250000],
  ['Vũng Tàu', 'TP. Hồ Chí Minh', 100, 145, 190000],
  ['Cần Thơ', 'Rạch Giá', 110, 160, 170000],
  ['Cần Thơ', 'Châu Đốc', 115, 170, 180000],
];
const gateway = 'http://gateway:8080';
const catalog = 'http://catalog-api:3000';
const fleet = 'http://fleet-api:3000';
const tripApi = 'http://trip-api:3000';
const key = process.env.INTERNAL_API_KEY;
assert.ok(key && process.env.ADMIN_SEED_EMAIL && process.env.ADMIN_SEED_PASSWORD,
  'INTERNAL_API_KEY and synthetic admin credentials are required');

async function call(base, path, method = 'GET', body, token, internal = false) {
  const response = await fetch(base + path, {
    method,
    headers: {
      ...(body ? { 'content-type': 'application/json' } : {}),
      ...(token ? { authorization: `Bearer ${token}` } : {}),
      ...(internal ? { 'x-api-key': key } : {}),
    },
    body: body ? JSON.stringify(body) : undefined,
    signal: AbortSignal.timeout(15000),
  });
  const data = await response.json().catch(() => null);
  assert.ok(response.ok, `${method} ${path}: HTTP ${response.status} ${JSON.stringify(data)}`);
  return data;
}

async function all(base, resource) {
  const rows = [];
  for (let offset = 0; ; offset += 100) {
    const page = await call(base, `/${resource}?limit=100&offset=${offset}`, 'GET', undefined, undefined, true);
    rows.push(...page);
    if (page.length < 100) return rows;
  }
}

const admin = (await call(gateway, '/auth/login', 'POST', {
  email: process.env.ADMIN_SEED_EMAIL, password: process.env.ADMIN_SEED_PASSWORD,
})).token;
const [operators, stations, catalogRoutes, trips] = await Promise.all([
  all(catalog, 'operators'), all(catalog, 'stations'), all(catalog, 'routes'),
  all(tripApi, 'trips'),
]);
const operatorName = 'BusBooking Synthetic Express';
let operator = operators.find(row => row.name === operatorName);
if (!operator) operator = await call(catalog, '/operators', 'POST', { name: operatorName }, undefined, true);

const stationByCity = new Map();
for (const row of stations) {
  if (row.name === `Bến demo ${row.city}`) stationByCity.set(row.city, row);
}
async function stationFor(city) {
  if (!stationByCity.has(city)) {
    const row = await call(catalog, '/stations', 'POST', {
      name: `Bến demo ${city}`, city, address: 'Địa điểm mô phỏng',
    }, undefined, true);
    stationByCity.set(city, row);
  }
  return stationByCity.get(city);
}

const now = new Date();
const midnightUtc = Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate());
// Daily choices for two weeks, then weekly choices through roughly six months.
const days = [...Array.from({ length: 14 }, (_, index) => index + 1),
  ...Array.from({ length: 23 }, (_, index) => 21 + index * 7), 180];
const hours = [6, 12, 20];
const pairKey = (from, to) => `${from}|${to}`;
const tripKey = (from, to, departure) => `${pairKey(from, to)}|${new Date(departure).toISOString()}`;
const existing = new Set(trips.filter(row => row.origin_city && row.destination_city && row.status === 'SCHEDULED')
  .map(row => tripKey(row.origin_city, row.destination_city, row.departure_time)));
let newRoutes = 0;
let newBuses = 0;
let newTrips = 0;

for (const [index, [from, to, distance, minutes, price]] of pairs.entries()) {
  const departures = days.flatMap(offset => hours.map(hour => new Date(midnightUtc + offset * 86400000 + hour * 3600000).toISOString()));
  const missing = departures.filter(departure => !existing.has(tripKey(from, to, departure)));
  if (missing.length === 0) continue;

  const origin = await stationFor(from);
  const destination = await stationFor(to);
  let route = catalogRoutes.find(row => Number(row.origin_station_id) === Number(origin.id)
    && Number(row.destination_station_id) === Number(destination.id) && row.is_active !== false);
  if (!route) {
    route = await call(catalog, '/routes', 'POST', {
      origin_station_id: Number(origin.id), destination_station_id: Number(destination.id),
      distance_km: distance, duration_min: minutes,
    }, undefined, true);
    catalogRoutes.push(route);
    newRoutes++;
  }

  let countForPair = 0;
  for (const [slot, hour] of hours.entries()) {
    const slotDepartures = missing.filter(departure => new Date(departure).getUTCHours() === hour);
    if (slotDepartures.length === 0) continue;
    const plate = `BB-SYN-${String(index + 1).padStart(2, '0')}-${slot + 1}`;
    let bus = (await call(fleet, `/admin/vehicles?plate_number=${encodeURIComponent(plate)}`, 'GET', undefined, admin))[0];
    if (!bus) {
      bus = await call(fleet, '/buses', 'POST', {
        operator_id: Number(operator.id), plate_number: plate, bus_type: 'Demo 20 ghế', total_seats: 20,
      }, undefined, true);
      newBuses++;
    }
    const layout = await call(fleet, `/admin/seat-layouts?vehicle_id=${bus.id}`, 'GET', undefined, admin);
    const present = new Set(layout.map(row => row.seat_code));
    for (let seat = 1; seat <= 20; seat++) {
      const code = `A${String(seat).padStart(2, '0')}`;
      if (present.has(code)) continue;
      await call(fleet, '/seat_templates', 'POST', {
        bus_id: Number(bus.id), seat_code: code, floor: 1,
        row_no: Math.ceil(seat / 4), col_no: ((seat - 1) % 4) + 1,
      }, undefined, true);
    }
    for (const departure of slotDepartures) {
      const created = await call(gateway, '/admin/trips', 'POST', {
        route_id: Number(route.id), bus_id: Number(bus.id), departure_time: departure, base_price: price,
      }, admin);
      existing.add(tripKey(from, to, departure));
      countForPair++;
      newTrips++;
      assert.ok(created.id, 'Trip creation did not return an ID');
    }
  }
  console.log(`${from} -> ${to}: ${countForPair} new trips`);
}

console.log(`Synthetic seed complete: ${pairs.length} route pairs, ${newRoutes} new routes, ${newBuses} new buses, ${newTrips} new trips.`);
