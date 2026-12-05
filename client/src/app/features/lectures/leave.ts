import { Component, computed, inject, signal } from '@angular/core';
import { Api, FormState, Notify, errorMessage } from '../../core/api';
import { HolidayRow, LeaveRow } from '../../core/models';
import { UI, today } from '../../shared/ui';

/**
 * Student leave and academy holidays. Approved leave marks a student "on leave" (excused) instead of absent, so it
 * does not lower their attendance. Holidays are days with no classes expected.
 */
@Component({
  selector: 'app-leave',
  imports: [UI],
  template: `
    <div class="page-header">
      <div>
        <div class="page-kicker">CLASSES AND ATTENDANCE</div>
        <h1>Leave & holidays</h1>
        <p>Students ask for leave from their portal; approved leave counts as excused, not absent. Holidays need no lectures.</p>
      </div>
      <div class="page-actions">
        <button type="button" class="secondary" (click)="openHoliday()">＋ Holiday</button>
        <button type="button" class="primary" (click)="openLeave()">＋ Record leave</button>
      </div>
    </div>
    @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }

    <div class="lv-grid">
      <section class="surface">
        <div class="lv-head">
          <h3>Leave</h3>
          <select [ngModel]="status()" (ngModelChange)="status.set($event)" aria-label="Status">
            <option value="">All</option><option value="Pending">Waiting</option><option value="Approved">Approved</option><option value="Rejected">Rejected</option>
          </select>
        </div>
        @for (l of shownLeaves(); track l.id) {
          <article class="lv-row">
            <div class="lv-main">
              <strong>{{ l.studentName }}</strong> <small>{{ l.course }}</small>
              <div>{{ l.fromDate | day }}{{ l.days > 1 ? ' – ' + (l.toDate | day) : '' }} · {{ l.days }} {{ l.days === 1 ? 'day' : 'days' }}</div>
              <small class="lv-reason">{{ l.reason }}</small>
            </div>
            <div class="lv-actions">
              @if (l.status === 'Pending') {
                <button type="button" class="table-action" (click)="decide(l, true)">Approve</button>
                <button type="button" class="table-action danger-text" (click)="decide(l, false)">Reject</button>
              } @else {
                <span class="lv-status" [class]="'lv-status ' + l.status.toLowerCase()">{{ l.status }}</span>
                <button type="button" class="table-action" (click)="removeLeave(l)">Delete</button>
              }
            </div>
          </article>
        } @empty {
          <p class="empty"><app-empty>No leave {{ status() === 'Pending' ? 'waiting' : 'yet' }}.</app-empty></p>
        }
      </section>

      <section class="surface">
        <h3>Holidays</h3>
        @for (h of holidays(); track h.id) {
          <div class="lv-holiday" [class.past]="h.date < todayDate">
            <span><b>{{ h.date | day }}</b> {{ h.name }}</span>
            <button type="button" class="icon-x" (click)="removeHoliday(h)" [attr.aria-label]="'Delete ' + h.name">✕</button>
          </div>
        } @empty {
          <p class="muted small">No holidays added.</p>
        }
      </section>
    </div>

    @if (leaveForm.open()) {
      <app-modal title="Record leave" saveLabel="Save as approved" [busy]="leaveForm.busy()" [error]="leaveForm.error()" (closed)="leaveForm.close()" (saved)="saveLeave()">
        <label for="lvS">Student *</label>
        <input id="lvS" list="lvStudents" [(ngModel)]="leave.student" placeholder="Type a name" autocomplete="off" />
        <datalist id="lvStudents">
          @for (s of students(); track s.id) { <option [value]="s.name + ' · ' + s.course"></option> }
        </datalist>
        <div class="lv-two">
          <div><label for="lvF">From *</label><input id="lvF" type="date" [(ngModel)]="leave.fromDate" /></div>
          <div><label for="lvT">To *</label><input id="lvT" type="date" [(ngModel)]="leave.toDate" /></div>
        </div>
        <label for="lvR">Reason *</label>
        <input id="lvR" [(ngModel)]="leave.reason" maxlength="500" placeholder="e.g. Fever, doctor's note given" />
        <p class="helper">Absences already marked on these days become "on leave".</p>
      </app-modal>
    }

    @if (holidayForm.open()) {
      <app-modal title="Add a holiday" saveLabel="Add" [busy]="holidayForm.busy()" [error]="holidayForm.error()" (closed)="holidayForm.close()" (saved)="saveHoliday()">
        <label for="hD">Date *</label><input id="hD" type="date" [(ngModel)]="holiday.date" />
        <label for="hN">Name *</label><input id="hN" [(ngModel)]="holiday.name" maxlength="120" placeholder="e.g. Diwali" />
      </app-modal>
    }
  `,
  styles: [`
    .lv-grid { display: grid; grid-template-columns: minmax(0, 1fr) 320px; gap: 16px; align-items: start; }
    .lv-grid h3 { margin: 0 0 8px; font-size: 15px; }
    .lv-head { display: flex; justify-content: space-between; align-items: center; gap: 8px; }
    .lv-row { display: flex; justify-content: space-between; gap: 10px; padding: 10px 0; border-top: 1px solid #f1f3f7; font-size: 13px; }
    .lv-main small { color: #6d7186; }
    .lv-reason { display: block; margin-top: 2px; }
    .lv-actions { display: flex; flex-direction: column; align-items: flex-end; gap: 4px; }
    .lv-status { font-size: 11px; font-weight: 700; padding: 2px 8px; border-radius: 999px; }
    .lv-status.approved { background: #e5f6ee; color: #17784c; }
    .lv-status.rejected { background: #fde8e8; color: #b42318; }
    .lv-holiday { display: flex; justify-content: space-between; align-items: center; padding: 6px 0; border-top: 1px solid #f1f3f7; font-size: 13px; }
    .lv-holiday.past { opacity: .55; }
    .icon-x { border: 0; background: transparent; color: #8a8ea3; cursor: pointer; font: inherit; }
    .lv-two { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
    @media (max-width: 900px) { .lv-grid { grid-template-columns: 1fr; } }
  `],
})
export class LeaveComponent {
  private readonly api = inject(Api);
  private readonly notify = inject(Notify);
  protected readonly todayDate = today();
  protected readonly leaves = signal<LeaveRow[]>([]);
  protected readonly students = signal<{ id: string; name: string; course: string }[]>([]);
  protected readonly holidays = signal<HolidayRow[]>([]);
  protected readonly status = signal('');
  protected readonly error = signal('');
  protected readonly leaveForm = new FormState();
  protected readonly holidayForm = new FormState();
  protected leave = { student: '', fromDate: today(), toDate: today(), reason: '' };
  protected holiday = { date: today(), name: '' };
  protected readonly shownLeaves = computed(() => (this.status() ? this.leaves().filter(l => l.status === this.status()) : this.leaves()));

  constructor() {
    this.load();
  }

  private load(): void {
    this.api.get<{ leaves: LeaveRow[]; students: { id: string; name: string; course: string }[] }>('leaves').subscribe({
      next: r => { this.leaves.set(r.leaves); this.students.set(r.students); },
      error: e => this.error.set(errorMessage(e)),
    });
    this.api.get<HolidayRow[]>('holidays').subscribe({ next: h => this.holidays.set(h), error: e => this.error.set(errorMessage(e)) });
  }

  protected openLeave(): void {
    this.leave = { student: '', fromDate: today(), toDate: today(), reason: '' };
    this.leaveForm.show();
  }

  protected saveLeave(): void {
    const l = this.leave;
    const student = this.students().find(s => `${s.name} · ${s.course}` === l.student) ?? this.students().find(s => s.name.toLowerCase() === l.student.trim().toLowerCase());
    if (!student) return this.leaveForm.fail('Pick the student from the list.');
    this.leaveForm.submit(this.api.post('leaves', { studentId: student.id, fromDate: l.fromDate, toDate: l.toDate, reason: l.reason }), () => {
      this.notify.success('Leave recorded');
      this.load();
    });
  }

  protected decide(l: LeaveRow, approve: boolean): void {
    this.api.post(`leaves/${l.id}/decide`, { approve }).subscribe({
      next: () => { this.notify.success(approve ? `Leave approved for ${l.studentName}` : 'Leave rejected'); this.load(); },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  protected removeLeave(l: LeaveRow): void {
    if (!confirm(`Delete ${l.studentName}'s leave?${l.status === 'Approved' ? ' Days marked "on leave" go back to absent.' : ''}`)) return;
    this.api.delete(`leaves/${l.id}`).subscribe({ next: () => { this.notify.success('Leave deleted'); this.load(); }, error: e => this.error.set(errorMessage(e)) });
  }

  protected openHoliday(): void {
    this.holiday = { date: today(), name: '' };
    this.holidayForm.show();
  }

  protected saveHoliday(): void {
    this.holidayForm.submit(this.api.post('holidays', this.holiday), () => { this.notify.success('Holiday added'); this.load(); });
  }

  protected removeHoliday(h: HolidayRow): void {
    if (!confirm(`Delete the holiday "${h.name}"?`)) return;
    this.api.delete(`holidays/${h.id}`).subscribe({ next: () => this.load(), error: e => this.error.set(errorMessage(e)) });
  }
}
