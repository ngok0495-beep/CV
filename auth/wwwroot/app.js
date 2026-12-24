const tokenKey = 'busbooking.accessToken';
const refreshKey = 'busbooking.refreshToken';
const loadingView = document.getElementById('loading-view');
const loginView = document.getElementById('login-view');
const accountView = document.getElementById('account-view');
const loginForm = document.getElementById('login-form');
const loginButton = document.getElementById('login-button');
const emailInput = document.getElementById('email');
const passwordInput = document.getElementById('password');
const loginMessage = document.getElementById('login-message');
const accountMessage = document.getElementById('account-message');

function show(view) {
  loadingView.hidden = view !== 'loading';
  loginView.hidden = view !== 'login';
  accountView.hidden = view !== 'account';
  document.title = `${view === 'account' ? 'Tài khoản' : 'Đăng nhập'} | BusBooking`;
}

function message(element, value) {
  element.textContent = value;
  element.hidden = !value;
}

async function accountFor(token) {
  let response = await fetch('/auth/me', {
    headers: { Authorization: `Bearer ${token}` },
    cache: 'no-store'
  });
  if (response.status === 401) {
    const refresh = sessionStorage.getItem(refreshKey);
    const renewed = await fetch('/auth/refresh', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(refresh ? { refresh_token: refresh } : {}),
      credentials: 'same-origin', cache: 'no-store'
    });
    if (renewed.ok) {
      const session = await renewed.json();
      sessionStorage.setItem(tokenKey, session.token);
      if (session.refresh_token) sessionStorage.setItem(refreshKey, session.refresh_token);
      response = await fetch('/auth/me', { headers: { Authorization: `Bearer ${session.token}` }, cache: 'no-store' });
    }
  }
  if (response.status === 401) {
    sessionStorage.removeItem(tokenKey);
    sessionStorage.removeItem(refreshKey);
    show('login');
    message(loginMessage, 'Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.');
    return;
  }
  if (!response.ok) throw new Error('Không thể tải thông tin tài khoản. Vui lòng thử lại.');
  const account = await response.json();
  document.getElementById('account-email').textContent = account.email || '';
  document.getElementById('account-role').textContent = account.role || '';
  message(accountMessage, '');
  window.location.replace('/home.html');
}

loginForm.addEventListener('submit', async (event) => {
  event.preventDefault();
  message(loginMessage, '');
  const email = emailInput.value.trim();
  const password = passwordInput.value;
  if (!email || !password) {
    message(loginMessage, 'Vui lòng nhập email và mật khẩu.');
    (!email ? emailInput : passwordInput).focus();
    return;
  }
  if (!emailInput.checkValidity()) {
    message(loginMessage, 'Email chưa đúng định dạng.');
    emailInput.focus();
    return;
  }

  loginButton.disabled = true;
  loginButton.firstChild.textContent = 'Đang đăng nhập ';
  try {
    const response = await fetch('/auth/login', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ email, password }),
      cache: 'no-store'
    });
    if (!response.ok) {
      message(loginMessage, response.status === 401
        ? 'Email hoặc mật khẩu không đúng.'
        : response.status === 503
          ? 'Dịch vụ tài khoản đang tạm gián đoạn. Vui lòng thử lại sau.'
          : 'Không thể đăng nhập. Vui lòng thử lại.');
      return;
    }
    const result = await response.json();
    if (!result.token || result.token_type !== 'Bearer') throw new Error('Phản hồi đăng nhập không hợp lệ.');
    sessionStorage.setItem(tokenKey, result.token);
    if (result.refresh_token) sessionStorage.setItem(refreshKey, result.refresh_token);
    passwordInput.value = '';
    await accountFor(result.token);
  } catch {
    message(loginMessage, 'Không thể kết nối đến dịch vụ. Vui lòng thử lại.');
  } finally {
    loginButton.disabled = false;
    loginButton.firstChild.textContent = 'Đăng nhập ';
  }
});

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
    message(accountMessage, 'Chưa thể thu hồi phiên trên máy chủ. Vui lòng thử lại.');
    return;
  }
  sessionStorage.removeItem(tokenKey);
  sessionStorage.removeItem(refreshKey);
  passwordInput.value = '';
  document.getElementById('account-email').textContent = '';
  document.getElementById('account-role').textContent = '';
  show('login');
  message(loginMessage, 'Bạn đã đăng xuất.');
  emailInput.focus();
});

document.getElementById('toggle-password').addEventListener('click', (event) => {
  const visible = passwordInput.type === 'password';
  passwordInput.type = visible ? 'text' : 'password';
  event.currentTarget.textContent = visible ? 'Ẩn' : 'Hiện';
  event.currentTarget.setAttribute('aria-label', visible ? 'Ẩn mật khẩu' : 'Hiện mật khẩu');
});

const storedToken = sessionStorage.getItem(tokenKey);
if (storedToken) {
  accountFor(storedToken).catch(() => {
    show('login');
    message(loginMessage, 'Không thể kiểm tra tài khoản lúc này. Vui lòng thử lại.');
  });
} else {
  show('login');
}
