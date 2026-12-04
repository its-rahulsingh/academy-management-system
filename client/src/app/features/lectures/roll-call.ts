import { Component, computed, inject, input, output, signal } from '@angular/core';
import { Api, errorMessage } from '../../core/api';
import { AttendanceMark, LectureOptions, RollCall } from '../../core/models';
import { UI } from '../../shared/ui';

/**
 * Takes the roll for one lecture. Everyone starts as present, so the teacher only taps the few who are absent or
 * late. Used on the teacher's phone and by the office; the server decides who may change which lecture.
 * The lecture's courses can be set here too, for a class clocked in without them.
 */
@Component({
  selector: 'app-roll-call',
  imports: [UI],
  template: `
    <app-modal [title]="title()" [saveLabel]="students().length ? (busy() ? 'Saving…' : 'Save attendance') : ''" [busy]="busy()" [error]="error()" [wide]="true"
      (closed)="closed.emit()" (saved)="save()">
      @if (roll(); as r) {
        <p class="rc-head">
          {{ time(r.lecture.startAtUtc) }}{{ r.lecture.endAtUtc ? '–' + time(r.lecture.endAtUtc) : ' · in class now' }}
          {{ r.lecture.subjectName ? ' · ' + r.lecture.subjectName : '' }}{{ r.lecture.facultyName ? ' · ' + r.lecture.facultyName : '' }}
        </p>

        @if (!r.lecture.courses.length || editCourses()) {
          <label>Which courses (batches) are in this class?</label>
          <div class="rc-courses">
            @for (c of options()?.courses ?? []; track c.id) {
              <label class="check"><input type="checkbox" [checked]="picked().includes(c.id)" (change)="toggle(c.id)" /> {{ c.name }}</label>
            }
          </div>
          <div class="button-row tight">
            <button type="button" class="secondary" [disabled]="!picked().length || busy()" (click)="saveCourses()">Show the students</button>
            @if (r.lecture.courses.length) { <button type="button" class="text-button" (click)="editCourses.set(false)">Cancel</button> }
          </div>
        } @else {
          <p class="rc-courses-line">
            {{ courseNames() }} <button type="button" class="text-button" (click)="startEditCourses()">Change courses</button>
          </p>
          @if (students().length) {
            <div class="rc-bar">
              <span class="rc-count present">{{ count('Present') }} present</span>
              <span class="rc-count late">{{ count('Late') }} late</span>
              <span class="rc-count absent">{{ count('Absent') }} absent</span>
              @if (count('Excused')) { <span class="rc-count excused">{{ count('Excused') }} on leave</span> }
              <button type="button" class="text-button" (click)="allPresent()">Everyone present</button>
            </div>
            @if (students().length > 12) {
              <input class="search rc-search" type="search" placeholder="Find a student" [ngModel]="search()" (ngModelChange)="search.set($event)" />
            }
            <p class="helper">Everyone starts as present (students on approved leave as E): tap only those who are absent or late. E is on leave and does not count against attendance.{{ r.lecture.rollTaken ? ' Saved before; you can correct it.' : '' }}</p>
            <ul class="rc-list">
              @for (s of shown(); track s.id) {
                <li [class.absent]="marks()[s.id] === 'Absent'" [class.late]="marks()[s.id] === 'Late'">
                  <span class="rc-name">{{ s.name }}@if (multiCourse() || s.onLeave) {<small>{{ s.onLeave ? 'On approved leave' : '' }}{{ s.onLeave && multiCourse() ? ' · ' : '' }}{{ multiCourse() ? s.course : '' }}</small>}</span>
                  <span class="rc-marks" role="radiogroup" [attr.aria-label]="'Attendance of ' + s.name">
                    @for (m of markList; track m.value) {
                      <button type="button" role="radio" [attr.aria-checked]="marks()[s.id] === m.value" [class]="'rc-mark ' + m.value.toLowerCase()"
                        [class.on]="marks()[s.id] === m.value" (click)="mark(s.id, m.value)">{{ m.label }}</button>
                    }
                  </span>
                </li>
              }
            </ul>
          } @else {
            <p class="empty">No active students in {{ r.lecture.courses.length === 1 ? 'this course' : 'these courses' }} this academic year.</p>
          }
        }
      } @else if (!error()) {
        <p class="muted">Loading the class list…</p>
      }
    </app-modal>
  `,
  styles: [`
    .rc-head { margin: 0 0 8px; font-weight: 700; color: #3b3f58; }
    .rc-courses { display: grid; grid-template-columns: repeat(auto-fill, minmax(180px, 1fr)); gap: 4px 12px; margin-bottom: 10px; }
    .rc-courses-line { margin: 0 0 8px; color: #6d7186; font-size: 13px; }
    .rc-bar { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin-bottom: 8px; }
    .rc-count { font-size: 12px; font-weight: 700; padding: 3px 10px; border-radius: 999px; }
    .rc-count.present { background: #e5f6ee; color: #17784c; }
    .rc-count.late { background: #fff4dc; color: #8a5a00; }
    .rc-count.absent { background: #fde8e8; color: #b42318; }
    .rc-count.excused { background: #eaf1ff; color: #3b6fd4; }
    .rc-bar .text-button { margin-left: auto; }
    .rc-search { width: 100%; margin-bottom: 6px; }
    .rc-list { list-style: none; margin: 0; padding: 0; max-height: 55vh; overflow: auto; border: 1px solid #edf0f5; border-radius: 10px; }
    .rc-list li { display: flex; align-items: center; justify-content: space-between; gap: 10px; padding: 8px 12px; border-top: 1px solid #f1f3f7; }
    .rc-list li:first-child { border-top: 0; }
    .rc-list li.absent { background: #fff6f6; }
    .rc-list li.late { background: #fffaf0; }
    .rc-name { display: flex; flex-direction: column; font-weight: 600; min-width: 0; }
    .rc-name small { font-weight: 400; color: #8a8ea3; font-size: 11px; }
    .rc-marks { display: flex; gap: 4px; flex: none; }
    .rc-mark { min-width: 40px; height: 34px; border-radius: 8px; border: 1px solid #d9dce6; background: #fff; font-weight: 700; color: #6d7186; cursor: pointer; }
    .rc-mark.present.on { background: #17a367; border-color: #17a367; color: #fff; }
    .rc-mark.late.on { background: #e8a100; border-color: #e8a100; color: #fff; }
    .rc-mark.absent.on { background: #d92d20; border-color: #d92d20; color: #fff; }
    .rc-mark.excused.on { background: #3b6fd4; border-color: #3b6fd4; color: #fff; }
    .rc-mark { min-width: 34px; }
  `],
})
export class RollCallComponent {
  private readonly api = inject(Api);

  readonly lectureId = input.required<string>();
  readonly closed = output<void>();
  /** After the roll is saved, with the counts. */
  readonly saved = output<{ present: number; late: number; absent: number }>();

  protected readonly markList: { value: AttendanceMark; label: string }[] = [
    { value: 'Present', label: 'P' }, { value: 'Late', label: 'L' }, { value: 'Absent', label: 'A' }, { value: 'Excused', label: 'E' },
  ];
  protected readonly roll = signal<RollCall | null>(null);
  protected readonly options = signal<LectureOptions | null>(null);
  protected readonly marks = signal<Record<string, AttendanceMark>>({});
  protected readonly picked = signal<string[]>([]);
  protected readonly editCourses = signal(false);
  protected readonly search = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  protected readonly students = computed(() => this.roll()?.students ?? []);
  protected readonly multiCourse = computed(() => (this.roll()?.lecture.courses.length ?? 0) > 1);
  protected readonly courseNames = computed(() => (this.roll()?.lecture.courses ?? []).map(c => c.name).join(', '));
  protected readonly shown = computed(() => {
    const q = this.search().trim().toLowerCase();
    return q ? this.students().filter(s => s.name.toLowerCase().includes(q)) : this.students();
  });
  protected readonly title = computed(() => (this.roll()?.lecture.rollTaken ? 'Attendance' : 'Take attendance'));

  constructor() {
    queueMicrotask(() => this.load());
  }

  private load(): void {
    this.api.get<RollCall>(`lectures/${this.lectureId()}/roll`).subscribe({
      next: r => {
        this.roll.set(r);
        this.marks.set(Object.fromEntries(r.students.map(s => [s.id, s.mark ?? (s.onLeave ? 'Excused' : 'Present')])));
        this.picked.set(r.lecture.courses.map(c => c.id));
        if (!r.lecture.courses.length) this.loadOptions();
      },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  private loadOptions(): void {
    if (this.options()) return;
    this.api.get<LectureOptions>('lectures/options').subscribe({ next: o => this.options.set(o), error: e => this.error.set(errorMessage(e)) });
  }

  protected startEditCourses(): void {
    this.loadOptions();
    this.editCourses.set(true);
  }

  protected toggle(id: string): void {
    this.picked.update(list => (list.includes(id) ? list.filter(x => x !== id) : [...list, id]));
  }

  protected saveCourses(): void {
    const l = this.roll()?.lecture;
    if (!l) return;
    this.busy.set(true);
    this.error.set('');
    this.api.put(`lectures/${l.id}`, { subjectId: l.subjectId, courseIds: this.picked(), topic: l.topic }).subscribe({
      next: () => { this.busy.set(false); this.editCourses.set(false); this.load(); },
      error: e => { this.busy.set(false); this.error.set(errorMessage(e)); },
    });
  }

  protected mark(id: string, mark: AttendanceMark): void {
    this.marks.update(m => ({ ...m, [id]: mark }));
  }

  protected allPresent(): void {
    this.marks.set(Object.fromEntries(this.students().map(s => [s.id, (s.onLeave ? 'Excused' : 'Present') as AttendanceMark])));
  }

  protected count(mark: AttendanceMark): number {
    return Object.values(this.marks()).filter(m => m === mark).length;
  }

  protected save(): void {
    if (!this.students().length || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    const marks = this.students().map(s => ({ studentId: s.id, mark: this.marks()[s.id] ?? 'Present' }));
    this.api.put<{ present: number; late: number; absent: number }>(`lectures/${this.lectureId()}/roll`, { marks }).subscribe({
      next: r => { this.busy.set(false); this.saved.emit(r); },
      error: e => { this.busy.set(false); this.error.set(errorMessage(e)); },
    });
  }

  protected time(utc: string): string {
    return new Date(utc).toLocaleTimeString('en-IN', { hour: 'numeric', minute: '2-digit' });
  }
}
