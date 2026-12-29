import { DecimalPipe, DatePipe } from '@angular/common';
import { Component, EventEmitter, Input, OnInit, Output } from '@angular/core';
import { FormsModule } from '@angular/forms';

type Row = { id: string; name?: string; phone?: string; status?: string; city?: string;
  seat_code?: string;
  origin_station_id?: string; destination_station_id?: string; distance_km?: string; duration_min?: number;
  is_active?: boolean; operator_id?: string; plate_number?: string; bus_type?: string; total_seats?: number;
  route_id?: string; bus_id?: string; origin_city?: string; destination_city?: string;
  departure_time?: string; base_price?: string; driver_id?: string; assignment_status?: string };

@Component({
  selector: 'app-admin-management',
  imports: [FormsModule, DatePipe, DecimalPipe],
  templateUrl: './admin-management.html',
  styleUrl: './admin-management.scss'
})
export class AdminManagement implements OnInit {
  @Input({ required: true }) token = '';
  @Output() tripSelected = new EventEmitter<number>();
  operators: Row[] = [];
  stations: Row[] = [];
  routes: Row[] = [];
  vehicles: Row[] = [];
  trips: Row[] = [];
  tripOffset = 0;
  busy = false;
  notice = '';
  error = '';
  operatorName = ''; operatorPhone = '';
  stationName = ''; stationCity = ''; stationAddress = '';
  routeOrigin = 0; routeDestination = 0; routeDistance = 0; routeMinutes = 0;
  vehicleOperator = 0; vehiclePlate = ''; vehicleType = ''; vehicleSeats = 20;
  seatVehicle = 0; seatCode = ''; seatFloor = 1; seatRow = 1; seatCol = 1;
  tripRoute = 0; tripVehicle = 0; tripDeparture = ''; tripPrice = 0;
  assignmentDriver = 0;

  ngOnInit(): void { void this.load(); }

  private async api(path: string, method = 'GET', body?: unknown, key?: string): Promise<any> {
    const response = await fetch(path, { method, cache: 'no-store', headers: {
      authorization: `Bearer ${this.token}`,
      ...(body ? { 'content-type': 'application/json' } : {}),
      ...(key ? { 'Idempotency-Key': key } : {})
    }, body: body ? JSON.stringify(body) : undefined });
    const data = await response.json().catch(() => null);
    if (!response.ok) throw new Error(data?.error || `HTTP ${response.status}`);
    return data;
  }

  async load(): Promise<void> {
    this.error = '';
    try {
      const [operators, stations, routes, vehicles, trips] = await Promise.all([
        this.api('/operators?limit=100'), this.api('/stations?limit=100'), this.api('/routes?limit=100'),
        this.api('/admin/vehicles'), this.api(`/admin/trips?limit=100&offset=${this.tripOffset}`)
      ]);
      this.operators = operators; this.stations = stations; this.routes = routes;
      this.vehicles = vehicles; this.trips = trips;
    } catch (error) { this.error = error instanceof Error ? error.message : 'Không tải được dữ liệu quản trị.'; }
  }

  private async run(action: () => Promise<string>): Promise<void> {
    if (this.busy) return;
    this.busy = true; this.error = ''; this.notice = '';
    try { this.notice = await action(); await this.load(); }
    catch (error) { this.error = error instanceof Error ? error.message : 'Thao tác thất bại.'; }
    finally { this.busy = false; }
  }

  createOperator(): void { void this.run(async () => {
    await this.api('/admin/operators', 'POST', { name: this.operatorName.trim(), phone: this.operatorPhone.trim() || null });
    this.operatorName = ''; this.operatorPhone = ''; return 'Đã tạo nhà xe.';
  }); }
  toggleOperator(row: Row): void { void this.run(async () => {
    await this.api(`/admin/operators/${row.id}`, 'PATCH', { status: row.status === 'ACTIVE' ? 'INACTIVE' : 'ACTIVE' });
    return 'Đã cập nhật nhà xe.';
  }); }
  createStation(): void { void this.run(async () => {
    await this.api('/admin/stations', 'POST', { name: this.stationName.trim(), city: this.stationCity.trim(), address: this.stationAddress.trim() });
    this.stationName = ''; this.stationCity = ''; this.stationAddress = ''; return 'Đã tạo bến xe.';
  }); }
  createRoute(): void { void this.run(async () => {
    await this.api('/admin/routes', 'POST', { origin_station_id: this.routeOrigin,
      destination_station_id: this.routeDestination, distance_km: this.routeDistance, duration_min: this.routeMinutes });
    return 'Đã tạo tuyến.';
  }); }
  toggleRoute(row: Row): void { void this.run(async () => {
    await this.api(`/admin/routes/${row.id}`, 'PATCH', { is_active: !row.is_active });
    return 'Đã cập nhật tuyến.';
  }); }
  createVehicle(): void { void this.run(async () => {
    const vehicle = await this.api('/admin/vehicles', 'POST', { operator_id: this.vehicleOperator,
      plate_number: this.vehiclePlate.trim(), bus_type: this.vehicleType.trim(), total_seats: this.vehicleSeats });
    this.seatVehicle = Number(vehicle.id); this.vehiclePlate = '';
    return `Đã tạo xe #${vehicle.id}. Hãy thêm đủ ${vehicle.total_seats} ghế trước khi tạo chuyến.`;
  }); }
  toggleVehicle(row: Row): void { void this.run(async () => {
    await this.api(`/admin/vehicles/${row.id}`, 'PATCH', { status: row.status === 'ACTIVE' ? 'RETIRED' : 'ACTIVE' });
    return 'Đã cập nhật xe.';
  }); }
  addSeat(): void { void this.run(async () => {
    await this.api('/admin/seat-layouts', 'POST', { vehicle_id: this.seatVehicle,
      seat_code: this.seatCode.trim().toUpperCase(), floor: this.seatFloor, row_no: this.seatRow, col_no: this.seatCol });
    this.seatCode = ''; this.seatCol++; return 'Đã thêm ghế.';
  }); }
  fillSeats(): void { void this.run(async () => {
    const vehicle = this.vehicles.find(item => Number(item.id) === Number(this.seatVehicle));
    if (!vehicle) throw new Error('Chọn xe trong danh sách trước.');
    const existing = await this.api(`/admin/seat-layouts?vehicle_id=${vehicle.id}`) as Row[];
    const codes = new Set(existing.map(item => item.seat_code));
    let added = 0;
    for (let index = 1; index <= Number(vehicle.total_seats); index++) {
      const code = `A${String(index).padStart(2, '0')}`;
      if (codes.has(code)) continue;
      await this.api('/admin/seat-layouts', 'POST', { vehicle_id: Number(vehicle.id), seat_code: code,
        floor: 1, row_no: Math.ceil(index / 4), col_no: ((index - 1) % 4) + 1 });
      added++;
    }
    return `Đã thêm ${added} ghế mặc định.`;
  }); }
  createTrip(): void { void this.run(async () => {
    const trip = await this.api('/admin/trips', 'POST', { route_id: this.tripRoute, bus_id: this.tripVehicle,
      departure_time: new Date(this.tripDeparture).toISOString(), base_price: this.tripPrice });
    this.tripSelected.emit(Number(trip.id));
    return `Đã tạo chuyến #${trip.id}. Hãy phân công tài xế và đợi nhận chuyến để mở bán.`;
  }); }
  assignDriver(row: Row): void { void this.run(async () => {
    await this.api(`/admin/trips/${row.id}/assignment`, 'PUT', { driver_id: this.assignmentDriver,
      vehicle_id: Number(row.bus_id) }, crypto.randomUUID());
    this.assignmentDriver = 0;
    return `Đã phân công chuyến #${row.id}. Tài xế cần nhận chuyến.`;
  }); }
  page(delta: number): void { this.tripOffset = Math.max(0, this.tripOffset + delta * 100); void this.load(); }
}
