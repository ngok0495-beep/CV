import { DatePipe, DecimalPipe } from '@angular/common';
import { ChangeDetectorRef, Component, ElementRef, EventEmitter, Input, OnChanges, OnInit, Output, ViewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';

type Trip = { id: string; origin_city: string; destination_city: string; departure_time: string;
  arrival_time: string; base_price: string; available_seats: number };
type Seat = { seat_code: string; price: string; status: string };
type Passenger = { seat_code: string; passenger_name: string; passenger_phone: string };
type Booking = { id: string; status: string; trip_id?: string; total_amount?: string;
  seats?: { seat_code: string; passenger_name: string }[] };
type FeaturedRoute = { origin_city: string; destination_city: string; next_departure: string; trip_count: number };

function localDate(offsetDays = 0): string {
  const date = new Date(Date.now() + 7 * 3600000);
  date.setUTCDate(date.getUTCDate() + offsetDays);
  return date.toISOString().slice(0, 10);
}

export function vietnamDate(value: string): string {
  return new Date(Date.parse(value) + 7 * 3600000).toISOString().slice(0, 10);
}

@Component({
  selector: 'app-booking-search',
  imports: [FormsModule, DatePipe, DecimalPipe],
  templateUrl: './booking-search.html',
  styleUrl: './booking-search.scss',
})
export class BookingSearch implements OnInit, OnChanges {
  constructor(private readonly changeDetector: ChangeDetectorRef) {}

  @ViewChild('seatPanel') private seatPanel?: ElementRef<HTMLElement>;
  @Input() token = '';
  @Output() loginRequested = new EventEmitter<void>();
  @Output() bookingCreated = new EventEmitter<string>();

  from = '';
  to = '';
  travelDate = localDate(1);
  passengers = 1;
  trips: Trip[] = [];
  featuredRoutes: FeaturedRoute[] = [];
  cities: string[] = [];
  seats: Seat[] = [];
  selectedTrip: Trip | null = null;
  selectedSeats: string[] = [];
  passengerDetails: Passenger[] = [];
  searched = false;
  resultFrom = '';
  resultTo = '';
  resultDate = '';
  resultPassengers = 1;
  busy = false;
  error = '';
  notice = '';
  checkoutUrl = '';
  bookingId = '';
  returnedBooking: Booking | null = null;
  returnPaymentSucceeded = false;
  checkingReturn = false;
  returnError = '';
  private bookingKey = '';
  private searchController: AbortController | null = null;
  readonly returnBookingId = (() => {
    const id = new URLSearchParams(window.location.search).get('booking_id') ?? '';
    return /^[1-9]\d*$/.test(id) ? id : '';
  })();

  get minDate(): string { return localDate(); }
  get displayRoutes(): FeaturedRoute[] {
    return this.featuredRoutes.filter(route =>
      !/^(P\d+-|Origin-|Destination-)/i.test(route.origin_city)
      && !/^(P\d+-|Origin-|Destination-)/i.test(route.destination_city)).slice(0, 4);
  }
  get total(): number {
    return this.passengerDetails.reduce((sum, item) => sum + Number(this.seats.find(seat => seat.seat_code === item.seat_code)?.price ?? 0), 0);
  }
  get readyToBook(): boolean {
    return this.selectedSeats.length === this.passengers && this.passengerDetails.every(item =>
      item.passenger_name.trim().length > 0 && item.passenger_phone.trim().length > 0);
  }

  swapCities(): void { [this.from, this.to] = [this.to, this.from]; }

  ngOnInit(): void { void this.loadRoutes(); }
  ngOnChanges(): void {
    this.returnedBooking = null;
    this.returnPaymentSucceeded = false;
    if (this.returnBookingId && this.token && !this.checkingReturn && !this.returnedBooking)
      void this.checkReturnedBooking();
  }

  async checkReturnedBooking(): Promise<void> {
    if (!this.returnBookingId || !this.token || this.checkingReturn) return;
    const ownerToken = this.token;
    this.checkingReturn = true; this.returnError = '';
    try {
      for (let attempt = 0; attempt < 20; attempt++) {
        const booking = await this.authorized(`/bookings/${this.returnBookingId}`) as Booking;
        if (this.token !== ownerToken) return;
        this.returnedBooking = booking;
        if (booking.status === 'CONFIRMED') {
          this.bookingCreated.emit(booking.id);
          break;
        }
        if (booking.status !== 'AWAITING_PAYMENT' && booking.status !== 'PENDING_HOLD') break;
        if (new URLSearchParams(window.location.search).get('payment') === 'cancel') break;
        await new Promise(resolve => setTimeout(resolve, 500));
      }
      if (this.returnedBooking?.status === 'AWAITING_PAYMENT') {
        const checkout = await this.authorized(`/bookings/${this.returnBookingId}/checkout`, 'POST') as
          { payment_id: string; checkout_url: string };
        this.checkoutUrl = checkout.checkout_url;
        const payment = await this.authorized(`/payments/${checkout.payment_id}`) as { status: string };
        this.returnPaymentSucceeded = payment.status === 'SUCCEEDED';
      }
    } catch (error) { this.returnError = this.readError(error); }
    finally {
      this.checkingReturn = false;
      if (this.token && this.token !== ownerToken) void this.checkReturnedBooking();
    }
  }

  async retryCheckout(): Promise<void> {
    if (!this.returnBookingId || !this.token) { this.loginRequested.emit(); return; }
    this.returnError = '';
    try {
      const checkout = await this.authorized(`/bookings/${this.returnBookingId}/checkout`, 'POST') as { checkout_url: string };
      this.openCheckout(checkout.checkout_url);
    } catch (error) { this.returnError = this.readError(error); }
  }

  private async loadRoutes(): Promise<void> {
    try {
      const response = await fetch('/trips/locations', { cache: 'no-store' });
      if (!response.ok) return;
      this.featuredRoutes = await response.json() as FeaturedRoute[];
      this.cities = [...new Set(this.featuredRoutes.flatMap(route => [route.origin_city, route.destination_city]))]
        .filter(city => !/^(P\d+-|Origin-|Destination-)/i.test(city))
        .sort((a, b) => a.localeCompare(b, 'vi'));
    } catch { /* Search still works if suggestions are temporarily unavailable. */ }
  }

  async chooseRoute(route: FeaturedRoute): Promise<void> {
    this.from = route.origin_city; this.to = route.destination_city;
    this.travelDate = vietnamDate(route.next_departure);
    await this.search();
  }

  async search(): Promise<void> {
    this.searchController?.abort();
    this.searchController = null;
    this.busy = false;
    this.error = ''; this.notice = ''; this.checkoutUrl = ''; this.bookingId = '';
    this.selectedTrip = null; this.selectedSeats = []; this.passengerDetails = []; this.trips = [];
    this.searched = false;
    if (!this.from.trim() || !this.to.trim() || this.from.trim().toLowerCase() === this.to.trim().toLowerCase()) {
      this.error = 'Vui lòng chọn hai địa điểm khác nhau.'; return;
    }
    if (!this.travelDate || this.travelDate < this.minDate || this.passengers < 1 || this.passengers > 4) {
      this.error = 'Ngày đi hoặc số hành khách không hợp lệ.'; return;
    }
    const controller = new AbortController();
    this.searchController = controller;
    this.busy = true;
    try {
      const from = this.from.trim(), to = this.to.trim(), date = this.travelDate, passengers = this.passengers;
      const query = new URLSearchParams({ from, to, date, passengers: String(passengers) });
      const response = await fetch(`/trips/search?${query}`, { cache: 'no-store', signal: controller.signal });
      if (this.searchController !== controller) return;
      if (!response.ok) throw new Error(`Không thể tìm chuyến (HTTP ${response.status}).`);
      const trips = await response.json() as Trip[];
      if (this.searchController !== controller) return;
      this.trips = trips;
      this.resultFrom = from; this.resultTo = to; this.resultDate = date; this.resultPassengers = passengers;
      this.searched = true;
    } catch (error) {
      if (this.searchController === controller && !controller.signal.aborted) this.error = this.readError(error);
    } finally {
      if (this.searchController === controller) { this.busy = false; this.searchController = null; }
    }
  }

  async chooseTrip(trip: Trip): Promise<void> {
    this.selectedTrip = trip; this.selectedSeats = []; this.passengerDetails = [];
    this.checkoutUrl = ''; this.bookingId = ''; this.error = ''; this.notice = ''; this.bookingKey = crypto.randomUUID();
    this.busy = true;
    try {
      const response = await fetch(`/trips/${trip.id}/seats`, { cache: 'no-store' });
      if (!response.ok) throw new Error(`Không thể tải sơ đồ ghế (HTTP ${response.status}).`);
      this.seats = await response.json() as Seat[];
    } catch (error) { this.error = this.readError(error); this.seats = []; }
    finally {
      this.busy = false;
      this.changeDetector.detectChanges();
      this.seatPanel?.nativeElement.scrollIntoView({
        behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth',
        block: 'start',
      });
    }
  }

  toggleSeat(seat: Seat): void {
    if (seat.status !== 'AVAILABLE' || this.busy) return;
    if (this.selectedSeats.includes(seat.seat_code))
      this.selectedSeats = this.selectedSeats.filter(code => code !== seat.seat_code);
    else if (this.selectedSeats.length < this.passengers)
      this.selectedSeats = [...this.selectedSeats, seat.seat_code];
    this.passengerDetails = this.selectedSeats.map(code =>
      this.passengerDetails.find(item => item.seat_code === code) ?? { seat_code: code, passenger_name: '', passenger_phone: '' });
    this.checkoutUrl = ''; this.bookingId = '';
  }

  async book(): Promise<void> {
    if (!this.selectedTrip || !this.token) { this.loginRequested.emit(); return; }
    if (!this.readyToBook) { this.error = 'Chọn đủ ghế và nhập thông tin cho từng hành khách.'; return; }
    this.busy = true; this.error = ''; this.notice = '';
    try {
      const response = await this.authorized('/bookings', 'POST', {
        trip_id: Number(this.selectedTrip.id),
        seats: this.passengerDetails.map(item => ({ seat_code: item.seat_code,
          passenger_name: item.passenger_name.trim(), passenger_phone: item.passenger_phone.trim() })),
      }, this.bookingKey);
      let booking = response as Booking;
      this.bookingId = booking.id;
      for (let attempt = 0; booking.status === 'PENDING_HOLD' && attempt < 10; attempt++) {
        await new Promise(resolve => setTimeout(resolve, 1000));
        booking = await this.authorized(`/bookings/${booking.id}`) as Booking;
      }
      if (booking.status === 'AWAITING_PAYMENT') {
        const checkout = await this.authorized(`/bookings/${booking.id}/checkout`, 'POST') as { checkout_url: string };
        this.notice = `Đã giữ ${this.selectedSeats.length} ghế. Đang chuyển đến thanh toán thử nghiệm.`;
        this.openCheckout(checkout.checkout_url);
      } else if (booking.status === 'CONFIRMED') {
        this.notice = 'Đơn đã được xác nhận. Vé sẽ xuất hiện trong tài khoản của bạn.';
        this.bookingCreated.emit(booking.id);
      } else throw new Error(`Đơn #${booking.id} đang ở trạng thái ${booking.status}. Hãy kiểm tra lại trước khi đặt tiếp.`);
    } catch (error) { this.error = this.readError(error); }
    finally { this.busy = false; }
  }

  private openCheckout(url: string): void {
    const target = new URL(url, window.location.origin);
    const localSandbox = target.origin === window.location.origin && /^\/sandbox\/checkout\/[^/]+$/.test(target.pathname);
    const stripeTest = target.protocol === 'https:' && target.hostname === 'checkout.stripe.com';
    if (!localSandbox && !stripeTest)
      throw new Error('Địa chỉ thanh toán không hợp lệ.');
    this.checkoutUrl = url;
    this.navigateTo(target.href);
  }

  private navigateTo(url: string): void { window.location.assign(url); }

  private async authorized(path: string, method = 'GET', body?: unknown, key?: string): Promise<unknown> {
    const response = await fetch(path, { method, cache: 'no-store', headers: {
      authorization: `Bearer ${this.token}`,
      ...(body ? { 'content-type': 'application/json' } : {}),
      ...(key ? { 'Idempotency-Key': key } : {}),
    }, body: body ? JSON.stringify(body) : undefined });
    const data = await response.json().catch(() => null);
    if (!response.ok) throw new Error((data as { error?: string } | null)?.error ?? `HTTP ${response.status}`);
    return data;
  }
  private readError(error: unknown): string { return error instanceof Error ? error.message : 'Không thể kết nối. Vui lòng thử lại.'; }
}
