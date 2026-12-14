import { Component, computed, inject, signal } from '@angular/core';
import { catchError, forkJoin, of } from 'rxjs';
import { Api, Notify, errorMessage } from '../../core/api';
import { UI } from '../../shared/ui';

/** True in the School Edition (classes with sections, parents); false in the Academy edition. */
const SCHOOL = false;

interface CourseOption { id: string; name: string; active: boolean; }
interface SectionOption { id: string; courseId: string; name: string; active: boolean; }
interface SentNotice { id: string; audienceLabel: string; title: string; body: string; recipients: number; sentByName: string; createdAtUtc: string; }

const MAX_BODY = 600;

/**
 * Notices: a message from the office to a group (everyone, all students, one class, the teachers, the office). It shows
 * under each person's bell and pops up on their phone if they have the app.
 */
@Component({
  selector: 'app-notices',
  imports: [UI],
  template: `
    <div class="page-header">
      <div>
        <div class="page-kicker">{{ words.kicker }}</div>
        <h1>Notices</h1>
        <p>Send a message to {{ words.everyoneHint }}. It shows under their bell and pops up on their phone if they use the app.</p>
      </div>
      <button type="button" class="secondary" [disabled]="testing()" (click)="test()">Send a test to me</button>
    </div>

    <div class="surface notice-form">
      <label for="audience">Send to *</label>
      <select id="audience" [(ngModel)]="audience">
        <option value="everyone">Everyone ({{ words.everyone }})</option>
        <option value="students">{{ words.students }}</option>
        <option value="class">{{ words.oneClass }}</option>
        <option value="teachers">{{ words.teachers }}</option>
        <option value="office">Office staff</option>
      </select>
      @if (audience === 'class') {
        <div class="split">
          <div>
            <label for="course">{{ words.classLabel }} *</label>
            <select id="course" [(ngModel)]="courseId" (ngModelChange)="sectionId = ''">
              <option value="">Choose…</option>
              @for (c of courses(); track c.id) { <option [value]="c.id">{{ c.name }}</option> }
            </select>
          </div>
          @if (school) {
            <div>
              <label for="section">Section</label>
              <select id="section" [(ngModel)]="sectionId">
                <option value="">All sections</option>
                @for (s of sectionsOf(courseId); track s.id) { <option [value]="s.id">{{ s.name }}</option> }
              </select>
            </div>
          }
        </div>
      }
      <label for="ntitle">Title *</label>
      <input id="ntitle" maxlength="120" [(ngModel)]="title" placeholder="Holiday on Friday" />
      <label for="nbody">Message *</label>
      <textarea id="nbody" rows="4" [maxlength]="maxBody" [(ngModel)]="body" placeholder="Write the message…"></textarea>
      <small class="muted">{{ body.length }} / {{ maxBody }}</small>
      @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }
      <div class="notice-actions">
        <button type="button" class="primary" [disabled]="busy()" (click)="send()">{{ busy() ? 'Sending…' : 'Send notice' }}</button>
      </div>
    </div>

    <h2 class="section-title">Sent notices</h2>
    <div class="surface table-scroll">
      <table>
        <thead><tr><th>SENT</th><th>TO</th><th>NOTICE</th><th>REACHED</th></tr></thead>
        <tbody>
          @for (n of sent(); track n.id) {
            <tr>
              <td>{{ when(n.createdAtUtc) }}<br /><small class="muted">{{ n.sentByName }}</small></td>
              <td>{{ n.audienceLabel }}</td>
              <td><strong>{{ n.title }}</strong><br /><small class="pre">{{ n.body }}</small></td>
              <td>{{ n.recipients }} {{ n.recipients === 1 ? 'login' : 'logins' }}</td>
            </tr>
          } @empty {
            <tr><td colspan="4" class="empty"><app-empty>No notices sent yet.</app-empty></td></tr>
          }
        </tbody>
      </table>
    </div>
  `,
  styles: [`
    .notice-form { display: flex; flex-direction: column; gap: 6px; padding: 20px; max-width: 640px; margin-bottom: 26px; }
    .notice-form label { margin-top: 8px; }
    .notice-form .split { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
    .notice-form small { align-self: flex-end; }
    .notice-actions { display: flex; justify-content: flex-end; margin-top: 10px; }
    .section-title { font-size: 16px; margin: 0 0 12px; }
    @media (max-width: 560px) { .notice-form .split { grid-template-columns: 1fr; } .notice-form { padding: 16px; } }
  `],
})
export class NoticesComponent {
  private readonly api = inject(Api);
  private readonly notify = inject(Notify);

  protected readonly school = SCHOOL;
  protected readonly words = SCHOOL
    ? { kicker: 'SCHOOL WORKSPACE', everyone: 'staff, teachers, parents and students', everyoneHint: 'parents, students, teachers or staff',
        students: 'All parents and students', oneClass: 'One class or section (parents and students)', teachers: 'All teachers', classLabel: 'Class' }
    : { kicker: 'WORKSPACE', everyone: 'staff, faculty and students', everyoneHint: 'students, faculty or staff',
        students: 'All students', oneClass: 'One course or batch', teachers: 'All faculty', classLabel: 'Course' };
  protected readonly maxBody = MAX_BODY;
  protected readonly courses = signal<CourseOption[]>([]);
  private readonly sections = signal<SectionOption[]>([]);
  protected readonly sent = signal<SentNotice[]>([]);
  protected readonly busy = signal(false);
  protected readonly testing = signal(false);
  protected readonly error = signal('');
  protected readonly activeSections = computed(() => this.sections().filter(s => s.active));

  protected audience = 'students';
  protected courseId = '';
  protected sectionId = '';
  protected title = '';
  protected body = '';

  constructor() {
    forkJoin({
      courses: this.api.get<CourseOption[]>('courses'),
      sections: SCHOOL ? this.api.get<SectionOption[]>('sections').pipe(catchError(() => of([] as SectionOption[]))) : of([] as SectionOption[]),
    }).subscribe({
      next: r => { this.courses.set(r.courses.filter(c => c.active)); this.sections.set(r.sections); },
      error: e => this.error.set(errorMessage(e)),
    });
    this.load();
  }

  protected sectionsOf(courseId: string): SectionOption[] {
    return this.activeSections().filter(s => s.courseId === courseId);
  }

  private load(): void {
    this.api.get<SentNotice[]>('notices').subscribe({ next: n => this.sent.set(n), error: e => this.error.set(errorMessage(e)) });
  }

  protected send(): void {
    this.error.set('');
    if (this.audience === 'class' && !this.courseId) { this.error.set(`Choose the ${this.words.classLabel.toLowerCase()}.`); return; }
    if (!this.title.trim() || !this.body.trim()) { this.error.set('Enter a title and a message.'); return; }
    this.busy.set(true);
    this.api.post<{ recipients: number }>('notices', {
      audience: this.audience, courseId: this.audience === 'class' ? this.courseId : null,
      sectionId: this.audience === 'class' && this.sectionId ? this.sectionId : null, title: this.title, body: this.body,
    }).subscribe({
      next: r => {
        this.busy.set(false);
        this.notify.success(`Notice sent to ${r.recipients} ${r.recipients === 1 ? 'person' : 'people'}.`);
        this.title = '';
        this.body = '';
        this.load();
      },
      error: e => { this.busy.set(false); this.error.set(errorMessage(e)); },
    });
  }

  protected test(): void {
    this.testing.set(true);
    this.api.post<{ phones: number }>('notifications/test').subscribe({
      next: r => {
        this.testing.set(false);
        this.notify.success(r.phones
          ? `Test sent. It is under your bell, and should pop up on your ${r.phones === 1 ? 'phone' : r.phones + ' phones'} in a few seconds.`
          : 'Test sent: it is under your bell. Sign in to the phone app to get notifications on your phone too.');
      },
      error: e => { this.testing.set(false); this.error.set(errorMessage(e)); },
    });
  }

  protected when(utc: string): string {
    return new Date(utc.endsWith('Z') ? utc : utc + 'Z').toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' });
  }
}
