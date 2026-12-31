import { DatePipe, JsonPipe, DecimalPipe } from '@angular/common';
import { Component, ElementRef, OnDestroy, OnInit, ViewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HubConnection, HubConnectionBuilder, HttpTransportType } from '@microsoft/signalr';
import { BookingSearch } from './booking-search';
import { AdminManagement } from './admin-management';

type Assignment = { id: string; trip_id: string; starts_at: string; status: string };
type Details = { trip: Record<string, string> };
type Passenger = { seat_code: string; passenger_name: string | null; status: string };
type EmployeeTrip = { id: string; origin_city: string; destination_city: string; departure_time: string; status: string };
type Shift = { id: string; starts_at: string; ends_at: string; status: string };
type CounterBooking = { id: string; trip_id: string; status: string; total_amount: string };
type CancelReview = { id: string; booking_id: string; employee_id: string; operator_id: string;
  reason: string; status: string; requested_at: string; decision_reason: string | null;
  trip_id: string; total_amount: string; booking_status: string };
type UserTicket = { id: string; booking_id: string; trip_id: string; seat_code: string; status: string };
type UserBooking = { id: string; trip_id: string; total_amount: string; status: string; created_at: string };
type UserProfile = { email: string; full_name: string; phone: string | null; address: string | null };
type TrackingAction = { actor_id: number; actor_role: string; action: string; created_at: string };
type RevenueRow = { currency: string; gross_amount: string; refunded_amount: string; net_amount: string; };
type TripReportRow = { trip_id: string; operator_id: string; booking_count: string; confirmed_count: string;
  net_revenue_vnd: string; issued_tickets: string; checked_in_tickets: string };
type AuditRow = { id: string; source: string; actor_id: string; actor_role: string; action: string;
  resource: string; target_id: string | null; status_code: number; correlation_id: string; occurred_at: string };
type StoredSession = { token: string; expiresAt: number };
const sessionKey = 'busbooking.webSession';
const ticketQrPattern = /^busbooking:v1:[1-9]\d*:[0-9a-f]{64}$/i;

class ApiError extends Error {
  constructor(readonly status: number, message: string) { super(message); }
}

@Component({
  selector: 'app-root',
  imports: [DatePipe, JsonPipe, DecimalPipe, FormsModule, BookingSearch, AdminManagement],
  templateUrl: './app.html',
  styleUrl: './app.scss'
})
export class App implements OnInit, OnDestroy {
  @ViewChild('qrCameraVideo') private qrCameraVideo?: ElementRef<HTMLVideoElement>;
  email = '';
  password = '';
  showLogin = false;
  authMode: 'login' | 'register' | 'forgot' | 'reset' = 'login';
  resetToken = '';
  resetPassword = '';
  resetConfirm = '';
  fullName = '';
  phone = '';
  confirmPassword = '';
  authError = '';
  authNotice = '';
  token = '';
  role: 'ADMIN' | 'DRIVER' | 'EMPLOYEE' | 'USER' | '' = '';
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
  cancelReviews: CancelReview[] = [];
  reviewReason = '';
  userTickets: UserTicket[] = [];
  selectedTicketId = '';
  ticketQrUrl = '';
  ticketQrError = '';
  private ticketQrRequest = 0;
  ticketIssuanceNotice = '';
  private ticketIssueRequest = 0;
  userBookings: UserBooking[] = [];
  cancelQuote: { booking_id: string; fee_vnd: number; refund_amount_vnd: number } | null = null;
  userProfile: UserProfile | null = null;
  emailConfirmed = false;
  verificationToken = '';
  profileName = '';
  profilePhone = '';
  profileAddress = '';
  profileEmail = '';
  emailPassword = '';
  emailCode = '';
  emailChangePending = false;
  profileNotice = '';
  profileError = '';
  userTripId = 0;
  adminTripId = 0;
  adminAssignment: { id: string; driver_id: string; status: string; vehicle_id: string } | null = null;
  replacementDriverId = 0;
  adminTripCancelReason = '';
  adminActions: TrackingAction[] = [];
  adminFromDate = new Date(Date.now() - 7 * 86400000).toISOString().slice(0, 10);
  adminToDate = new Date().toISOString().slice(0, 10);
  adminOperatorId = '';
  revenueRows: RevenueRow[] = [];
  tripReportRows: TripReportRow[] = [];
  paymentDifference: string | null = null;
  auditRows: AuditRow[] = [];
  auditActorId = '';
  auditTargetId = '';
  auditRole = '';
  auditSource = '';
  auditCorrelation = '';
  auditCursor: { before: string; before_id: string } | null = null;
  employeeTripId = 0;
  selectedShiftId = 0;
  customerUserId = 0;
  seatCode = '';
  passengerName = '';
  passengerPhone = '';
  qrPayload = '';
  qrCameraActive = false;
  qrCameraError = '';
  private qrCameraControls: { stop(): void } | null = null;
  private qrCameraRequest = 0;
  private qrScanPending = false;
  checkoutUrl = '';
  cancelBookingId = 0;
  cancelReason = '';
  shiftReport: Record<string, string> | null = null;
  tracking: { tripId: number; sequence: number; latitude: number; longitude: number; simulatedAt: string;
    progressPercent: number; routeDistanceMeters: number; distanceTraveledMeters: number;
    routeSource: string; status?: string; stale?: boolean; isSimulated: boolean } | null = null;
  trackingStatus = 'Chưa kết nối';
  private trackingHub: HubConnection | null = null;
  private trackingTripId = 0;
  private staleTimer: ReturnType<typeof setInterval> | null = null;
  private sessionTimer: ReturnType<typeof setTimeout> | null = null;

  openTickets(): void {
    if (this.role !== 'USER') {
      this.authMode = 'login';
      this.showLogin = true;
      return;
    }
    document.getElementById('my-tickets')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  ngOnInit(): void { void this.restoreSession(); }

  private async restoreSession(): Promise<void> {
    let saved: StoredSession | null = null;
    try { saved = JSON.parse(sessionStorage.getItem(sessionKey) ?? 'null') as StoredSession | null; }
    catch { try { sessionStorage.removeItem(sessionKey); } catch { /* Storage may be unavailable. */ } return; }
    if (!saved) return;
    if (typeof saved.token !== 'string' || !saved.token || !Number.isFinite(saved.expiresAt) || saved.expiresAt <= Date.now()) {
      try { sessionStorage.removeItem(sessionKey); } catch { /* Storage may be unavailable. */ }
      return;
    }
    this.token = saved.token;
    this.startSessionTimer(Math.max(0.001, (saved.expiresAt - Date.now()) / 1000));
    try {
      const account = await this.api('/auth/me') as { role: string };
      if (this.token !== saved.token) return;
      if (account.role !== 'ADMIN' && account.role !== 'DRIVER' && account.role !== 'EMPLOYEE' && account.role !== 'USER')
        throw new Error('Vai trò không hợp lệ.');
      this.role = account.role;
      if (account.role === 'DRIVER' || account.role === 'EMPLOYEE')
        await this.api(account.role === 'DRIVER' ? '/drivers/me' : '/employees/me');
      if (this.token !== saved.token) return;
      await this.refresh();
    } catch (error) {
      if (this.token !== saved.token) return;
      if (error instanceof ApiError && (error.status === 401 || error.status === 403)) this.logout();
      else this.message = 'Dịch vụ tạm thời chưa sẵn sàng. Vui lòng thử tải lại trang.';
    }
  }

  private async api(path: string, method = 'GET', body?: unknown, key?: string): Promise<unknown> {
    const response = await fetch(path, { method, cache: 'no-store', headers: {
      ...(body ? { 'content-type': 'application/json' } : {}),
      ...(this.token ? { authorization: `Bearer ${this.token}` } : {}),
      ...(key ? { 'Idempotency-Key': key } : {}),
    }, body: body ? JSON.stringify(body) : undefined });
    const data = await response.json().catch(() => null);
    if (!response.ok) throw new ApiError(response.status, (data as { error?: string } | null)?.error || `HTTP ${response.status}`);
    return data;
  }

  async login(): Promise<void> {
    this.busy = true; this.authError = ''; this.authNotice = '';
    try {
      const session = await this.api('/auth/login', 'POST', { email: this.email, password: this.password }) as { token: string; expires_in: number };
      const expiresAt = Date.now() + session.expires_in * 1000;
      this.token = session.token; this.password = '';
      this.startSessionTimer(session.expires_in);
      const account = await this.api('/auth/me') as { role: string };
      if (account.role !== 'ADMIN' && account.role !== 'DRIVER' && account.role !== 'EMPLOYEE' && account.role !== 'USER')
        throw new Error('Vai trò này chưa có trang theo dõi.');
      this.role = account.role;
      if (account.role === 'DRIVER' || account.role === 'EMPLOYEE')
        await this.api(account.role === 'DRIVER' ? '/drivers/me' : '/employees/me');
      if (this.token !== session.token) throw new Error('Phiên đăng nhập đã hết hạn.');
      try { sessionStorage.setItem(sessionKey, JSON.stringify({ token: session.token, expiresAt } satisfies StoredSession)); }
      catch { /* Browsers that block storage can still use this tab until the token expires. */ }
      await this.refresh();
      this.showLogin = false;
    } catch (error) { this.logout(); this.authError = this.error(error); }
    finally { this.busy = false; }
  }

  async register(): Promise<void> {
    this.authError = ''; this.authNotice = '';
    if (this.password !== this.confirmPassword) { this.authError = 'Hai mật khẩu chưa khớp.'; return; }
    this.busy = true;
    try {
      await this.api('/auth/register', 'POST', {
        email: this.email.trim(), password: this.password, full_name: this.fullName.trim(), phone: this.phone.trim() || null,
      });
      this.password = ''; this.confirmPassword = ''; this.authMode = 'login';
      this.authNotice = 'Tài khoản đã được tạo. Hãy đăng nhập để tiếp tục đặt vé.';
    } catch (error) { this.authError = this.error(error); }
    finally { this.busy = false; }
  }

  async forgotPassword(): Promise<void> {
    this.authError = ''; this.authNotice = '';
    if (!this.email.trim()) { this.authError = 'Nhập email tài khoản.'; return; }
    this.busy = true;
    try {
      await this.api('/auth/forgot-password', 'POST', { email: this.email.trim() });
      this.authNotice = 'Nếu email tồn tại, mã đặt lại mật khẩu sẽ được gửi đến hộp thư.';
      this.authMode = 'reset';
    } catch (error) { this.authError = this.error(error); }
    finally { this.busy = false; }
  }
  async resetAccountPassword(): Promise<void> {
    this.authError = ''; this.authNotice = '';
    if (this.resetPassword.length < 12 || this.resetPassword !== this.resetConfirm) {
      this.authError = 'Mật khẩu cần ít nhất 12 ký tự và hai ô phải khớp.'; return;
    }
    this.busy = true;
    try {
      await this.api('/auth/reset-password', 'POST', { token: this.resetToken.trim(), new_password: this.resetPassword });
      this.resetToken = ''; this.resetPassword = ''; this.resetConfirm = '';
      this.authMode = 'login';
      this.authNotice = 'Đã đặt lại mật khẩu. Hãy đăng nhập bằng mật khẩu mới.';
    } catch (error) { this.authError = this.error(error); }
    finally { this.busy = false; }
  }

  async sendVerification(): Promise<void> {
    this.profileError = ''; this.profileNotice = '';
    try {
      await this.api('/auth/send-verification', 'POST');
      this.profileNotice = 'Nếu dịch vụ email được cấu hình, mã xác thực đã được gửi.';
    } catch (error) { this.profileError = this.error(error); }
  }
  async verifyAccountEmail(): Promise<void> {
    this.profileError = ''; this.profileNotice = '';
    try {
      await this.api('/auth/verify-email', 'POST', { token: this.verificationToken.trim() });
      this.verificationToken = '';
      this.emailConfirmed = true;
      this.profileNotice = 'Email đã được xác thực.';
    } catch (error) { this.profileError = this.error(error); }
  }

  async refresh(): Promise<void> {
    try {
      if (this.role === 'ADMIN') {
        if (this.adminTripId) { await this.loadAdminActions(); void this.watchTrip(this.adminTripId); }
        await this.loadAdminDashboard();
        await this.loadCancelReviews();
        return;
      }
      if (this.role === 'USER') {
        const [profile, tickets, bookings, account] = await Promise.all([
          this.api('/users/me'), this.api('/tickets/me'), this.api('/bookings/me'), this.api('/auth/me')]);
        this.userProfile = profile as UserProfile;
        this.emailConfirmed = (account as { email_confirmed: boolean }).email_confirmed;
        this.profileName = this.userProfile.full_name;
        this.profilePhone = this.userProfile.phone ?? '';
        this.profileAddress = this.userProfile.address ?? '';
        this.profileEmail = this.userProfile.email;
        this.userTickets = tickets as UserTicket[];
        if (this.selectedTicketId && !this.userTickets.some(item => item.id === this.selectedTicketId && item.status === 'ISSUED'))
          this.clearTicketQr();
        this.userBookings = bookings as UserBooking[];
        if (!this.userTripId && this.userTickets.length) this.userTripId = Number(this.userTickets[0].trip_id);
        if (this.userTripId) void this.watchTrip(this.userTripId);
        return;
      }
      if (this.role === 'EMPLOYEE') {
        const [trips, shifts, bookings] = await Promise.all([
          this.api('/employee/trips'), this.api('/employees/me/shifts'), this.api('/employee/bookings')]);
        this.employeeTrips = trips as EmployeeTrip[];
        this.employeeShifts = shifts as Shift[];
        this.counterBookings = bookings as CounterBooking[];
        if (!this.employeeTripId && this.employeeTrips.length) this.employeeTripId = Number(this.employeeTrips[0].id);
        if (this.employeeTripId) void this.watchTrip(this.employeeTripId);
        if (!this.selectedShiftId && this.employeeShifts.length) this.selectedShiftId = Number(this.employeeShifts[0].id);
        return;
      }
      this.assignments = await this.api('/drivers/me/assignments') as Assignment[];
      if (this.selected) {
        this.selected = this.assignments.find(item => item.id === this.selected?.id) || null;
        if (this.selected) await this.select(this.selected);
        else { this.details = null; this.manifest = []; this.stopTracking(); }
      }
    } catch (error) { this.message = this.error(error); }
  }

  async onBookingCreated(bookingId: string): Promise<void> {
    if (this.role !== 'USER' || !bookingId) return;
    const request = ++this.ticketIssueRequest;
    const ownerToken = this.token;
    this.ticketIssuanceNotice = 'Đơn đã xác nhận. Đang phát hành mã QR lên xe...';
    await this.refresh();
    if (request !== this.ticketIssueRequest || this.role !== 'USER' || this.token !== ownerToken) return;
    this.openTickets();
    for (let attempt = 0; attempt < 30; attempt++) {
      if (request !== this.ticketIssueRequest || this.role !== 'USER' || this.token !== ownerToken) return;
      const issued = this.userTickets.find(item => item.booking_id === bookingId && item.status === 'ISSUED');
      if (issued) {
        await this.chooseUserTicket(issued);
        if (request === this.ticketIssueRequest) this.ticketIssuanceNotice = '';
        return;
      }
      await new Promise(resolve => setTimeout(resolve, 500));
      try { this.userTickets = await this.api('/tickets/me') as UserTicket[]; }
      catch { /* Ticket delivery or network may still be catching up. */ }
    }
    if (request === this.ticketIssueRequest)
      this.ticketIssuanceNotice = 'Vé đang được phát hành. Bấm Làm mới nếu mã QR chưa xuất hiện.';
  }

  async saveProfile(): Promise<void> {
    if (this.role !== 'USER') return;
    this.busy = true; this.profileError = ''; this.profileNotice = '';
    try {
      this.userProfile = await this.api('/users/me', 'PATCH', {
        full_name: this.profileName.trim(), phone: this.profilePhone.trim() || null,
        address: this.profileAddress.trim() || null,
      }) as UserProfile;
      this.profileNotice = 'Đã lưu hồ sơ.';
    } catch (error) { this.profileError = this.error(error); }
    finally { this.busy = false; }
  }

  async requestEmailChange(): Promise<void> {
    if (this.role !== 'USER') return;
    this.busy = true; this.profileError = ''; this.profileNotice = '';
    try {
      await this.api('/auth/request-email-change', 'POST', {
        email: this.profileEmail.trim(), current_password: this.emailPassword,
      });
      this.emailPassword = '';
      this.emailChangePending = true;
      this.profileNotice = 'Mã xác minh đã được gửi đến email mới.';
    } catch (error) { this.profileError = this.error(error); }
    finally { this.busy = false; }
  }

  async confirmEmailChange(): Promise<void> {
    if (this.role !== 'USER') return;
    this.busy = true; this.profileError = ''; this.profileNotice = '';
    try {
      await this.api('/auth/confirm-email-change', 'POST', { token: this.emailCode.trim() });
      this.logout();
      this.authMode = 'login';
      this.email = this.profileEmail.trim();
      this.authNotice = 'Email đã được đổi. Hãy đăng nhập lại bằng email mới.';
      this.showLogin = true;
    } catch (error) { this.profileError = this.error(error); }
    finally { this.busy = false; }
  }

  async select(item: Assignment): Promise<void> {
    this.selected = item; this.details = null; this.manifest = []; this.message = '';
    void this.watchTrip(Number(item.trip_id));
    try {
      this.details = await this.api(`/driver/trips/${item.trip_id}`) as Details;
      if (item.status === 'ACCEPTED') this.manifest = await this.api(`/driver/trips/${item.trip_id}/manifest`) as Passenger[];
    } catch (error) { this.message = this.error(error); }
  }
  chooseEmployeeTrip(item: EmployeeTrip): void { this.stopQrCamera(); this.employeeTripId = Number(item.id); this.shiftReport = null; void this.watchTrip(this.employeeTripId); }
  async quoteCancellation(booking: UserBooking): Promise<void> {
    this.cancelQuote = null; this.message = '';
    try {
      this.cancelQuote = await this.api(`/bookings/${booking.id}/cancellation-quote`) as typeof this.cancelQuote;
    } catch (error) { this.message = this.error(error); }
  }
  async cancelBooking(): Promise<void> {
    if (!this.cancelQuote || this.busy) return;
    const id = this.cancelQuote.booking_id;
    this.busy = true; this.message = '';
    try {
      await this.api(`/bookings/${id}/cancel`, 'POST', {
        expectedFeeVnd: this.cancelQuote.fee_vnd,
        expectedRefundAmountVnd: this.cancelQuote.refund_amount_vnd
      });
      this.cancelQuote = null;
      this.message = 'Đã nhận yêu cầu hủy. Tiền sẽ được hoàn theo chính sách hiển thị.';
      await this.refresh();
    } catch (error) { this.message = this.error(error); }
    finally { this.busy = false; }
  }
  async chooseUserTicket(item: UserTicket): Promise<void> {
    this.userTripId = Number(item.trip_id);
    void this.watchTrip(this.userTripId);
    this.clearTicketQr();
    this.selectedTicketId = item.id;
    const requestId = this.ticketQrRequest;
    if (item.status !== 'ISSUED') {
      this.ticketQrError = 'Vé này không còn QR hợp lệ.';
      return;
    }
    try {
      const response = await fetch(`/tickets/${item.id}/qr`, {
        cache: 'no-store', headers: { authorization: `Bearer ${this.token}` },
      });
      if (!response.ok) throw new ApiError(response.status, `Không thể tải QR (HTTP ${response.status}).`);
      const qr = await response.blob();
      if (!qr.type.startsWith('image/svg+xml') || qr.size > 128 * 1024)
        throw new Error('Định dạng QR không hợp lệ.');
      if (requestId !== this.ticketQrRequest || !this.token) return;
      this.ticketQrUrl = URL.createObjectURL(qr);
    } catch (error) {
      if (requestId === this.ticketQrRequest) this.ticketQrError = this.error(error);
    }
  }

  private clearTicketQr(): void {
    this.ticketQrRequest++;
    if (this.ticketQrUrl) URL.revokeObjectURL(this.ticketQrUrl);
    this.ticketQrUrl = '';
    this.ticketQrError = '';
    this.selectedTicketId = '';
  }
  chooseAdminTrip(): void { if (this.adminTripId > 0) { void this.watchTrip(Number(this.adminTripId)); void this.loadAdminActions(); void this.loadAdminAssignment(); } }
  async loadAdminAssignment(): Promise<void> {
    this.adminAssignment = null;
    if (!this.adminTripId || this.role !== 'ADMIN') return;
    try { this.adminAssignment = await this.api(`/admin/trips/${this.adminTripId}/assignment`) as typeof this.adminAssignment; }
    catch { /* A trip may not be assigned yet. */ }
  }
  async replaceDriver(): Promise<void> {
    if (!this.adminTripId || !this.replacementDriverId || this.role !== 'ADMIN') return;
    await this.run(async () => {
      await this.api(`/admin/trips/${this.adminTripId}/assignment/replace`, 'POST',
        { driver_id: this.replacementDriverId }, crypto.randomUUID());
      await this.loadAdminAssignment();
      this.replacementDriverId = 0;
      this.message = 'Đã đổi phân công. Tài xế mới cần nhận chuyến trước khi mở bán lại.';
    });
  }

  private adminPeriod(): string {
    const from = new Date(`${this.adminFromDate}T00:00:00.000Z`);
    const to = new Date(`${this.adminToDate}T00:00:00.000Z`);
    to.setUTCDate(to.getUTCDate() + 1);
    if (Number.isNaN(from.getTime()) || Number.isNaN(to.getTime()) || from >= to)
      throw new Error('Khoảng ngày không hợp lệ.');
    return `from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}`;
  }

  async loadAdminDashboard(): Promise<void> {
    if (this.role !== 'ADMIN') return;
    this.busy = true; this.message = '';
    try {
      const period = this.adminPeriod();
      const operator = this.adminOperatorId.trim() ? `&operator_id=${encodeURIComponent(this.adminOperatorId.trim())}` : '';
      const [revenue, trips] = await Promise.all([
        this.api(`/admin/reports/revenue?${period}${operator}`) as Promise<{ currencies: RevenueRow[] }>,
        this.api(`/admin/reports/trips?${period}${operator}`) as Promise<{ trips: TripReportRow[] }>]);
      this.revenueRows = revenue.currencies;
      this.tripReportRows = trips.trips;
      if (!operator) {
        try {
          const reconcile = await this.api(`/admin/reports/reconciliation?${period}`) as { difference: string };
          this.paymentDifference = reconcile.difference;
        } catch { this.paymentDifference = null; this.message = 'Đối soát Payment tạm thời không khả dụng.'; }
      } else this.paymentDifference = null;
      await this.loadAdminAudit(true);
    } catch (error) { this.message = this.error(error); }
    finally { this.busy = false; }
  }

  async loadAdminAudit(reset = true): Promise<void> {
    if (this.role !== 'ADMIN') return;
    try {
      const filters = new URLSearchParams(this.adminPeriod());
      if (this.auditActorId.trim()) filters.set('actor_id', this.auditActorId.trim());
      if (this.auditTargetId.trim()) filters.set('target_id', this.auditTargetId.trim());
      if (this.auditRole) filters.set('role', this.auditRole);
      if (this.auditSource.trim()) filters.set('source', this.auditSource.trim());
      if (this.auditCorrelation.trim()) filters.set('correlation_id', this.auditCorrelation.trim());
      if (!reset && this.auditCursor) {
        filters.set('before', this.auditCursor.before);
        filters.set('before_id', this.auditCursor.before_id);
      }
      const result = await this.api(`/admin/audit/events?${filters}`) as
        { items: AuditRow[]; next_cursor: { before: string; before_id: string } | null };
      this.auditRows = reset ? result.items : [...this.auditRows, ...result.items];
      this.auditCursor = result.next_cursor;
    } catch (error) { this.message = this.error(error); }
  }

  async rebuildReports(): Promise<void> {
    if (this.role !== 'ADMIN') return;
    this.busy = true;
    try {
      const result = await this.api('/admin/reports/rebuild', 'POST') as { replayed_events: number };
      await this.loadAdminDashboard();
      this.message = `Đã dựng lại ${result.replayed_events} sự kiện báo cáo.`;
    } catch (error) { this.message = this.error(error); }
    finally { this.busy = false; }
  }
  async loadCancelReviews(): Promise<void> {
    if (this.role !== 'ADMIN') return;
    try { this.cancelReviews = await this.api('/admin/cancellation-requests') as CancelReview[]; }
    catch (error) { this.message = this.error(error); }
  }
  async reviewCancellation(item: CancelReview, decision: 'approve' | 'reject'): Promise<void> {
    if (this.role !== 'ADMIN') return;
    if (decision === 'reject' && !this.reviewReason.trim()) { this.message = 'Nhập lý do từ chối.'; return; }
    await this.run(async () => {
      const result = await this.api(`/admin/cancellation-requests/${item.id}/${decision}`, 'POST',
        decision === 'reject' ? { reason: this.reviewReason.trim() } : undefined) as
        { fee_vnd?: number; refund_amount_vnd?: number };
      this.reviewReason = '';
      await this.loadCancelReviews();
      this.message = decision === 'approve'
        ? `Đã duyệt. Phí ${result.fee_vnd} đ, hoàn ${result.refund_amount_vnd} đ.` : 'Đã từ chối yêu cầu.';
    });
  }
  async loadAdminActions(): Promise<void> {
    if (!this.adminTripId || this.role !== 'ADMIN') return;
    try { this.adminActions = await this.api(`/api/tracking/trips/${this.adminTripId}/actions`) as TrackingAction[]; }
    catch (error) { this.message = this.error(error); }
  }
  async adminTrackingAction(action: 'start' | 'stop'): Promise<void> {
    if (!this.adminTripId || this.role !== 'ADMIN') return;
    await this.run(async () => {
      await this.api(`/api/tracking/trips/${this.adminTripId}/${action}`, 'POST');
      await this.loadAdminActions();
      await this.syncTracking(this.adminTripId);
      this.message = action === 'start' ? 'Đã bắt đầu mô phỏng.' : 'Đã dừng mô phỏng.';
    });
  }
  async cancelAdminTrip(): Promise<void> {
    if (this.role !== 'ADMIN' || !this.adminTripId || !this.adminTripCancelReason.trim()) return;
    await this.run(async () => {
      await this.api(`/admin/trips/${this.adminTripId}/cancel`, 'POST', { reason: this.adminTripCancelReason.trim() });
      this.adminTripCancelReason = '';
      this.message = 'Đã hủy chuyến. Các khoản thanh toán sẽ được hoàn và vé sẽ bị vô hiệu.';
      await this.refresh();
    });
  }

  private async watchTrip(tripId: number): Promise<void> {
    if (this.trackingTripId === tripId && this.trackingHub) { await this.syncTracking(tripId); return; }
    await this.stopTracking();
    this.trackingTripId = tripId;
    this.trackingStatus = 'Đang kết nối';
    const hub = new HubConnectionBuilder().withUrl('/hubs/tracking', {
      accessTokenFactory: () => this.token,
      transport: HttpTransportType.WebSockets | HttpTransportType.LongPolling,
    }).withAutomaticReconnect([0, 2000, 5000, 10000]).build();
    this.trackingHub = hub;
    hub.on('LocationUpdated', (value: typeof this.tracking) => {
      if (!value || this.trackingTripId !== tripId) return;
      if (this.tracking && Number(value.sequence) <= Number(this.tracking.sequence)) return;
      this.tracking = value;
      this.trackingStatus = 'Đang cập nhật';
    });
    hub.onreconnecting(() => { this.trackingStatus = 'Mất kết nối, đang thử lại'; });
    hub.onreconnected(async () => {
      try { await hub.invoke('JoinTrip', tripId); await this.syncTracking(tripId); this.trackingStatus = 'Đang cập nhật'; }
      catch { this.trackingStatus = 'Không thể kết nối lại'; }
    });
    hub.onclose(() => { if (this.trackingHub === hub) this.trackingStatus = 'Đã ngắt kết nối'; });
    try {
      await hub.start();
      if (this.trackingHub !== hub) { await hub.stop(); return; }
      await hub.invoke('JoinTrip', tripId);
      await this.syncTracking(tripId);
      this.trackingStatus = 'Đang cập nhật';
      this.staleTimer = setInterval(() => {
        if (this.tracking) this.tracking.stale = Date.now() - Date.parse(this.tracking.simulatedAt) > 10000;
      }, 3000);
    } catch { this.trackingStatus = 'Chưa có vị trí mô phỏng hoặc không có quyền xem'; }
  }

  private async syncTracking(tripId: number): Promise<void> {
    try {
      const latest = await this.api(`/api/tracking/trips/${tripId}/latest`) as NonNullable<typeof this.tracking>;
      if (this.trackingTripId === tripId && (!this.tracking || Number(latest.sequence) >= Number(this.tracking.sequence)))
        this.tracking = latest;
    } catch { /* A trip may not have departed yet. */ }
  }

  private async stopTracking(): Promise<void> {
    this.trackingTripId = 0;
    this.tracking = null;
    if (this.staleTimer) clearInterval(this.staleTimer);
    this.staleTimer = null;
    const hub = this.trackingHub;
    this.trackingHub = null;
    if (hub) await hub.stop();
  }

  ngOnDestroy(): void { this.ticketIssueRequest++; this.stopQrCamera(); this.clearSessionTimer(); this.clearTicketQr(); void this.stopTracking(); }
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

  async trackingAction(action: 'pause' | 'resume'): Promise<void> {
    if (!this.selected || this.role !== 'DRIVER') return;
    await this.run(async () => {
      const result = await this.api(`/api/tracking/trips/${this.selected!.trip_id}/${action}`, 'POST') as { status: string };
      if (this.tracking) this.tracking.status = result.status;
      this.message = action === 'pause' ? 'Đã tạm dừng mô phỏng hành trình.' : 'Đã tiếp tục mô phỏng hành trình.';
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
      this.message = 'Đã giữ ghế. Mở trang thanh toán thử nghiệm để xác nhận.';
    });
  }

  async checkIn(): Promise<void> {
    if (this.role !== 'EMPLOYEE' || !this.employeeTripId || !this.qrPayload.trim()) return;
    await this.run(async () => {
      const result = await this.api('/tickets/check-in', 'POST',
        { trip_id: Number(this.employeeTripId), qr_payload: this.qrPayload.trim() }, crypto.randomUUID()) as { ticket_id: string };
      this.qrPayload = '';
      this.message = `Vé #${result.ticket_id} hợp lệ. Đã xác nhận lên xe.`;
    });
  }

  async startQrCamera(): Promise<void> {
    if (this.role !== 'EMPLOYEE' || !this.employeeTripId || this.qrCameraActive) return;
    if (!window.isSecureContext || !navigator.mediaDevices?.getUserMedia) {
      this.qrCameraError = 'Camera cần HTTPS hoặc localhost và trình duyệt có hỗ trợ.';
      return;
    }
    const video = this.qrCameraVideo?.nativeElement;
    if (!video) return;
    const request = ++this.qrCameraRequest;
    this.qrCameraActive = true;
    this.qrCameraError = '';
    try {
      const { BrowserQRCodeReader } = await import('@zxing/browser');
      if (request !== this.qrCameraRequest) return;
      const controls = await new BrowserQRCodeReader().decodeFromVideoDevice(undefined, video, result => {
        if (request === this.qrCameraRequest && result) void this.scanQrPayload(result.getText());
      });
      if (request !== this.qrCameraRequest || !this.qrCameraActive) controls.stop();
      else this.qrCameraControls = controls;
    } catch (error) {
      if (request === this.qrCameraRequest) {
        this.stopQrCamera();
        this.qrCameraError = error instanceof DOMException && error.name === 'NotAllowedError'
          ? 'Trình duyệt chưa được cấp quyền camera.' : 'Không mở được camera. Bạn có thể nhập nội dung QR bên dưới.';
      }
    }
  }

  stopQrCamera(): void {
    this.qrCameraRequest++;
    this.qrCameraControls?.stop();
    this.qrCameraControls = null;
    this.qrCameraActive = false;
    const video = this.qrCameraVideo?.nativeElement;
    const stream = video?.srcObject as MediaStream | null;
    stream?.getTracks().forEach(track => track.stop());
    if (video) video.srcObject = null;
  }

  async scanQrPayload(payload: string): Promise<void> {
    if (this.role !== 'EMPLOYEE' || !this.employeeTripId || this.qrScanPending) return;
    if (!ticketQrPattern.test(payload.trim())) {
      this.qrCameraError = 'QR này không phải vé BusBooking hợp lệ.';
      return;
    }
    this.qrScanPending = true;
    this.qrCameraError = '';
    this.stopQrCamera();
    this.qrPayload = payload.trim();
    try { await this.checkIn(); }
    finally { this.qrScanPending = false; }
  }

  async loadShiftReport(): Promise<void> {
    if (!this.selectedShiftId) return;
    await this.run(async () => {
      this.shiftReport = await this.api(`/employee/reports/shifts/${this.selectedShiftId}`) as Record<string, string>;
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

  private startSessionTimer(seconds: number): void {
    this.clearSessionTimer();
    if (!Number.isFinite(seconds) || seconds <= 0) throw new Error('Thời hạn phiên đăng nhập không hợp lệ.');
    this.sessionTimer = setTimeout(() => {
      this.logout();
      this.authNotice = 'Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.';
      this.showLogin = true;
    }, seconds * 1000);
  }

  private clearSessionTimer(): void {
    if (this.sessionTimer !== null) clearTimeout(this.sessionTimer);
    this.sessionTimer = null;
  }

  logout(): void { this.ticketIssueRequest++; this.ticketIssuanceNotice = ''; this.stopQrCamera(); this.clearSessionTimer(); this.clearTicketQr(); try { sessionStorage.removeItem(sessionKey); } catch { /* Storage may be unavailable. */ } void this.stopTracking(); this.token = ''; this.role = ''; this.assignments = []; this.selected = null; this.details = null; this.manifest = []; this.employeeTrips = []; this.employeeShifts = []; this.counterBookings = []; this.cancelReviews = []; this.userTickets = []; this.userBookings = []; this.cancelQuote = null; this.userProfile = null; this.emailPassword = ''; this.emailCode = ''; this.emailChangePending = false; this.userTripId = 0; this.adminTripId = 0; this.adminActions = []; this.shiftReport = null; this.checkoutUrl = ''; }
  private async run(action: () => Promise<void>): Promise<void> {
    this.busy = true; this.message = '';
    try { await action(); } catch (error) { this.message = this.error(error); }
    finally { this.busy = false; }
  }
  private error(error: unknown): string { return error instanceof Error ? error.message : 'Không thể kết nối. Hãy thử lại.'; }
}
