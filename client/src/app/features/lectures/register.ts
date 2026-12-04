import { Component, inject, signal } from '@angular/core';
import { Api, apiUrl, errorMessage } from '../../core/api';
import { RegisterPage } from '../../core/models';
import { UI, today } from '../../shared/ui';

/** The monthly attendance register of a course: students down, days across, like the paper register. */
@Component({
  selector: 'app-register',
  imports: [UI],
  template: `
    <div class="page-header">
      <div>
        <div class="page-kicker">CLASSES AND ATTENDANCE</div>
        <h1>Attendance register</h1>
        <p>P present · L late · A absent · E on leave · H holiday. A day with several lectures shows how many were attended, e.g. 2/3.</p>
      </div>
      <div class="page-actions">
        @if (page()?.register; as r) { <a class="primary" [href]="excelUrl(r.courseId)" download>⤓ Excel</a> }
        <button type="button" class="secondary" (click)="print()">⎙ Print</button>
      </div>
    </div>

    <div class="filter-bar">
      <select [ngModel]="courseId()" (ngModelChange)="courseId.set($event); load()" aria-label="Course">
        @for (c of page()?.courses ?? []; track c.id) { <option [value]="c.id">{{ c.name }}</option> }
      </select>
      <input type="month" [max]="thisMonth" [ngModel]="month()" (ngModelChange)="month.set($event); load()" aria-label="Month" />
    </div>
    @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }

    @if (page()?.register; as r) {
      <section class="surface rg-wrap">
        <h3 class="rg-title">{{ r.courseName }} · {{ monthName(r.month) }}</h3>
        @if (r.days.length && r.students.length) {
          <div class="table-scroll">
            <table class="rg">
              <thead>
                <tr>
                  <th class="rg-name">Student</th>
                  @for (d of r.days; track d.date) {
                    <th [class.rg-h]="d.holiday" [title]="d.holiday ?? (d.lectures + (d.lectures === 1 ? ' lecture' : ' lectures'))">
                      {{ d.date.slice(8, 10) }}<small>{{ weekday(d.date) }}</small>
                    </th>
                  }
                  <th>Attended</th><th>%</th>
                </tr>
              </thead>
              <tbody>
                @for (s of r.students; track s.id) {
                  <tr>
                    <td class="rg-name">{{ s.name }}</td>
                    @for (d of r.days; track d.date) {
                      <td [class]="'rg-cell ' + cellClass(s.cells[d.date], d.holiday)">{{ s.cells[d.date] ?? (d.holiday ? 'H' : '') }}</td>
                    }
                    <td>{{ s.attended }}/{{ s.lectures }}</td>
                    <td [class.negative]="s.percent !== null && s.percent < 75"><strong>{{ s.percent === null ? '—' : s.percent + '%' }}</strong></td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        } @else {
          <p class="empty">No lectures with this course in {{ monthName(r.month) }}.</p>
        }
      </section>
    } @else if (page() && !page()!.courses.length) {
      <div class="surface empty">Add courses first.</div>
    }
  `,
  styles: [`
    .filter-bar { display: flex; gap: 8px; margin-bottom: 14px; flex-wrap: wrap; }
    .rg-title { margin: 0 0 10px; font-size: 15px; }
    .rg { border-collapse: collapse; font-size: 12px; }
    .rg th, .rg td { border: 1px solid #eceef5; padding: 5px 6px; text-align: center; white-space: nowrap; }
    .rg th { background: #f8f8ff; font-weight: 700; }
    .rg th small { display: block; font-weight: 400; color: #8a8ea3; font-size: 10px; }
    .rg .rg-name { text-align: left; position: sticky; left: 0; background: #fff; min-width: 140px; font-weight: 600; }
    .rg th.rg-name { background: #f8f8ff; }
    .rg-h { background: #f3f4f8 !important; color: #8a8ea3; }
    .rg-cell.p { color: #17784c; font-weight: 700; }
    .rg-cell.l { color: #8a5a00; font-weight: 700; background: #fffaf0; }
    .rg-cell.a { color: #b42318; font-weight: 700; background: #fff6f6; }
    .rg-cell.e { color: #3b6fd4; font-weight: 700; background: #f3f7ff; }
    .rg-cell.m { color: #8a5a00; }
    .rg-cell.h { color: #a4a9bb; background: #f6f7fa; }
    @media print { .filter-bar, .page-actions { display: none; } }
  `],
})
export class RegisterComponent {
  private readonly api = inject(Api);
  protected readonly thisMonth = today().slice(0, 7);
  protected readonly page = signal<RegisterPage | null>(null);
  protected readonly courseId = signal('');
  protected readonly month = signal(this.thisMonth);
  protected readonly error = signal('');

  constructor() {
    this.load();
  }

  protected load(): void {
    this.api.get<RegisterPage>('lectures/register', { courseId: this.courseId() || null, month: this.month() }).subscribe({
      next: p => { this.error.set(''); this.page.set(p); if (p.register) this.courseId.set(p.register.courseId); },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  protected excelUrl(courseId: string): string {
    return apiUrl('lectures/register/excel', { courseId, month: this.month() });
  }

  protected print(): void {
    window.print();
  }

  protected cellClass(cell: string | undefined, holiday: string | null): string {
    if (!cell) return holiday ? 'h' : '';
    return cell.includes('/') ? 'm' : cell.toLowerCase();
  }

  protected weekday(date: string): string {
    return new Date(`${date}T00:00:00Z`).toLocaleDateString('en-IN', { weekday: 'short', timeZone: 'UTC' });
  }

  protected monthName(month: string): string {
    return new Date(`${month}-01T00:00:00Z`).toLocaleDateString('en-IN', { month: 'long', year: 'numeric', timeZone: 'UTC' });
  }
}
