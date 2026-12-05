import { DatePipe } from '@angular/common';
import { Component } from '@angular/core';
import { FormsModule } from '@angular/forms';

type Assignment = { id: string; trip_id: string; starts_at: string; status: string };
type Details = { trip: Record<string, string> };
type Passenger = { seat_code: string; passenger_name: string | null; status: string };

@Component({
  selector: 'app-root',
  imports: [DatePipe, FormsModule],
  templateUrl: './app.html',
  styleUrl: './app.scss'
})
export class App {
  email = '';
  password = '';
  token = '';
  assignments: Assignment[] = [];
  selected: Assignment | null = null;
  details: Details | null = null;
  manifest: Passenger[] = [];
  incidentKind = '';
  incidentDescription = '';
  busy = false;
  message = '';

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
      await this.api('/drivers/me');
      await this.refresh();
    } catch (error) { this.logout(); this.message = this.error(error); }
    finally { this.busy = false; }
  }

  async refresh(): Promise<void> {
    try {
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

  logout(): void { this.token = ''; this.assignments = []; this.selected = null; this.details = null; this.manifest = []; }
  private async run(action: () => Promise<void>): Promise<void> {
    this.busy = true; this.message = '';
    try { await action(); } catch (error) { this.message = this.error(error); }
    finally { this.busy = false; }
  }
  private error(error: unknown): string { return error instanceof Error ? error.message : 'Không thể kết nối. Hãy thử lại.'; }
}
