const tokenKey = 'busbooking.accessToken';
const refreshKey = 'busbooking.refreshToken';
let token = sessionStorage.getItem(tokenKey);
const app = document.getElementById('app');
const loading = document.getElementById('loading');

function goToLogin() {
  window.location.replace('/');
}

function clearSession() {
  sessionStorage.removeItem(tokenKey);
  sessionStorage.removeItem(refreshKey);
  token = null;
}

async function authorizedFetch(url) {
  let response = await fetch(url, { headers: { Authorization: `Bearer ${token}` }, cache: 'no-store' });
  if (response.status !== 401) return response;
  const refresh = sessionStorage.getItem(refreshKey);
  const renewed = await fetch('/auth/refresh', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(refresh ? { refresh_token: refresh } : {}),
    credentials: 'same-origin', cache: 'no-store'
  });
  if (!renewed.ok) return response;
  const session = await renewed.json();
  token = session.token;
  sessionStorage.setItem(tokenKey, token);
  if (session.refresh_token) sessionStorage.setItem(refreshKey, session.refresh_token);
  return fetch(url, { headers: { Authorization: `Bearer ${token}` }, cache: 'no-store' });
}

async function verifySession() {
  if (!token && !sessionStorage.getItem(refreshKey)) { goToLogin(); return; }
  try {
    const response = await authorizedFetch('/auth/me');
    if (response.status === 401) { clearSession(); goToLogin(); return; }
    if (!response.ok) throw new Error('Không thể kiểm tra phiên đăng nhập.');
    const account = await response.json();
    document.getElementById('user-greeting').textContent = account.email || '';
    loading.hidden = true;
    app.hidden = false;
    loadLocations();
  } catch {
    loading.textContent = 'Không thể kiểm tra phiên đăng nhập. Vui lòng tải lại trang.';
  }
}

document.getElementById('logout-button').addEventListener('click', async () => {
  const refresh = sessionStorage.getItem(refreshKey);
  try {
    const response = await fetch('/auth/logout', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(refresh ? { refresh_token: refresh } : {}),
      credentials: 'same-origin', cache: 'no-store'
    });
    if (!response.ok) throw new Error('Logout failed');
  } catch {
    loading.textContent = 'Chưa thể thu hồi phiên trên máy chủ. Vui lòng thử lại.';
    loading.hidden = false;
    return;
  }
  clearSession();
  goToLogin();
});

const origin = document.getElementById('origin');
const destination = document.getElementById('destination');
const departure = document.getElementById('departure');
const returnDate = document.getElementById('return-date');
const returnField = document.getElementById('return-field');
const message = document.getElementById('search-message');
const results = document.getElementById('search-results');
const searchButton = document.querySelector('.search-button');
const today = new Date();
const localDate = new Date(today.getTime() - today.getTimezoneOffset() * 60000).toISOString().slice(0, 10);
departure.min = localDate;
departure.value = localDate;
returnDate.min = localDate;
document.getElementById('year').textContent = today.getFullYear();

document.querySelectorAll('[data-trip-type]').forEach(button => button.addEventListener('click', () => {
  const roundTrip = button.dataset.tripType === 'round-trip';
  document.querySelectorAll('[data-trip-type]').forEach(item => {
    const selected = item === button;
    item.classList.toggle('selected', selected);
    item.setAttribute('aria-pressed', String(selected));
  });
  returnDate.disabled = !roundTrip;
  returnDate.required = roundTrip;
  returnField.classList.toggle('disabled', !roundTrip);
  if (!roundTrip) returnDate.value = '';
  message.hidden = true;
}));

departure.addEventListener('change', () => {
  returnDate.min = departure.value || localDate;
  if (returnDate.value && returnDate.value < returnDate.min) returnDate.value = '';
});

document.getElementById('swap-button').addEventListener('click', () => {
  [origin.value, destination.value] = [destination.value, origin.value];
  message.hidden = true;
});

document.querySelectorAll('.route-card').forEach(card => card.addEventListener('click', () => {
  origin.value = card.dataset.origin;
  destination.value = card.dataset.destination;
  message.hidden = true;
  document.getElementById('booking-heading').scrollIntoView({ behavior: 'smooth', block: 'center' });
}));

async function loadLocations() {
  try {
    const response = await authorizedFetch('/api/locations');
    if (response.status === 401) { clearSession(); goToLogin(); return; }
    if (!response.ok) return;
    const locations = await response.json();
    document.getElementById('stations').replaceChildren(...locations.map(city => {
      const option = document.createElement('option');
      option.value = city;
      return option;
    }));
  } catch { /* Search can still use typed city names. */ }
}

function renderTrips(title, trips) {
  const group = document.createElement('section');
  const heading = document.createElement('h3');
  heading.textContent = title;
  group.append(heading);
  if (trips.length === 0) {
    const empty = document.createElement('p');
    empty.className = 'result-empty';
    empty.textContent = 'Chưa có chuyến phù hợp vào ngày này.';
    group.append(empty);
  }
  for (const trip of trips) {
    const card = document.createElement('article');
    card.className = 'trip-result';
    const route = document.createElement('strong');
    route.textContent = `${trip.from} → ${trip.to}`;
    const time = document.createElement('span');
    const format = { timeZone: 'Asia/Bangkok', day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' };
    time.textContent = `${new Date(trip.departure_time).toLocaleString('vi-VN', format)} → ${new Date(trip.arrival_time).toLocaleString('vi-VN', format)}`;
    const detail = document.createElement('small');
    detail.textContent = `${new Intl.NumberFormat('vi-VN').format(trip.price)} ₫ / người · ${trip.available_seats} ghế còn trống · Mã chuyến ${trip.id}`;
    card.append(route, time, detail);
    group.append(card);
  }
  results.append(group);
}

document.getElementById('search-form').addEventListener('submit', async event => {
  event.preventDefault();
  const from = origin.value.trim();
  const to = destination.value.trim();
  const roundTrip = !returnDate.disabled;
  let error = '';
  if (!from || !to) error = 'Vui lòng nhập điểm đi và điểm đến.';
  else if (from.toLocaleLowerCase('vi') === to.toLocaleLowerCase('vi')) error = 'Điểm đi và điểm đến cần khác nhau.';
  else if (!departure.value || departure.value < localDate) error = 'Vui lòng chọn ngày đi hợp lệ.';
  else if (roundTrip && (!returnDate.value || returnDate.value < departure.value)) error = 'Vui lòng chọn ngày về từ ngày đi trở đi.';
  results.hidden = true;
  results.replaceChildren();
  message.hidden = false;
  message.classList.toggle('error', Boolean(error));
  if (error) { message.textContent = error; return; }
  searchButton.disabled = true;
  message.textContent = 'Đang tìm chuyến xe…';
  const query = new URLSearchParams({ from, to, date: departure.value, passengers: document.getElementById('passenger-count').value });
  if (roundTrip) query.set('returnDate', returnDate.value);
  try {
    const response = await authorizedFetch(`/api/trips/search?${query}`);
    if (response.status === 401) { clearSession(); goToLogin(); return; }
    if (!response.ok) throw new Error('Search failed');
    const data = await response.json();
    message.hidden = true;
    renderTrips('Chiều đi', data.outbound || []);
    if (roundTrip) renderTrips('Chiều về', data.inbound || []);
    results.hidden = false;
  } catch {
    message.classList.add('error');
    message.textContent = 'Không thể tải chuyến xe lúc này. Vui lòng thử lại.';
  } finally {
    searchButton.disabled = false;
  }
});

verifySession();
