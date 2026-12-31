import { TestBed } from '@angular/core/testing';
import { App } from './app';

describe('App', () => {
  beforeEach(async () => {
    sessionStorage.removeItem('busbooking.webSession');
    spyOn(window, 'fetch').and.resolveTo(new Response('[]', { status: 200 }));
    await TestBed.configureTestingModule({
      imports: [App],
    }).compileComponents();
  });

  afterEach(() => sessionStorage.removeItem('busbooking.webSession'));

  it('should create the app', () => {
    const fixture = TestBed.createComponent(App);
    const app = fixture.componentInstance;
    expect(app).toBeTruthy();
  });

  it('shows public trip search and opens sign-in when requested', () => {
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.querySelector('app-booking-search form')).toBeTruthy();
    (compiled.querySelector('.header-button') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(compiled.querySelector('input[type="password"]')).toBeTruthy();
  });

  it('submits forgot and reset password without exposing whether an email exists', async () => {
    const sent: Array<{ path: string; body: Record<string, unknown> }> = [];
    (window.fetch as jasmine.Spy).and.callFake(async (input, init) => {
      sent.push({ path: String(input), body: init?.body ? JSON.parse(String(init.body)) : {} });
      return new Response('{}', { status: 202 });
    });
    const app = TestBed.createComponent(App).componentInstance;
    app.email = 'sample@example.test';
    await app.forgotPassword();
    expect(app.authMode).toBe('reset');
    expect(app.authNotice).toContain('Nếu email tồn tại');
    app.resetToken = 'synthetic-one-time-token';
    app.resetPassword = 'Synthetic!1234'; app.resetConfirm = app.resetPassword;
    await app.resetAccountPassword();
    expect(sent).toEqual([
      { path: '/auth/forgot-password', body: { email: 'sample@example.test' } },
      { path: '/auth/reset-password', body: { token: 'synthetic-one-time-token', new_password: 'Synthetic!1234' } },
    ]);
    expect(app.authMode).toBe('login');
    expect(app.resetToken).toBe('');
  });

  it('opens sign-in from the tickets navigation and scrolls to tickets for a signed-in user', () => {
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    const app = fixture.componentInstance;
    const nav = fixture.nativeElement.querySelector('nav .nav-link') as HTMLButtonElement;
    nav.click();
    expect(app.showLogin).toBeTrue();

    app.showLogin = false;
    app.token = 'synthetic-token';
    app.role = 'USER';
    fixture.detectChanges();
    const target = fixture.nativeElement.querySelector('#my-tickets') as HTMLElement;
    const scroll = spyOn(target, 'scrollIntoView');
    (fixture.nativeElement.querySelector('nav .nav-link') as HTMLButtonElement).click();
    expect(scroll).toHaveBeenCalledWith({ behavior: 'smooth', block: 'start' });
  });

  it('shows booking history separately from issued tickets', () => {
    const fixture = TestBed.createComponent(App);
    const app = fixture.componentInstance;
    app.token = 'synthetic-token'; app.role = 'USER';
    app.userBookings = [{ id: '91', trip_id: '42', total_amount: '150000', status: 'REFUNDED', created_at: '2026-12-28T00:00:00Z' }];
    fixture.detectChanges();
    const history = fixture.nativeElement.querySelector('#my-tickets')?.nextElementSibling as HTMLElement;
    expect(history.textContent).toContain('Đơn #91');
    expect(history.textContent).toContain('REFUNDED');
  });

  it('loads an issued ticket QR with the owner token and revokes it on logout', async () => {
    const fetchSpy = window.fetch as jasmine.Spy;
    fetchSpy.and.callFake(async input => String(input) === '/tickets/12/qr'
      ? new Response('<svg xmlns="http://www.w3.org/2000/svg"></svg>', {
          status: 200, headers: { 'content-type': 'image/svg+xml' },
        })
      : new Response('[]', { status: 200 }));
    const create = spyOn(URL, 'createObjectURL').and.returnValue('blob:synthetic-qr');
    const revoke = spyOn(URL, 'revokeObjectURL');
    const fixture = TestBed.createComponent(App);
    const app = fixture.componentInstance;
    app.token = 'synthetic-token'; app.role = 'USER';
    spyOn<any>(app, 'watchTrip').and.resolveTo();
    await app.chooseUserTicket({ id: '12', booking_id: '99', trip_id: '42', seat_code: 'A1', status: 'ISSUED' });
    fixture.detectChanges();
    expect(fetchSpy.calls.allArgs().some(args => String(args[0]) === '/tickets/12/qr'
      && ((args[1] as RequestInit).headers as Record<string, string>)?.['authorization'] === 'Bearer synthetic-token')).toBeTrue();
    expect(create).toHaveBeenCalled();
    const qrImage = fixture.nativeElement.querySelector('.ticket-qr img') as HTMLImageElement;
    expect(qrImage).toBeTruthy();
    expect(qrImage.getAttribute('src')).toBe('blob:synthetic-qr');
    app.logout();
    expect(revoke).toHaveBeenCalledWith('blob:synthetic-qr');
  });

  it('opens the new booking QR when Ticket finishes issuing it', async () => {
    let ticketReads = 0;
    (window.fetch as jasmine.Spy).and.callFake(async input => {
      const path = String(input);
      const data = path === '/users/me'
        ? { email: 'synthetic@example.test', full_name: 'Synthetic User', phone: null, address: null }
        : path === '/auth/me' ? { email_confirmed: true }
        : path === '/tickets/me' ? (++ticketReads === 1 ? [] : [
          { id: '12', booking_id: '99', trip_id: '42', seat_code: 'A1', status: 'ISSUED' }
        ]) : [];
      return path === '/tickets/12/qr'
        ? new Response('<svg xmlns="http://www.w3.org/2000/svg"></svg>', {
            status: 200, headers: { 'content-type': 'image/svg+xml' },
          })
        : new Response(JSON.stringify(data), { status: 200 });
    });
    spyOn(URL, 'createObjectURL').and.returnValue('blob:issued-qr');
    const fixture = TestBed.createComponent(App);
    const app = fixture.componentInstance;
    app.token = 'synthetic-token'; app.role = 'USER';
    spyOn<any>(app, 'watchTrip').and.resolveTo();
    fixture.detectChanges();
    spyOn((fixture.nativeElement as HTMLElement).querySelector('#my-tickets')!, 'scrollIntoView');
    await app.onBookingCreated('99');
    fixture.detectChanges();
    expect(ticketReads).toBeGreaterThan(1);
    expect(app.selectedTicketId).toBe('12');
    expect(app.ticketQrUrl).toBe('blob:issued-qr');
    expect(app.ticketIssuanceNotice).toBe('');
  });

  it('submits a scanned QR for the selected employee trip and stops the camera', async () => {
    const fetchSpy = window.fetch as jasmine.Spy;
    fetchSpy.and.callFake(async input => new Response(JSON.stringify(
      String(input) === '/tickets/check-in' ? { ticket_id: '12', status: 'CHECKED_IN' } : []
    ), { status: 200 }));
    const app = TestBed.createComponent(App).componentInstance;
    app.token = 'synthetic-token'; app.role = 'EMPLOYEE'; app.employeeTripId = 42;
    const stop = jasmine.createSpy('stop');
    (app as any).qrCameraControls = { stop };
    const payload = `busbooking:v1:12:${'a'.repeat(64)}`;
    await app.scanQrPayload(payload);
    expect(stop).toHaveBeenCalled();
    const call = fetchSpy.calls.allArgs().find(args => String(args[0]) === '/tickets/check-in');
    expect(JSON.parse(String(call?.[1]?.body))).toEqual({ trip_id: 42, qr_payload: payload });
    expect(app.message).toContain('Vé #12 hợp lệ');
    expect(app.qrPayload).toBe('');
    await app.scanQrPayload('https://example.test/unrelated');
    expect(fetchSpy.calls.allArgs().filter(args => String(args[0]) === '/tickets/check-in').length).toBe(1);
    expect(app.qrCameraError).toContain('không phải vé BusBooking');
  });

  it('saves only the requested profile fields and starts verified email change', async () => {
    const sent: Array<{ path: string; body: Record<string, unknown> }> = [];
    (window.fetch as jasmine.Spy).and.callFake(async (input, init) => {
      const path = String(input);
      sent.push({ path, body: init?.body ? JSON.parse(String(init.body)) as Record<string, unknown> : {} });
      const result = path === '/users/me'
        ? { email: 'synthetic@example.test', full_name: 'Synthetic User', phone: null, address: 'Sample street' }
        : { status: 'verification_sent' };
      return new Response(JSON.stringify(result), { status: 200 });
    });
    const app = TestBed.createComponent(App).componentInstance;
    app.token = 'synthetic-token'; app.role = 'USER';
    app.profileName = 'Synthetic User'; app.profilePhone = ''; app.profileAddress = 'Sample street';
    await app.saveProfile();
    expect(sent[0]).toEqual({ path: '/users/me', body: {
      full_name: 'Synthetic User', phone: null, address: 'Sample street',
    } });
    app.profileEmail = 'new@example.test'; app.emailPassword = 'Synthetic!123';
    await app.requestEmailChange();
    expect(sent[1]).toEqual({ path: '/auth/request-email-change', body: {
      email: 'new@example.test', current_password: 'Synthetic!123',
    } });
    expect(app.emailPassword).toBe('');
    expect(app.emailChangePending).toBeTrue();
  });

  it('ends the browser session when its one-hour access token expires', async () => {
    (window.fetch as jasmine.Spy).and.callFake(async input => {
      const path = String(input);
      const body = path === '/auth/login' ? { token: 'synthetic-token', expires_in: 3600 }
        : path === '/auth/me' ? { role: 'USER' }
        : path === '/users/me' ? { email: 'synthetic@example.test', full_name: 'Synthetic User', phone: null, address: null } : [];
      return new Response(JSON.stringify(body), { status: 200 });
    });
    const fixture = TestBed.createComponent(App);
    const app = fixture.componentInstance;
    app.email = 'synthetic@example.test';
    app.password = 'Synthetic!123';
    await app.login();
    expect(app.token).toBe('synthetic-token');
    expect(sessionStorage.getItem('busbooking.webSession')).toContain('synthetic-token');
    app['startSessionTimer'](0.01);
    await new Promise(resolve => setTimeout(resolve, 30));
    expect(app.token).toBe('');
    expect(app.showLogin).toBeTrue();
    expect(app.authNotice).toContain('hết hạn');
    expect(sessionStorage.getItem('busbooking.webSession')).toBeNull();
  });

  it('restores the same session after a page reload without extending its deadline', async () => {
    const fetchSpy = window.fetch as jasmine.Spy;
    fetchSpy.and.callFake(async input => {
      const path = String(input);
      const body = path === '/auth/login' ? { token: 'reload-token', expires_in: 3600 }
        : path === '/auth/me' ? { role: 'USER' }
        : path === '/users/me' ? { email: 'synthetic@example.test', full_name: 'Synthetic User', phone: null, address: null } : [];
      return new Response(JSON.stringify(body), { status: 200 });
    });
    const first = TestBed.createComponent(App);
    first.detectChanges();
    first.componentInstance.email = 'synthetic@example.test';
    first.componentInstance.password = 'Synthetic!123';
    await first.componentInstance.login();
    const stored = sessionStorage.getItem('busbooking.webSession');
    expect(stored).toBeTruthy();
    first.destroy();

    const reloaded = TestBed.createComponent(App);
    reloaded.detectChanges();
    for (let attempt = 0; attempt < 50 && reloaded.componentInstance.role !== 'USER'; attempt++)
      await new Promise(resolve => setTimeout(resolve, 20));
    reloaded.detectChanges();
    expect(reloaded.componentInstance.token).toBe('reload-token');
    expect(reloaded.componentInstance.role).toBe('USER');
    expect(sessionStorage.getItem('busbooking.webSession')).toBe(stored);
    expect(fetchSpy.calls.allArgs().filter(args => String(args[0]) === '/auth/login').length).toBe(1);
    reloaded.componentInstance.logout();
    expect(sessionStorage.getItem('busbooking.webSession')).toBeNull();
  });

  it('keeps the saved session when Auth is temporarily unavailable', async () => {
    sessionStorage.setItem('busbooking.webSession', JSON.stringify({ token: 'saved-token', expiresAt: Date.now() + 3600000 }));
    (window.fetch as jasmine.Spy).and.returnValue(Promise.resolve(new Response(JSON.stringify({ error: 'Authentication service unavailable' }), { status: 503 })));
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    for (let attempt = 0; attempt < 50 && !fixture.componentInstance.message; attempt++)
      await new Promise(resolve => setTimeout(resolve, 20));
    expect(fixture.componentInstance.token).toBe('saved-token');
    expect(sessionStorage.getItem('busbooking.webSession')).toContain('saved-token');
    fixture.destroy();
  });
});
