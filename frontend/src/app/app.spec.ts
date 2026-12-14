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
});
