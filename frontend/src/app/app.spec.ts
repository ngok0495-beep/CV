import { TestBed } from '@angular/core/testing';
import { App } from './app';

describe('App', () => {
  beforeEach(async () => {
    spyOn(window, 'fetch').and.resolveTo(new Response('[]', { status: 200 }));
    await TestBed.configureTestingModule({
      imports: [App],
    }).compileComponents();
  });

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

  it('ends the browser session when its one-hour access token expires', async () => {
    (window.fetch as jasmine.Spy).and.callFake(async input => {
      const path = String(input);
      const body = path === '/auth/login' ? { token: 'synthetic-token', expires_in: 3600 }
        : path === '/auth/me' ? { role: 'USER' } : [];
      return new Response(JSON.stringify(body), { status: 200 });
    });
    const fixture = TestBed.createComponent(App);
    const app = fixture.componentInstance;
    app.email = 'synthetic@example.test';
    app.password = 'Synthetic!123';
    await app.login();
    expect(app.token).toBe('synthetic-token');
    app['startSessionTimer'](0.01);
    await new Promise(resolve => setTimeout(resolve, 30));
    expect(app.token).toBe('');
    expect(app.showLogin).toBeTrue();
    expect(app.authNotice).toContain('hết hạn');
  });
});
