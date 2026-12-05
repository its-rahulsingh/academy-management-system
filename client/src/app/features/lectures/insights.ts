import { Component, computed, inject, signal } from '@angular/core';
import { Api, errorMessage } from '../../core/api';
import { LectureInsights } from '../../core/models';
import { UI } from '../../shared/ui';

/**
 * Attendance over the last weeks: the weekly trend, courses and subjects from lowest attendance, each teacher against
 * the timetable, and the students below 75% for the office to follow up.
 */
@Component({
  selector: 'app-insights',
  imports: [UI],
  template: `
    <div class="page-header">
      <div>
        <div class="page-kicker">CLASSES AND ATTENDANCE</div>
        <h1>Attendance insights</h1>
        <p>Trends, the courses and subjects that need attention, teachers against the timetable, and students below {{ data()?.threshold ?? 75 }}%.</p>
      </div>
      <div class="page-actions">
        <select [ngModel]="weeks()" (ngModelChange)="weeks.set(+$event); load()" aria-label="Period">
          <option [ngValue]="4">Last 4 weeks</option><option [ngValue]="8">Last 8 weeks</option><option [ngValue]="13">Last 3 months</option><option [ngValue]="26">Last 6 months</option>
        </select>
      </div>
    </div>
    @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }

    @if (data(); as d) {
      <div class="stats four">
        <article class="stat purple"><div class="stat-top">LECTURES</div><div class="stat-value">{{ d.summary.lectures }}</div><small>{{ d.from | day }} – {{ d.to | day }}</small></article>
        <article class="stat green"><div class="stat-top">ATTENDANCE</div><div class="stat-value">{{ pct(d.summary.percent) }}</div><small>of marked students, leave not counted</small></article>
        <article class="stat amber"><div class="stat-top">TIMETABLE</div><div class="stat-value">{{ d.summary.planned ? d.summary.planned - d.summary.missed + '/' + d.summary.planned : '—' }}</div><small>{{ d.summary.planned ? d.summary.missed + ' planned classes not held' : 'Add the timetable to compare' }}</small></article>
        <article class="stat pink"><div class="stat-top">BELOW {{ d.threshold }}%</div><div class="stat-value">{{ d.summary.lowAttendance }}</div><small>students to follow up</small></article>
      </div>

      <section class="surface">
        <h3 class="in-title">Week by week</h3>
        <div class="in-weeks" role="img" [attr.aria-label]="'Weekly attendance: ' + weeklyText()">
          @for (w of d.weekly; track w.weekStart) {
            <div class="in-week" [title]="(w.weekStart | day) + ': ' + pct(w.percent) + ', ' + w.lectures + ' lectures'">
              <span class="in-val">{{ w.percent === null ? '' : w.percent + '%' }}</span>
              <span class="in-bar"><i [style.height.%]="w.percent ?? 0" [class.low]="w.percent !== null && w.percent < d.threshold"></i></span>
              <small>{{ w.weekStart.slice(8, 10) }}/{{ w.weekStart.slice(5, 7) }}</small>
            </div>
          }
        </div>
      </section>

      <div class="in-two">
        <section class="surface">
          <h3 class="in-title">By course</h3>
          @for (c of d.byCourse; track c.courseId) {
            <div class="in-row"><span>{{ c.name }} <small>{{ c.lectures }} lectures</small></span><b [class.negative]="(c.percent ?? 100) < d.threshold">{{ pct(c.percent) }}</b></div>
            <div class="in-meter"><i [style.width.%]="c.percent ?? 0"></i></div>
          } @empty { <p class="muted small">No roll taken in this period.</p> }
        </section>
        <section class="surface">
          <h3 class="in-title">By subject</h3>
          @for (s of d.bySubject; track s.name) {
            <div class="in-row"><span>{{ s.name }} <small>{{ s.lectures }} lectures</small></span><b [class.negative]="(s.percent ?? 100) < d.threshold">{{ pct(s.percent) }}</b></div>
            <div class="in-meter"><i [style.width.%]="s.percent ?? 0"></i></div>
          } @empty { <p class="muted small">No roll taken in this period.</p> }
        </section>
      </div>

      <section class="surface">
        <h3 class="in-title">Teachers</h3>
        @if (d.teachers.length) {
          <div class="table-scroll">
            <table class="compact">
              <thead><tr><th>TEACHER</th><th>LECTURES</th><th>TIME</th><th>TIMETABLE HELD</th><th>LATE STARTS</th><th>AVG LATE</th><th>ROLL TAKEN</th></tr></thead>
              <tbody>
                @for (t of d.teachers; track t.facultyId) {
                  <tr>
                    <td><strong>{{ t.name }}</strong></td>
                    <td>{{ t.lectures }}</td>
                    <td>{{ hours(t.minutes) }}</td>
                    <td [class.negative]="t.missed > 0">{{ t.planned ? (t.planned - t.missed) + ' of ' + t.planned : '—' }}</td>
                    <td [class.negative]="t.lateStarts > 0">{{ t.planned ? t.lateStarts : '—' }}</td>
                    <td>{{ t.planned ? t.averageLateMinutes + ' min' : '—' }}</td>
                    <td [class.negative]="(t.rollsPercent ?? 100) < 90">{{ pct(t.rollsPercent) }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <p class="helper">A late start is more than 5 minutes after the timetable. A class counts as held when one of its courses had a lecture from half an hour before it until its end.</p>
        } @else {
          <p class="muted small">No lectures in this period.</p>
        }
      </section>

      <section class="surface">
        <h3 class="in-title">Students below {{ d.threshold }}% <small class="muted">(at least 4 lectures marked)</small></h3>
        @if (d.lowAttendance.length) {
          <div class="table-scroll">
            <table class="compact">
              <thead><tr><th>STUDENT</th><th>COURSE</th><th>PHONE</th><th>ATTENDED</th><th>%</th></tr></thead>
              <tbody>
                @for (s of d.lowAttendance; track s.studentId) {
                  <tr><td><strong>{{ s.name }}</strong></td><td>{{ s.course }}</td><td>{{ s.phone || '—' }}</td><td>{{ s.attended }} of {{ s.lectures }}</td><td class="negative"><strong>{{ pct(s.percent) }}</strong></td></tr>
                }
              </tbody>
            </table>
          </div>
        } @else {
          <p class="muted small">Nobody below {{ d.threshold }}%.</p>
        }
      </section>
    } @else if (!error()) {
      <app-skeleton kind="page" />
    }
  `,
  styles: [`
    .surface { margin-bottom: 14px; }
    .in-title { margin: 0 0 10px; font-size: 15px; }
    .in-weeks { display: flex; align-items: flex-end; gap: 6px; height: 160px; }
    .in-week { flex: 1; display: flex; flex-direction: column; align-items: center; height: 100%; min-width: 0; }
    .in-val { font-size: 10px; color: #6d7186; height: 14px; }
    .in-bar { flex: 1; width: 100%; max-width: 36px; display: flex; align-items: flex-end; background: #f3f4fa; border-radius: 6px 6px 0 0; }
    .in-bar i { display: block; width: 100%; background: #5147df; border-radius: 6px 6px 0 0; }
    .in-bar i.low { background: #d92d20; }
    .in-week small { font-size: 10px; color: #8a8ea3; margin-top: 4px; }
    .in-two { display: grid; grid-template-columns: 1fr 1fr; gap: 14px; }
    .in-row { display: flex; justify-content: space-between; font-size: 13px; margin-top: 8px; }
    .in-row small { color: #8a8ea3; }
    .in-meter { height: 5px; background: #eceefa; border-radius: 99px; overflow: hidden; margin-top: 3px; }
    .in-meter i { display: block; height: 100%; background: #17a367; }
    @media (max-width: 800px) { .in-two { grid-template-columns: 1fr; } }
  `],
})
export class InsightsComponent {
  private readonly api = inject(Api);
  protected readonly data = signal<LectureInsights | null>(null);
  protected readonly weeks = signal(8);
  protected readonly error = signal('');
  protected readonly weeklyText = computed(() => (this.data()?.weekly ?? []).map(w => this.pct(w.percent)).join(', '));

  constructor() {
    this.load();
  }

  protected load(): void {
    this.api.get<LectureInsights>('lectures/insights', { weeks: this.weeks() }).subscribe({
      next: d => { this.error.set(''); this.data.set(d); },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  protected pct(v: number | null): string {
    return v === null ? '—' : `${v}%`;
  }

  protected hours(minutes: number): string {
    return minutes < 60 ? `${minutes} min` : `${Math.floor(minutes / 60)} h ${minutes % 60} min`;
  }
}
