import { Component, computed, inject, signal } from '@angular/core';
import { Api, FormState, Notify, errorMessage } from '../../core/api';
import { LectureOptions, TimetableSlot } from '../../core/models';
import { UI } from '../../shared/ui';

export const WEEK_DAYS = [
  { value: 1, label: 'Monday', short: 'Mon' }, { value: 2, label: 'Tuesday', short: 'Tue' }, { value: 3, label: 'Wednesday', short: 'Wed' },
  { value: 4, label: 'Thursday', short: 'Thu' }, { value: 5, label: 'Friday', short: 'Fri' }, { value: 6, label: 'Saturday', short: 'Sat' },
  { value: 0, label: 'Sunday', short: 'Sun' },
];

/**
 * The weekly timetable: which course has which subject, teacher and time on each day. It suggests the courses at a
 * teacher's clock-in and lets the day view show classes that were planned but not held.
 */
@Component({
  selector: 'app-timetable',
  imports: [UI],
  template: `
    <div class="page-header">
      <div>
        <div class="page-kicker">CLASSES AND ATTENDANCE</div>
        <h1>Timetable</h1>
        <p>The week's classes. Teachers get these courses suggested when they clock in, and missed classes show on the day view.</p>
      </div>
      <div class="page-actions"><button type="button" class="primary" (click)="openAdd()">＋ Add a class</button></div>
    </div>

    <div class="filter-bar">
      <label for="ttView">Show</label>
      <select id="ttView" [ngModel]="filter()" (ngModelChange)="filter.set($event)">
        <option value="">All courses</option>
        @for (c of options()?.courses ?? []; track c.id) { <option [value]="'c:' + c.id">{{ c.name }}</option> }
        @for (f of options()?.faculty ?? []; track f.id) { <option [value]="'f:' + f.id">Teacher: {{ f.name }}</option> }
      </select>
    </div>
    @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }

    <div class="tt-week">
      @for (d of days; track d.value) {
        <section class="surface tt-day">
          <h3>{{ d.label }}</h3>
          @for (s of byDay(d.value); track s.id) {
            <button type="button" class="tt-slot" (click)="openEdit(s)">
              <b>{{ s.startTime }}–{{ s.endTime }}</b>
              <span>{{ s.subjectName || 'Subject not given' }}</span>
              <small>{{ s.courseName }}{{ s.facultyName ? ' · ' + s.facultyName : '' }}</small>
            </button>
          } @empty {
            <p class="muted small">No classes</p>
          }
        </section>
      }
    </div>

    @if (form.open()) {
      <app-modal [title]="editing() ? 'Edit class' : 'Add a class'" [saveLabel]="editing() ? 'Save' : 'Add class'" [busy]="form.busy()" [error]="form.error()"
        (closed)="form.close()" (saved)="save()">
        <label for="ttCourse">Course *</label>
        <select id="ttCourse" [(ngModel)]="model.courseId">
          <option value="">Pick a course</option>
          @for (c of options()?.courses ?? []; track c.id) { <option [value]="c.id">{{ c.name }}</option> }
        </select>
        <div class="tt-three">
          <div>
            <label for="ttDay">Day *</label>
            <select id="ttDay" [(ngModel)]="model.day">
              @for (d of days; track d.value) { <option [ngValue]="d.value">{{ d.label }}</option> }
            </select>
          </div>
          <div><label for="ttStart">Starts *</label><input id="ttStart" type="time" [(ngModel)]="model.startTime" /></div>
          <div><label for="ttEnd">Ends *</label><input id="ttEnd" type="time" [(ngModel)]="model.endTime" /></div>
        </div>
        <label for="ttSubject">Subject</label>
        <select id="ttSubject" [(ngModel)]="model.subjectId">
          <option value="">Not given</option>
          @for (s of options()?.subjects ?? []; track s.id) { <option [value]="s.id">{{ s.name }}</option> }
        </select>
        <label for="ttFaculty">Teacher</label>
        <select id="ttFaculty" [(ngModel)]="model.facultyId">
          <option value="">Not given</option>
          @for (f of options()?.faculty ?? []; track f.id) { <option [value]="f.id">{{ f.name }}</option> }
        </select>
        @if (!editing()) {
          <label class="check"><input type="checkbox" [(ngModel)]="model.weekdays" /> Same time Monday to Saturday</label>
        }
        @if (editing(); as e) {
          <div class="button-row tight gap-top">
            @if (confirmDelete()) {
              <button type="button" class="text-button danger-text" (click)="remove(e.id)">Delete this class for good</button>
            } @else {
              <button type="button" class="text-button danger-text" (click)="confirmDelete.set(true)">Delete this class</button>
            }
          </div>
        }
      </app-modal>
    }
  `,
  styles: [`
    .filter-bar { display: flex; align-items: center; gap: 8px; margin-bottom: 14px; }
    .tt-week { display: grid; grid-template-columns: repeat(auto-fill, minmax(190px, 1fr)); gap: 10px; }
    .tt-day { padding: 12px; }
    .tt-day h3 { margin: 0 0 8px; font-size: 14px; }
    .tt-slot { display: flex; flex-direction: column; align-items: flex-start; width: 100%; text-align: left; gap: 1px; padding: 8px 10px; margin-bottom: 6px;
      border: 1px solid #e3e5f2; border-left: 3px solid #5147df; border-radius: 8px; background: #fafaff; cursor: pointer; font: inherit; }
    .tt-slot:hover { background: #f1f0ff; }
    .tt-slot b { font-size: 12px; color: #5147df; }
    .tt-slot span { font-weight: 700; font-size: 13px; }
    .tt-slot small { color: #6d7186; font-size: 12px; }
    .tt-three { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 10px; }
    @media (max-width: 600px) { .tt-three { grid-template-columns: 1fr; } }
  `],
})
export class TimetableComponent {
  private readonly api = inject(Api);
  private readonly notify = inject(Notify);
  protected readonly days = WEEK_DAYS;
  protected readonly slots = signal<TimetableSlot[]>([]);
  protected readonly options = signal<LectureOptions | null>(null);
  protected readonly filter = signal('');
  protected readonly error = signal('');
  protected readonly form = new FormState();
  protected readonly editing = signal<TimetableSlot | null>(null);
  protected readonly confirmDelete = signal(false);
  protected model = this.blank();

  private readonly shown = computed(() => {
    const f = this.filter();
    if (f.startsWith('c:')) return this.slots().filter(s => s.courseId === f.slice(2));
    if (f.startsWith('f:')) return this.slots().filter(s => s.facultyId === f.slice(2));
    return this.slots();
  });

  constructor() {
    this.load();
    this.api.get<LectureOptions>('lectures/options').subscribe({ next: o => this.options.set(o), error: e => this.error.set(errorMessage(e)) });
  }

  private blank() {
    return { courseId: '', day: 1, startTime: '', endTime: '', subjectId: '', facultyId: '', weekdays: false };
  }

  private load(): void {
    this.api.get<TimetableSlot[]>('timetable').subscribe({ next: s => this.slots.set(s), error: e => this.error.set(errorMessage(e)) });
  }

  protected byDay(day: number): TimetableSlot[] {
    return this.shown().filter(s => s.day === day);
  }

  protected openAdd(): void {
    this.editing.set(null);
    const f = this.filter();
    this.model = { ...this.blank(), courseId: f.startsWith('c:') ? f.slice(2) : '', facultyId: f.startsWith('f:') ? f.slice(2) : '' };
    this.form.show();
  }

  protected openEdit(s: TimetableSlot): void {
    this.editing.set(s);
    this.confirmDelete.set(false);
    this.model = { courseId: s.courseId, day: s.day, startTime: s.startTime, endTime: s.endTime, subjectId: s.subjectId ?? '', facultyId: s.facultyId ?? '', weekdays: false };
    this.form.show();
  }

  protected save(): void {
    const m = this.model;
    if (!m.courseId || !m.startTime || !m.endTime) return this.form.fail('Pick the course, and when the class starts and ends.');
    const body = (day: number) => ({ courseId: m.courseId, day, startTime: m.startTime, endTime: m.endTime, subjectId: m.subjectId || null, facultyId: m.facultyId || null });
    const e = this.editing();
    if (e) {
      this.form.submit(this.api.put(`timetable/${e.id}`, body(m.day)), () => { this.notify.success('Class updated'); this.load(); });
      return;
    }
    const days = m.weekdays ? [1, 2, 3, 4, 5, 6] : [m.day];
    this.form.busy.set(true);
    this.form.error.set('');
    const next = (i: number): void => {
      if (i >= days.length) {
        this.form.busy.set(false);
        this.form.close();
        this.notify.success(days.length > 1 ? 'Classes added for Monday to Saturday' : 'Class added');
        this.load();
        return;
      }
      this.api.post('timetable', body(days[i])).subscribe({
        next: () => next(i + 1),
        error: err => { this.form.busy.set(false); this.form.fail(`${WEEK_DAYS.find(d => d.value === days[i])?.label}: ${errorMessage(err)}`); this.load(); },
      });
    };
    next(0);
  }

  protected remove(id: string): void {
    this.api.delete(`timetable/${id}`).subscribe({
      next: () => { this.form.close(); this.notify.success('Class deleted'); this.load(); },
      error: e => this.form.fail(errorMessage(e)),
    });
  }
}
