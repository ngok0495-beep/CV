import { TestBed } from '@angular/core/testing';
import { BookingSearch } from './booking-search';

describe('BookingSearch', () => {
  it('finds a live route, loads seats and calculates the selected fare', async () => {
    const nextDeparture = new Date(Date.now() + 2 * 86400000).toISOString();
    const route = { origin_city: 'Hà Nội', destination_city: 'Hải Phòng', next_departure: nextDeparture, trip_count: 1 };
    const trip = { id: '42', origin_city: route.origin_city, destination_city: route.destination_city,
      departure_time: route.next_departure, arrival_time: new Date(Date.parse(nextDeparture) + 2 * 3600000).toISOString(), base_price: '180000', available_seats: 2 };
    const fetchSpy = spyOn(window, 'fetch').and.callFake(async input => {
      const path = String(input);
      const body = path.includes('/trips/locations') ? [route] : path.includes('/trips/search') ? [trip]
        : [{ seat_code: 'A1', price: '180000', status: 'AVAILABLE' }, { seat_code: 'A2', price: '180000', status: 'HELD' }];
      return new Response(JSON.stringify(body), { status: 200, headers: { 'content-type': 'application/json' } });
    });
    await TestBed.configureTestingModule({ imports: [BookingSearch] }).compileComponents();
    const fixture = TestBed.createComponent(BookingSearch);
    fixture.detectChanges();
    await fixture.whenStable();
    await new Promise(resolve => setTimeout(resolve, 0));
    const component = fixture.componentInstance;
    component.from = route.origin_city;
    fixture.detectChanges();
    const citySelectors = fixture.nativeElement.querySelectorAll('.place-field select') as NodeListOf<HTMLSelectElement>;
    expect(citySelectors.length).toBe(2);
    expect(Array.from(citySelectors[0].options).map(option => option.value)).toContain(route.destination_city);
    expect(citySelectors[0].options.length).toBe(3);
    expect(citySelectors[1].options.length).toBe(3);
    await component.chooseRoute(route);
    expect(component.trips.length).toBe(1);
    expect(fetchSpy.calls.allArgs().some(args => String(args[0]).includes('passengers=1'))).toBeTrue();
    const scrollSpy = spyOn(HTMLElement.prototype, 'scrollIntoView');
    await component.chooseTrip(trip);
    expect(fixture.nativeElement.querySelector('.seat-panel #seat-title').textContent).toContain('42');
    expect(scrollSpy).toHaveBeenCalledWith({
      behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth', block: 'start',
    });
    component.toggleSeat(component.seats[1]);
    expect(component.selectedSeats.length).toBe(0);
    component.toggleSeat(component.seats[0]);
    expect(component.selectedSeats).toEqual(['A1']);
    expect(component.total).toBe(180000);
  });

  it('sends selected passengers to Booking and exposes sandbox checkout', async () => {
    let sent: { trip_id: number; seats: { seat_code: string; passenger_name: string; passenger_phone: string }[] } | null = null;
    spyOn(window, 'fetch').and.callFake(async (input, init) => {
      const path = String(input);
      let body: unknown = [];
      if (path.endsWith('/trips/7/seats')) body = [{ seat_code: 'A1', price: '150000', status: 'AVAILABLE' }];
      if (path === '/bookings') { sent = JSON.parse(String(init?.body)); body = { id: '99', status: 'AWAITING_PAYMENT' }; }
      if (path === '/bookings/99/checkout') body = { checkout_url: '/sandbox/checkout/99' };
      return new Response(JSON.stringify(body), { status: 200, headers: { 'content-type': 'application/json' } });
    });
    await TestBed.configureTestingModule({ imports: [BookingSearch] }).compileComponents();
    const component = TestBed.createComponent(BookingSearch).componentInstance;
    component.token = 'synthetic-token';
    await component.chooseTrip({ id: '7', origin_city: 'Đà Nẵng', destination_city: 'Huế',
      departure_time: new Date(Date.now() + 86400000).toISOString(), arrival_time: new Date(Date.now() + 90000000).toISOString(),
      base_price: '150000', available_seats: 1 });
    component.toggleSeat(component.seats[0]);
    component.passengerDetails[0].passenger_name = 'Synthetic Passenger';
    component.passengerDetails[0].passenger_phone = '0000000000';
    await component.book();
    expect(JSON.stringify(sent)).toEqual(JSON.stringify({ trip_id: 7,
      seats: [{ seat_code: 'A1', passenger_name: 'Synthetic Passenger', passenger_phone: '0000000000' }] }));
    expect(component.checkoutUrl).toBe('/sandbox/checkout/99');
  });
});
