import { Component, effect, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { PortalYearService } from '../../core/portal-year';
import { Api, errorMessage } from '../../core/api';
import { StudentReportCard } from '../../core/models';
import { UI } from '../../shared/ui';

/** One student's full test history, laid out to print. Printing hides the navigation, as receipts do. */
@Component({
  selector: 'app-report-card',
  imports: [RouterLink, UI],
  template: `
    <div class="page-header no-print">
      <div>
        @if (portal()) {
          <a class="text-button" routerLink="/student">← My dashboard</a>
        } @else {
          <a class="text-button" routerLink="/app/tests">← Tests &amp; results</a>
        }
        <h1>Report card</h1>
      </div>
      <button type="button" class="primary" (click)="print()" [disabled]="!card()">🖶 Print</button>
    </div>

    @if (error()) {
      <div class="alert" role="alert">{{ error() }}</div>
    }

    @if (card(); as c) {
      <article class="receipt report-card surface">
        <header>
          <div>
            <h2>{{ c.academyName }}</h2>
            <p>Student report card</p>
          </div>
          <div class="receipt-number">
            <strong>{{ c.student.fullName }}</strong>
            <span>{{ c.student.courseName }} · {{ c.student.academicYear }}</span>
          </div>
        </header>

        <div class="mini-stats five">
          <div><small>TESTS TAKEN</small><b>{{ c.summary.testsTaken }}</b></div>
          <div><small>OVERALL AVERAGE</small><b>{{ c.summary.averagePercent === null ? '—' : c.summary.averagePercent + '%' }}</b></div>
          <div><small>BEST</small><b class="positive">{{ c.summary.best ? c.summary.best.percent + '%' : '—' }}</b></div>
          <div><small>LOWEST</small><b class="negative">{{ c.summary.lowest ? c.summary.lowest.percent + '%' : '—' }}</b></div>
          <div><small>ATTENDANCE</small><b [class.negative]="(c.attendance.percent ?? 100) < 75">{{ c.attendance.percent === null ? '—' : c.attendance.percent + '%' }}</b></div>
        </div>

        @if (c.tests.length) {
          <h3 class="section-title">Progress</h3>
          <div class="trend" role="img" [attr.aria-label]="'Scores over time, from ' + c.tests[0].percent + '% to ' + c.tests[c.tests.length - 1].percent + '%'">
            @for (t of c.tests; track t.testId) {
              <div class="trend-bar" [title]="t.title + ': ' + t.percent + '% (class ' + t.classAveragePercent + '%)'">
                <span class="trend-class" [style.height.%]="t.classAveragePercent"></span>
                <span class="trend-student" [class.low]="t.percent < passMark" [style.height.%]="t.percent"></span>
              </div>
            }
          </div>
          <p class="helper legend"><span class="key student"></span> Student <span class="key class"></span> Class average</p>

          <h3 class="section-title">Test history</h3>
          <div class="table-scroll">
            <table class="compact">
              <thead><tr><th>DATE</th><th>TEST</th><th>MARKS</th><th>%</th><th>CLASS AVG</th><th>RANK</th><th>REMARKS</th></tr></thead>
              <tbody>
                @for (t of c.tests; track t.testId) {
                  <tr>
                    <td>{{ t.testDate | day }}</td>
                    <td><strong>{{ t.title }}</strong><small>{{ t.subject }}</small></td>
                    <td>{{ t.marks }} / {{ t.maxMarks }}</td>
                    <td [class.positive]="t.percent >= passMark" [class.negative]="t.percent < passMark"><strong>{{ t.percent }}%</strong></td>
                    <td>{{ t.classAveragePercent }}%</td>
                    <td>{{ t.rank }} of {{ t.takers }}</td>
                    <td>{{ t.remarks || '—' }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>

          @if (c.subjects.length > 1) {
            <h3 class="section-title">By subject</h3>
            <table class="compact">
              <tbody>
                @for (s of c.subjects; track s.subject) {
                  <tr><td>{{ s.subject }}</td><td>{{ s.tests }} test{{ s.tests === 1 ? '' : 's' }}</td><td><strong>{{ s.averagePercent }}%</strong></td></tr>
                }
              </tbody>
            </table>
          }
        } @else {
          <p class="empty">No test results recorded for this student yet.</p>
        }

        @if (c.attendance.lectures) {
          <h3 class="section-title">Attendance</h3>
          <table class="compact">
            <thead><tr><th>SUBJECT</th><th>LECTURES</th><th>ATTENDED</th><th>ABSENT</th><th>%</th></tr></thead>
            <tbody>
              @for (s of c.attendance.subjects; track s.subject) {
                <tr><td>{{ s.subject }}</td><td>{{ s.lectures }}</td><td>{{ s.attended }}</td><td>{{ s.lectures - s.attended }}</td><td><strong>{{ s.percent }}%</strong></td></tr>
              }
              <tr><td><strong>All</strong></td><td>{{ c.attendance.lectures }}</td><td>{{ c.attendance.present + c.attendance.late }}{{ c.attendance.late ? ' (' + c.attendance.late + ' late)' : '' }}</td><td>{{ c.attendance.absent }}</td><td><strong>{{ c.attendance.percent }}%</strong></td></tr>
            </tbody>
          </table>
        }

        <footer>
          <span>Printed {{ printedOn }}</span>
          <span>Class teacher: ____________________</span>
        </footer>
        <p class="powered">Powered by Ojas</p>
      </article>
    } @else if (!error()) {
      <app-skeleton kind="panel" [count]="8" />
    }
  `,
})
export class ReportCardComponent {
  private readonly api = inject(Api);
  private readonly portalYear = inject(PortalYearService);
  /** Student id from the route. */
  readonly id = input('');
  /** True inside the student portal: the signed-in student's own report card. */
  readonly portal = input(false);
  protected readonly card = signal<StudentReportCard | null>(null);
  protected readonly error = signal('');
  /** Scores below this are shown in the warning colour. */
  protected readonly passMark = 40;
  protected readonly printedOn = new Date().toLocaleDateString('en-IN', { day: '2-digit', month: 'short', year: 'numeric' });

  constructor() {
    effect(() => {
      const path = this.portal() ? 'me/student/report-card' : `tests/report-cards/${this.id()}`;
      const query = this.portal() ? { yearId: this.portalYear.selected() || null } : {};
      this.api.get<StudentReportCard>(path, query).subscribe({
        next: card => this.card.set(card),
        error: e => this.error.set(errorMessage(e)),
      });
    });
  }

  protected print(): void {
    window.print();
  }
}
