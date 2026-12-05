import { DatePipe, JsonPipe } from '@angular/common';
import { Component } from '@angular/core';
import { FormsModule } from '@angular/forms';

type Assignment = { id: string; trip_id: string; starts_at: string; status: string };
type Details = { trip: Record<string, string> };
type Passenger = { seat_code: string; passenger_name: string | null; status: string };
type EmployeeTrip = { id: string; origin_city: string; destination_city: string; departure_time: string; status: string };
type Shift = { id: string; starts_at: string; ends_at: string; status: string };
type CounterBooking = { id: string; trip_id: string; status: string; total_amount: string };

@Component({
  selector: 'app-root',
  imports: [DatePipe, JsonPipe, FormsModule],
  templateUrl: './app.html',
  styleUrl: './app.scss'
})
export class App {
  email = '';
  password = '';
  token = '';
  role: 'DRIVER' | 'EMPLOYEE' | '' = '';
  assignments: Assignment[] = [];
  selected: Assignment | null = null;
  details: Details | null = null;
  manifest: Passenger[] = [];
  incidentKind = '';
  incidentDescription = '';
  busy = false;
  message = '';
  employeeTrips: EmployeeTrip[] = [];
  employeeShifts: Shift[] = [];
  counterBookings: CounterBooking[] = [];
  employeeTripId = 0;
  selectedShiftId = 0;
  customerUserId = 0;
  seatCode = '';
  passengerName = '';
  passengerPhone = '';
  qrPayload = '';
  checkoutUrl = '';
  cancelBookingId = 0;
  cancelReason = '';
  shiftReport: Record<string, string> | null = null;

  private async api(path: string, method = 'GET', body?: unknown, key?: string): Promise<unknown> {
    const response = await fetch(path, { method, cache: 'no-store', headers: {
      ...(body ? { 'content-type': 'application/json' } : {}),
      ...(this.token ? { authorization: `Bearer ${this.token}` } : {}),
      ...(key ? { 'Idempotency-Key': key } : {}),
    }, body: body ? JSON.stringify(body) : undefined });
    const data = await response.json().catch(() => null);
    if (!response.ok) throw new Error((data as { error?: string } | null)?.error || `HTTP ${response.status}`);
    return data;
  }

  async login(): Promise<void> {
    this.busy = true; this.message = '';
    try {
      const session = await this.api('/auth/login', 'POST', { email: this.email, password: this.password }) as { token: string };
      this.token = session.token; this.password = '';
      const account = await this.api('/auth/me') as { role: string };
      if (account.role !== 'DRIVER' && account.role !== 'EMPLOYEE') throw new Error('Trang này dành cho tài xế và nhân viên.');
      this.role = account.role;
      await this.api(account.role === 'DRIVER' ? '/drivers/me' : '/employees/me');
      await this.refresh();
    } catch (error) { this.logout(); this.message = this.error(error); }
    finally { this.busy = false; }
  }

  async refresh(): Promise<void> {
    try {
      if (this.role === 'EMPLOYEE') {
        const [trips, shifts, bookings] = await Promise.all([
          this.api('/employee/trips'), this.api('/employees/me/shifts'), this.api('/employee/bookings')]);
        this.employeeTrips = trips as EmployeeTrip[];
        this.employeeShifts = shifts as Shift[];
        this.counterBookings = bookings as CounterBooking[];
        if (!this.employeeTripId && this.employeeTrips.length) this.employeeTripId = Number(this.employeeTrips[0].id);
        if (!this.selectedShiftId && this.employeeShifts.length) this.selectedShiftId = Number(this.employeeShifts[0].id);
        return;
      }
      this.assignments = await this.api('/drivers/me/assignments') as Assignment[];
      if (this.selected) {
        this.selected = this.assignments.find(item => item.id === this.selected?.id) || null;
        if (this.selected) await this.select(this.selected);
        else { this.details = null; this.manifest = []; }
      }
    } catch (error) { this.message = this.error(error); }
  }

  async select(item: Assignment): Promise<void> {
    this.selected = item; this.details = null; this.manifest = []; this.message = '';
    try {
      this.details = await this.api(`/driver/trips/${item.trip_id}`) as Details;
      if (item.status === 'ACCEPTED') this.manifest = await this.api(`/driver/trips/${item.trip_id}/manifest`) as Passenger[];
    } catch (error) { this.message = this.error(error); }
  }
  chooseEmployeeTrip(item: EmployeeTrip): void { this.employeeTripId = Number(item.id); this.shiftReport = null; }
  chooseShift(item: Shift): void { this.selectedShiftId = Number(item.id); this.shiftReport = null; }

  async assignmentAction(action: 'accept' | 'decline'): Promise<void> {
    if (!this.selected) return;
    await this.run(async () => {
      await this.api(`/assignments/${this.selected!.id}/${action}`, 'POST');
      await this.refresh();
      this.message = action === 'accept' ? 'Đã nhận chuyến.' : 'Đã từ chối chuyến.';
    });
  }

  async tripAction(action: 'depart' | 'complete'): Promise<void> {
    if (!this.selected) return;
    await this.run(async () => {
      await this.api(`/driver/trips/${this.selected!.trip_id}/${action}`, 'POST');
      await this.select(this.selected!);
      this.message = action === 'depart' ? 'Chuyến đã khởi hành.' : 'Chuyến đã hoàn thành.';
    });
  }

  async reportIncident(): Promise<void> {
    if (!this.selected) return;
    await this.run(async () => {
      await this.api(`/driver/trips/${this.selected!.trip_id}/incidents`, 'POST',
        { kind: this.incidentKind.trim(), description: this.incidentDescription.trim() }, crypto.randomUUID());
      this.incidentKind = ''; this.incidentDescription = '';
      this.message = 'Đã ghi nhận sự cố.';
    });
  }

  async clock(action: 'clock-in' | 'clock-out'): Promise<void> {
    if (!this.selectedShiftId) return;
    await this.run(async () => {
      await this.api(`/shifts/${this.selectedShiftId}/${action}`, 'POST');
      await this.refresh();
      this.message = action === 'clock-in' ? 'Đã vào ca.' : 'Đã kết thúc ca.';
    });
  }

  async boarding(action: 'open' | 'close'): Promise<void> {
    if (!this.employeeTripId) return;
    await this.run(async () => {
      await this.api(`/employee/trips/${this.employeeTripId}/boarding/${action}`, 'POST');
      await this.refresh();
      this.message = action === 'open' ? 'Đã mở boarding.' : 'Đã đóng boarding.';
    });
  }

  async sell(): Promise<void> {
    if (!this.employeeTripId || !this.customerUserId) return;
    await this.run(async () => {
      const booking = await this.api('/employee/bookings', 'POST', {
        customer_user_id: Number(this.customerUserId), trip_id: Number(this.employeeTripId),
        seats: [{ seat_code: this.seatCode.trim(), passenger_name: this.passengerName.trim(), passenger_phone: this.passengerPhone.trim() }],
      }, crypto.randomUUID()) as { id: string };
      const checkout = await this.api(`/employee/bookings/${booking.id}/checkout`, 'POST') as { checkout_url: string };
      this.checkoutUrl = checkout.checkout_url;
      await this.refresh();
      this.message = 'Đã giữ ghế. Mở trang thanh toán sandbox để xác nhận.';
    });
  }

  async checkIn(): Promise<void> {
    if (!this.employeeTripId) return;
    await this.run(async () => {
      await this.api('/tickets/check-in', 'POST', { trip_id: Number(this.employeeTripId), qr_payload: this.qrPayload.trim() }, crypto.randomUUID());
      this.qrPayload = '';
      this.message = 'Check-in thành công.';
    });
  }

  async loadShiftReport(): Promise<void> {
    if (!this.selectedShiftId) return;
    await this.run(async () => {
      this.shiftReport = await this.api(`/employee/reports/shift/${this.selectedShiftId}`) as Record<string, string>;
    });
  }

  async requestCancellation(): Promise<void> {
    if (!this.cancelBookingId) return;
    await this.run(async () => {
      await this.api(`/employee/bookings/${this.cancelBookingId}/cancel-request`, 'POST', { reason: this.cancelReason.trim() }, crypto.randomUUID());
      this.cancelReason = '';
      this.message = 'Yêu cầu hủy đã được ghi nhận để xem xét.';
    });
  }

  logout(): void { this.token = ''; this.role = ''; this.assignments = []; this.selected = null; this.details = null; this.manifest = []; this.employeeTrips = []; this.employeeShifts = []; this.counterBookings = []; this.shiftReport = null; this.checkoutUrl = ''; }
  private async run(action: () => Promise<void>): Promise<void> {
    this.busy = true; this.message = '';
    try { await action(); } catch (error) { this.message = this.error(error); }
    finally { this.busy = false; }
  }
  private error(error: unknown): string { return error instanceof Error ? error.message : 'Không thể kết nối. Hãy thử lại.'; }
}
