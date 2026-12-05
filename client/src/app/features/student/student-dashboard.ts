import { Component, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, FormState, Notify, errorMessage } from '../../core/api';
import { LeaveRow, StudentPortalOverview, TimetableSlot } from '../../core/models';
import { WEEK_DAYS } from '../lectures/timetable';
import { PortalYearService } from '../../core/portal-year';
import { UI, today } from '../../shared/ui';
import { portalRefresh } from '../teacher/teacher-shell';

/**
 * A student's own page: their course, subjects and teachers, and latest test results.
 * Nothing about fees: receipts are emailed to the student when a payment is recorded,
 * and the agreed fee stays with the office.
 */
@Component({
  selector: 'app-student-dashboard',
  imports: [UI, RouterLink],
  template: `
    @if (error()) {
      <div class="alert" role="alert">{{ error() }}</div>
    }

    @if (data(); as d) {
      <section class="teacher-hero student">
        <div>
          <div class="kicker">STUDENT DASHBOARD</div>
          <h1>Hello, {{ d.student.fullName }}</h1>
          <p>{{ d.student.courseName }} · {{ d.student.academicYearName }} · joined {{ d.student.admissionDate | day }}</p>
        </div>
        <div class="hero-art" aria-hidden="true"><span>☆</span></div>
      </section>

      <div class="teacher-stats three">
        <article class="tstat dark">
          <div class="tstat-top">SUBJECTS<span>❖</span></div>
          <div class="tstat-value">{{ d.subjects.length }}</div>
          <small>{{ d.student.courseName }}</small>
        </article>
        <article class="tstat sage">
          <div class="tstat-top">LATEST TEST<span>☑</span></div>
          @if (d.recentTests[0]; as t) {
            <div class="tstat-value">{{ t.percent }}%</div>
            <small>{{ t.title }} · {{ t.subject }}</small>
          } @else {
            <div class="tstat-value">—</div>
            <small>No tests yet</small>
          }
        </article>
        <article class="tstat sky">
          <div class="tstat-top">ATTENDANCE<span>✓</span></div>
          <div class="tstat-value">{{ d.attendance.percent === null ? '—' : d.attendance.percent + '%' }}</div>
          <small>{{ d.attendance.lectures ? (d.attendance.present + d.attendance.late) + ' of ' + d.attendance.lectures + ' lectures attended' : 'No attendance taken yet' }}</small>
        </article>
      </div>

      @if (d.subjects.length) {
        <h2 class="teacher-h2">My subjects</h2>
        <div class="teacher-subjects">
          @for (s of d.subjects; track s.name) {
            <article class="subject-card">
              <div class="subject-head">
                <span class="mini-avatar">{{ s.name.slice(0, 2).toUpperCase() }}</span>
                <div><strong>{{ s.name }}</strong><small>{{ s.faculty.length ? s.faculty.join(', ') : 'Teacher to be announced' }}</small></div>
              </div>
            </article>
          }
        </div>
      }

      @if (d.attendance.lectures) {
        <section class="teacher-panel">
          <div class="panel-head"><h2 class="teacher-h2">My attendance</h2></div>
          @if (d.attendance.subjects.length > 1) {
            <div class="att-subjects">
              @for (s of d.attendance.subjects; track s.subject) {
                <div class="att-subject" [class.low]="(s.percent ?? 100) < 75">
                  <strong>{{ s.subject }}</strong><span>{{ s.percent }}%</span><small>{{ s.attended }} of {{ s.lectures }}</small>
                </div>
              }
            </div>
          }
          @for (l of d.attendance.recent; track $index) {
            <article class="session-row">
              <div class="session-date"><b>{{ l.date.slice(8, 10) }}</b><small>{{ shortMonth(l.date) }}</small></div>
              <div class="session-main"><strong>{{ l.subject || 'Class' }}{{ l.topic ? ' · ' + l.topic : '' }}</strong><small>{{ time(l.startAtUtc) }}{{ l.faculty ? ' · ' + l.faculty : '' }}</small></div>
              <div class="session-pay"><span class="att-mark" [class]="'att-mark ' + l.mark.toLowerCase()">{{ l.mark }}</span></div>
            </article>
          }
        </section>
      }

      @if (d.homework.length) {
        <section class="teacher-panel">
          <div class="panel-head"><h2 class="teacher-h2">Homework</h2></div>
          @for (h of d.homework; track $index) {
            <article class="session-row">
              <div class="session-date"><b>{{ h.date.slice(8, 10) }}</b><small>{{ shortMonth(h.date) }}</small></div>
              <div class="session-main"><strong>{{ h.homework }}</strong><small>{{ h.subject || 'Class' }}{{ h.topic ? ' · ' + h.topic : '' }}</small></div>
            </article>
          }
        </section>
      }

      @if (d.timetable.length) {
        <section class="teacher-panel">
          <div class="panel-head"><h2 class="teacher-h2">My timetable</h2></div>
          <div class="st-week">
            @for (day of weekDays; track day.value) {
              @if (slotsOn(d.timetable, day.value).length) {
                <div class="st-day" [class.today]="day.value === todayDay">
                  <b>{{ day.short }}</b>
                  @for (t of slotsOn(d.timetable, day.value); track t.id) {
                    <span>{{ t.startTime }} {{ t.subjectName || 'Class' }}<small>{{ t.facultyName ? ' · ' + t.facultyName : '' }}</small></span>
                  }
                </div>
              }
            }
          </div>
        </section>
      }

      @if (syllabusWithChapters(d).length) {
        <section class="teacher-panel">
          <div class="panel-head"><h2 class="teacher-h2">Syllabus progress</h2></div>
          @for (s of syllabusWithChapters(d); track s.subjectId) {
            <details class="st-syl">
              <summary>
                <strong>{{ s.subjectName }}</strong>
                <span class="st-bar"><i [style.width.%]="s.percent ?? 0"></i></span>
                <small>{{ s.done }} of {{ s.total }} chapters</small>
              </summary>
              <ol>
                @for (c of s.chapters; track c.id) { <li [class.done]="c.done">{{ c.done ? '✓ ' : '' }}{{ c.title }}</li> }
              </ol>
            </details>
          }
        </section>
      }

      <section class="teacher-panel">
        <div class="panel-head">
          <h2 class="teacher-h2">Leave</h2>
          <button type="button" class="text-button" (click)="openLeave()">＋ Ask for leave</button>
        </div>
        @if (d.holidays.length) {
          <p class="st-holidays">🎉 Coming holidays: @for (h of d.holidays; track h.date; let last = $last) {<b>{{ h.date | day }}</b> {{ h.name }}{{ last ? '' : ' · ' }}}</p>
        }
        @for (l of leaves(); track l.id) {
          <article class="session-row">
            <div class="session-date"><b>{{ l.fromDate.slice(8, 10) }}</b><small>{{ shortMonth(l.fromDate) }}</small></div>
            <div class="session-main"><strong>{{ l.days }} {{ l.days === 1 ? 'day' : 'days' }}{{ l.days > 1 ? ' to ' + (l.toDate | day) : '' }}</strong><small>{{ l.reason }}</small></div>
            <div class="session-pay"><span [class]="'att-mark ' + (l.status === 'Approved' ? 'present' : l.status === 'Rejected' ? 'absent' : 'late')">{{ l.status === 'Pending' ? 'Waiting' : l.status }}</span></div>
          </article>
        } @empty {
          <p class="muted small">No leave asked for. Approved leave does not count against your attendance.</p>
        }
      </section>

      <section class="teacher-panel">
        <div class="panel-head">
          <h2 class="teacher-h2">Latest test results</h2>
          <a class="text-button" routerLink="/student/report-card">Full report card →</a>
        </div>
        @for (t of d.recentTests; track $index) {
          <article class="session-row">
            <div class="session-date"><b>{{ t.testDate.slice(8, 10) }}</b><small>{{ shortMonth(t.testDate) }}</small></div>
            <div class="session-main"><strong>{{ t.title }}</strong><small>{{ t.subject }}</small></div>
            <div class="session-pay"><b [class.negative]="t.percent < 40">{{ t.marks }} / {{ t.maxMarks }}</b><small>{{ t.percent }}%</small></div>
          </article>
        } @empty {
          <div class="teacher-empty"><div class="art" aria-hidden="true">☑</div><strong>No test results yet</strong></div>
        }
      </section>

      @if (leaveForm.open()) {
        <app-modal title="Ask for leave" saveLabel="Send to the office" [busy]="leaveForm.busy()" [error]="leaveForm.error()" (closed)="leaveForm.close()" (saved)="sendLeave()">
          <div class="st-two">
            <div><label for="slF">From *</label><input id="slF" type="date" [(ngModel)]="leave.fromDate" /></div>
            <div><label for="slT">To *</label><input id="slT" type="date" [(ngModel)]="leave.toDate" /></div>
          </div>
          <label for="slR">Reason *</label>
          <input id="slR" [(ngModel)]="leave.reason" maxlength="500" placeholder="e.g. Family function" />
          <p class="helper">The office approves it. Approved leave shows as "on leave", not absent.</p>
        </app-modal>
      }

      <p class="muted gap-top">Fee receipts are emailed to you each time a payment is recorded. For anything about fees, contact the academy office.</p>
    } @else if (!error()) {
      <app-skeleton kind="page" />
    }
  `,
  styles: [`
    .att-subjects { display: grid; grid-template-columns: repeat(auto-fill, minmax(140px, 1fr)); gap: 8px; margin-bottom: 10px; }
    .att-subject { display: flex; flex-direction: column; padding: 10px 12px; border: 1px solid #e6e8f0; border-radius: 12px; background: #fff; }
    .att-subject span { font-size: 20px; font-weight: 800; color: #17784c; }
    .att-subject.low span { color: #b42318; }
    .att-subject small { color: #8a8ea3; font-size: 12px; }
    .st-week { display: grid; grid-template-columns: repeat(auto-fill, minmax(150px, 1fr)); gap: 8px; }
    .st-day { display: flex; flex-direction: column; gap: 2px; padding: 8px 10px; border: 1px solid #e6e8f0; border-radius: 10px; background: #fff; font-size: 12px; }
    .st-day.today { border-color: #5147df; box-shadow: 0 0 0 1px #5147df inset; }
    .st-day small { color: #8a8ea3; }
    .st-syl { border-top: 1px solid #eef0f5; padding: 8px 0; }
    .st-syl summary { display: grid; grid-template-columns: minmax(0, 140px) 1fr auto; gap: 10px; align-items: center; cursor: pointer; font-size: 13px; }
    .st-syl small { color: #8a8ea3; }
    .st-bar { height: 6px; background: #eceefa; border-radius: 99px; overflow: hidden; }
    .st-bar i { display: block; height: 100%; background: #17a367; }
    .st-syl ol { margin: 8px 0 0; font-size: 13px; color: #6d7186; }
    .st-syl li.done { color: #17784c; }
    .st-holidays { font-size: 13px; margin: 0 0 8px; }
    .st-two { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
    .att-mark { font-size: 12px; font-weight: 700; padding: 3px 10px; border-radius: 999px; }
    .att-mark.present { background: #e5f6ee; color: #17784c; }
    .att-mark.late { background: #fff4dc; color: #8a5a00; }
    .att-mark.absent { background: #fde8e8; color: #b42318; }
  `],
})
export class StudentDashboardComponent {
  private readonly api = inject(Api);
  private readonly year = inject(PortalYearService);
  private readonly notify = inject(Notify);
  protected readonly data = signal<StudentPortalOverview | null>(null);
  protected readonly error = signal('');
  protected readonly weekDays = WEEK_DAYS;
  protected readonly todayDay = new Date().getDay();
  protected readonly leaves = signal<LeaveRow[]>([]);
  protected readonly leaveForm = new FormState();
  protected leave = { fromDate: today(), toDate: today(), reason: '' };

  constructor() {
    effect(() => {
      portalRefresh();
      const yearId = this.year.selected() || null;
      untracked(() =>
        this.api.get<StudentPortalOverview>('me/student', { yearId }).subscribe({
          next: d => {
            this.error.set('');
            this.data.set(d);
            this.loadLeaves();
          },
          error: e => this.error.set(errorMessage(e)),
        }),
      );
    });
  }

  protected slotsOn(slots: TimetableSlot[], day: number): TimetableSlot[] {
    return slots.filter(s => s.day === day);
  }

  protected syllabusWithChapters(d: StudentPortalOverview) {
    return d.syllabus.filter(s => s.total > 0);
  }

  private loadLeaves(): void {
    this.api.get<LeaveRow[]>('me/student/leaves').subscribe({ next: l => this.leaves.set(l), error: () => this.leaves.set([]) });
  }

  protected openLeave(): void {
    this.leave = { fromDate: today(), toDate: today(), reason: '' };
    this.leaveForm.show();
  }

  protected sendLeave(): void {
    this.leaveForm.submit(this.api.post('me/student/leaves', this.leave), () => {
      this.notify.success('Leave request sent to the office');
      this.loadLeaves();
    });
  }

  protected time(utc: string): string {
    return new Date(utc).toLocaleTimeString('en-IN', { hour: 'numeric', minute: '2-digit' });
  }

  protected shortMonth(date: string): string {
    return new Date(`${date}T00:00:00Z`).toLocaleDateString('en-IN', { month: 'short', timeZone: 'UTC' });
  }
}
