import { Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, FormState, Notify, apiUrl, errorMessage } from '../../core/api';
import { LectureCard, LectureChapters, LectureDay, LectureOptions } from '../../core/models';
import { UI, today } from '../../shared/ui';
import { RollCallComponent } from './roll-call';

/**
 * Everything that was taught on one day, in one place: each lecture with its teacher, subject, courses, topic, the
 * presentation used and its attendance; who was absent; and which courses had no lecture. The office can take or
 * correct any roll and record a lecture a teacher did not clock in for.
 */
@Component({
  selector: 'app-lectures-day',
  imports: [UI, RouterLink, RollCallComponent],
  template: `
    <div class="page-header">
      <div>
        <div class="page-kicker">CLASSES AND ATTENDANCE</div>
        <h1>{{ isToday() ? 'Today' : (date() | day) }}</h1>
        <p>Every lecture held, who taught it, what was covered, the slides used and who attended.</p>
      </div>
      <div class="page-actions">
        <button type="button" class="secondary" (click)="openRecord()">＋ Record a lecture</button>
        <a class="primary" [href]="excelUrl()" download>⤓ Excel</a>
      </div>
    </div>

    <div class="filter-bar">
      <button type="button" class="secondary" (click)="shift(-1)" aria-label="Previous day">◀</button>
      <input type="date" [max]="todayDate" [ngModel]="date()" (ngModelChange)="setDate($event)" aria-label="Day" />
      <button type="button" class="secondary" (click)="shift(1)" [disabled]="isToday()" aria-label="Next day">▶</button>
      @if (!isToday()) { <button type="button" class="text-button" (click)="setDate(todayDate)">Back to today</button> }
    </div>

    @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }

    @if (day(); as d) {
      <div class="stats four">
        <article class="stat purple">
          <div class="stat-top">LECTURES</div>
          <div class="stat-value">{{ d.summary.lectures }}</div>
          <small>{{ d.summary.running ? d.summary.running + ' in class now · ' : '' }}{{ hours(d.summary.minutes) }} taught{{ d.summary.planned ? ' · ' + (d.summary.planned - d.summary.missed) + ' of ' + d.summary.planned + ' timetabled held' : '' }}</small>
        </article>
        <article class="stat green">
          <div class="stat-top">ATTENDANCE</div>
          <div class="stat-value">{{ d.summary.attendancePercent === null ? '—' : d.summary.attendancePercent + '%' }}</div>
          <small>{{ d.summary.present + d.summary.late }} present{{ d.summary.late ? ' (' + d.summary.late + ' late)' : '' }} · {{ d.summary.absent }} absent</small>
        </article>
        <article class="stat pink">
          <div class="stat-top">STUDENTS ABSENT</div>
          <div class="stat-value">{{ d.summary.absentStudents }}</div>
          <small>missed at least one lecture</small>
        </article>
        <article class="stat amber">
          <div class="stat-top">ROLL NOT TAKEN</div>
          <div class="stat-value">{{ d.summary.rollsMissing }}</div>
          <small>{{ d.summary.rollsTaken }} of {{ d.summary.lectures }} rolls taken</small>
        </article>
      </div>

      @if (d.holiday) { <div class="ld-holiday">🎉 Holiday: <b>{{ d.holiday }}</b>. No lectures were expected.</div> }

      <div class="ld-grid">
        <section class="ld-timeline" aria-label="Lectures">
          @if (d.missedSlots.length) {
            <section class="surface ld-missed">
              <h3>Timetabled but not held</h3>
              @for (m of d.missedSlots; track m.id) {
                <div class="ld-missed-row">
                  <b>{{ m.startTime }}–{{ m.endTime }}</b> {{ m.subjectName || 'Class' }} · {{ m.courseName }}{{ m.facultyName ? ' · ' + m.facultyName : '' }}
                </div>
              }
              <p class="helper">No lecture with this course started between half an hour before and the end of the class. If it was held, record it.</p>
            </section>
          }
          @for (l of d.lectures; track l.id) {
            <article class="surface ld-card" [class.running]="l.status === 'Running'">
              <div class="ld-time">
                <strong>{{ time(l.startAtUtc) }}</strong>
                <small>{{ l.endAtUtc ? time(l.endAtUtc) : l.status === 'Running' ? 'now' : '—' }}</small>
                @if (l.status === 'Running') { <span class="ld-live">● LIVE</span> }
              </div>
              <div class="ld-body">
                <div class="ld-title">
                  <strong>{{ l.subjectName || 'Subject not given' }}</strong>
                  <span>{{ coursesOf(l) }}</span>
                </div>
                <div class="ld-meta">
                  {{ l.facultyName || 'Teacher not given' }} ·
                  {{ l.byOffice ? 'recorded by the office' : methodText(l) }}
                  @if (l.review === 'Pending') { <span class="ld-tag amber">time waiting for approval</span> }
                  @if (l.review === 'Rejected' || l.review === 'Voided') { <span class="ld-tag red">time {{ l.review.toLowerCase() }}</span> }
                  @if (l.status === 'NeedsEndTime') { <span class="ld-tag red">not clocked out</span> }
                  @if (l.slot; as sl) {
                    @if (sl.lateMinutes > 5) { <span class="ld-tag amber">started {{ sl.lateMinutes }} min late ({{ sl.startTime }} class)</span> }
                    @else { <span class="ld-tag green">on time ({{ sl.startTime }} class)</span> }
                  }
                </div>
                @if (l.topic) { <p class="ld-topic">📝 {{ l.topic }}</p> }
                @if (l.chapters.length) { <p class="ld-topic">📚 {{ l.chapters.join(' · ') }}</p> }
                @if (l.homework) { <p class="ld-topic">🏠 Homework: {{ l.homework }}</p> }
                @if (l.deck; as k) {
                  <p class="ld-deck">📊 <a [routerLink]="['/app/teaching']" [queryParams]="{ deck: k.deckId }">{{ k.title }}</a>{{ k.slideCount ? ' · slides 1–' + k.slidesShown + ' of ' + k.slideCount : '' }}{{ k.inkSlides ? ' · writing on ' + k.inkSlides + (k.inkSlides === 1 ? ' slide' : ' slides') : '' }}</p>
                  @if (k.slideCount) {
                    <div class="ld-progress" role="img" [attr.aria-label]="'Reached slide ' + k.slidesShown + ' of ' + k.slideCount"><span [style.width.%]="(100 * k.slidesShown) / k.slideCount"></span></div>
                  }
                }
                <div class="ld-roll">
                  @if (l.rollTaken) {
                    <span class="ld-count">👥 <b>{{ l.present + l.late }}/{{ l.expected }}</b> present{{ l.late ? ' · ' + l.late + ' late' : '' }}{{ l.excused ? ' · ' + l.excused + ' on leave' : '' }}</span>
                    @if (l.absentees.length) { <span class="ld-absent">Absent: {{ l.absentees.join(', ') }}</span> }
                    @if (l.lateNames.length) { <span class="ld-late">Late: {{ l.lateNames.join(', ') }}</span> }
                  } @else if (l.courses.length) {
                    <span class="ld-tag amber">Roll not taken · {{ l.expected }} students</span>
                  } @else {
                    <span class="ld-tag">No course picked</span>
                  }
                </div>
              </div>
              <div class="ld-actions">
                <button type="button" class="table-action" (click)="rollFor.set(l.id)">{{ l.rollTaken ? 'Attendance' : 'Take roll' }}</button>
                @if (l.byOffice) {
                  @if (confirmDelete() === l.id) {
                    <button type="button" class="table-action danger-text" (click)="remove(l.id)">Delete for good</button>
                    <button type="button" class="table-action" (click)="confirmDelete.set('')">Keep</button>
                  } @else {
                    <button type="button" class="table-action" (click)="openEdit(l)">Edit</button>
                    <button type="button" class="table-action danger-text" (click)="confirmDelete.set(l.id)">Delete</button>
                  }
                } @else {
                  <button type="button" class="table-action" (click)="openEdit(l)">Edit</button>
                }
              </div>
            </article>
          } @empty {
            <div class="surface empty">No lectures {{ isToday() ? 'yet today' : 'on this day' }}. They appear here when a teacher clocks in, or when the office records one.</div>
          }
        </section>

        <aside class="ld-side">
          @if (d.absentStreaks.length) {
            <section class="surface ld-streaks">
              <h3>⚠ Absent {{ streakDays }}+ days in a row</h3>
              @for (a of d.absentStreaks; track a.studentId) {
                <div class="ld-side-row">
                  <strong>{{ a.name }} · {{ a.days }} days</strong>
                  <small>{{ a.course }} · since {{ a.since | day }}{{ a.phone ? ' · ' + a.phone : '' }}</small>
                </div>
              }
            </section>
          }
          <section class="surface">
            <h3>Absent {{ isToday() ? 'today' : 'that day' }}</h3>
            @for (a of d.absentStudents; track a.studentId) {
              <div class="ld-side-row"><strong>{{ a.name }}</strong><small>{{ a.course }} · missed {{ a.missed.join(', ') }}</small></div>
            } @empty {
              <p class="muted small">Nobody marked absent{{ d.summary.rollsTaken ? '' : ' (no roll taken yet)' }}.</p>
            }
          </section>
          <section class="surface">
            <h3>Courses with no lecture</h3>
            @for (c of d.coursesWithoutLecture; track c.id) {
              <div class="ld-side-row"><strong>{{ c.name }}</strong><small>{{ c.students }} students</small></div>
            } @empty {
              <p class="muted small">Every course had a lecture.</p>
            }
          </section>
        </aside>
      </div>
    } @else if (!error()) {
      <app-skeleton kind="page" />
    }

    @if (rollFor(); as id) {
      <app-roll-call [lectureId]="id" (closed)="rollFor.set(null)" (saved)="rollSaved()" />
    }

    @if (form.open()) {
      <app-modal [title]="editing() ? 'Edit lecture' : 'Record a lecture'" [saveLabel]="editing() ? 'Save' : 'Record lecture'" [busy]="form.busy()" [error]="form.error()" (closed)="form.close()" (saved)="saveLecture()">
        @if (!editing()?.byOffice && editing()) {
          <p class="helper">This lecture came from the teacher's clock-in, so its times and teacher come from the clock. Change the courses, subject or topic here.</p>
        } @else {
          <p class="helper">For a lecture nobody clocked in for. It records the class and its attendance; teaching time and pay still come from clock-ins and the Faculty screen.</p>
          <div class="three-fields">
            <div><label for="lDate">Date *</label><input id="lDate" type="date" [max]="todayDate" [(ngModel)]="model.date" /></div>
            <div><label for="lStart">Started *</label><input id="lStart" type="time" [(ngModel)]="model.startTime" /></div>
            <div><label for="lEnd">Ended *</label><input id="lEnd" type="time" [(ngModel)]="model.endTime" /></div>
          </div>
          <label for="lFaculty">Teacher</label>
          <select id="lFaculty" [(ngModel)]="model.facultyId">
            <option value="">Not given</option>
            @for (f of options()?.faculty ?? []; track f.id) { <option [value]="f.id">{{ f.name }}</option> }
          </select>
        }
        <label for="lSubject">Subject</label>
        <select id="lSubject" [(ngModel)]="model.subjectId">
          <option value="">Not given</option>
          @for (s of options()?.subjects ?? []; track s.id) { <option [value]="s.id">{{ s.name }}</option> }
        </select>
        <label>Courses (batches) *</label>
        <div class="ld-courses">
          @for (c of options()?.courses ?? []; track c.id) {
            <label class="check"><input type="checkbox" [checked]="model.courseIds.includes(c.id)" (change)="toggleCourse(c.id)" /> {{ c.name }}</label>
          }
        </div>
        <label for="lTopic">What was taught</label>
        <input id="lTopic" [(ngModel)]="model.topic" maxlength="200" placeholder="e.g. Newton's second law" />
        @if (chapters().length) {
          <label>Syllabus chapters covered</label>
          <div class="ld-chapters">
            @for (c of chapters(); track c.id) {
              <label class="check"><input type="checkbox" [checked]="model.chapterIds.includes(c.id)" (change)="toggleChapter(c.id)" />
                {{ c.title }} <small class="muted">{{ c.subject }}{{ c.doneBefore && !model.chapterIds.includes(c.id) ? ' · done before' : '' }}</small></label>
            }
          </div>
        }
        <label for="lHw">Homework</label>
        <textarea id="lHw" rows="2" [(ngModel)]="model.homework" maxlength="1000" placeholder="e.g. Exercise 5.2, questions 1–10"></textarea>
        <p class="helper">Students of these courses see the homework in their portal.</p>
      </app-modal>
    }
  `,
  styles: [`
    .filter-bar { display: flex; align-items: center; gap: 8px; margin-bottom: 16px; flex-wrap: wrap; }
    .ld-grid { display: grid; grid-template-columns: minmax(0, 1fr) 300px; gap: 16px; align-items: start; }
    .ld-timeline { display: grid; gap: 10px; }
    .ld-card { display: grid; grid-template-columns: 74px minmax(0, 1fr) auto; gap: 14px; padding: 14px 16px; }
    .ld-card.running { border-color: #9ad9bd; box-shadow: 0 0 0 1px #9ad9bd inset; }
    .ld-time { display: flex; flex-direction: column; border-right: 2px solid #eceefa; padding-right: 10px; }
    .ld-time strong { font-size: 15px; }
    .ld-time small { color: #8a8ea3; font-size: 12px; }
    .ld-live { margin-top: 4px; font-size: 10px; font-weight: 800; color: #17a367; }
    .ld-title { display: flex; flex-wrap: wrap; align-items: baseline; gap: 4px 10px; }
    .ld-title strong { font-size: 15px; }
    .ld-title span { color: #5147df; font-weight: 700; font-size: 13px; }
    .ld-meta { color: #6d7186; font-size: 12px; margin-top: 2px; display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
    .ld-topic, .ld-deck { margin: 6px 0 0; font-size: 13px; }
    .ld-roll { display: flex; flex-wrap: wrap; gap: 4px 12px; margin-top: 8px; font-size: 13px; }
    .ld-absent { color: #b42318; }
    .ld-late { color: #8a5a00; }
    .ld-tag { font-size: 11px; font-weight: 700; padding: 2px 8px; border-radius: 999px; background: #f0f1f6; color: #5d6177; }
    .ld-tag.amber { background: #fff4dc; color: #8a5a00; }
    .ld-tag.red { background: #fde8e8; color: #b42318; }
    .ld-actions { display: flex; flex-direction: column; gap: 4px; align-items: flex-end; }
    .ld-side { display: grid; gap: 12px; }
    .ld-side h3 { margin: 0 0 8px; font-size: 14px; }
    .ld-side-row { display: flex; flex-direction: column; padding: 6px 0; border-top: 1px solid #f1f3f7; font-size: 13px; }
    .ld-side-row small { color: #6d7186; font-size: 12px; }
    .ld-progress { height: 4px; border-radius: 99px; background: #eceefa; margin-top: 4px; max-width: 260px; overflow: hidden; }
    .ld-progress span { display: block; height: 100%; background: #5147df; }
    .ld-streaks { border-color: #f4c7c3; background: #fff8f7; }
    .ld-streaks h3 { color: #b42318; }
    .ld-holiday { background: #f3f7ff; border: 1px solid #cfdcf7; border-radius: 12px; padding: 10px 14px; margin-bottom: 12px; font-size: 13px; }
    .ld-missed { border-color: #f3dfa6; background: #fffbef; }
    .ld-missed h3 { margin: 0 0 6px; font-size: 14px; color: #8a5a00; }
    .ld-missed-row { font-size: 13px; padding: 4px 0; border-top: 1px solid #f3e6c2; }
    .ld-tag.green { background: #e5f6ee; color: #17784c; }
    .ld-chapters { display: grid; gap: 2px; max-height: 200px; overflow: auto; margin-bottom: 8px; }
    .ld-courses { display: grid; grid-template-columns: repeat(auto-fill, minmax(170px, 1fr)); gap: 2px 12px; margin-bottom: 10px; }
    .three-fields { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 10px; }
    @media (max-width: 980px) { .ld-grid { grid-template-columns: 1fr; } }
    @media (max-width: 600px) {
      .ld-card { grid-template-columns: 60px minmax(0, 1fr); }
      .ld-actions { grid-column: 1 / -1; flex-direction: row; justify-content: flex-end; }
      .three-fields { grid-template-columns: 1fr; }
    }
  `],
})
export class LecturesDayComponent {
  private readonly api = inject(Api);
  private readonly notify = inject(Notify);

  protected readonly todayDate = today();
  protected readonly streakDays = 3;
  protected readonly date = signal(today());
  protected readonly day = signal<LectureDay | null>(null);
  protected readonly error = signal('');
  protected readonly rollFor = signal<string | null>(null);
  protected readonly confirmDelete = signal('');
  protected readonly options = signal<LectureOptions | null>(null);
  protected readonly form = new FormState();
  protected readonly editing = signal<LectureCard | null>(null);
  protected model = this.blank();
  protected readonly isToday = computed(() => this.date() === this.todayDate);

  constructor() {
    this.load();
  }

  private blank() {
    return { date: this.date?.() ?? today(), startTime: '', endTime: '', facultyId: '', subjectId: '', courseIds: [] as string[], topic: '', homework: '', chapterIds: [] as string[] };
  }

  protected load(): void {
    this.error.set('');
    this.api.get<LectureDay>('lectures', { date: this.date() }).subscribe({ next: d => this.day.set(d), error: e => this.error.set(errorMessage(e)) });
  }

  protected setDate(value: string): void {
    if (!value || value > this.todayDate) return;
    this.date.set(value);
    this.day.set(null);
    this.load();
  }

  protected shift(days: number): void {
    const d = new Date(`${this.date()}T12:00:00`);
    d.setDate(d.getDate() + days);
    this.setDate(`${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`);
  }

  protected excelUrl(): string {
    return apiUrl('lectures/excel', { date: this.date() });
  }

  protected time(utc: string): string {
    return new Date(utc).toLocaleTimeString('en-IN', { hour: 'numeric', minute: '2-digit' });
  }

  private localTime(utc: string): string {
    const d = new Date(utc);
    return `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`;
  }

  protected hours(minutes: number): string {
    return minutes < 60 ? `${minutes} min` : `${Math.floor(minutes / 60)} h ${minutes % 60} min`;
  }

  protected coursesOf(l: LectureCard): string {
    return l.courses.map(c => c.name).join(' + ');
  }

  protected methodText(l: LectureCard): string {
    const how = (m: string | null) => (m === 'Qr' ? 'QR' : m === 'Location' ? 'location' : m === 'Manual' ? 'entered by hand' : m === 'Staff' ? 'stopped by the office' : m === 'Auto' ? 'closed at midnight' : '');
    if (l.inMethod === 'Manual') return 'entered by the teacher later';
    return `clocked in by ${how(l.inMethod)}${l.outMethod ? ', out by ' + how(l.outMethod) : ''}`;
  }

  private loadOptions(): void {
    if (this.options()) return;
    this.api.get<LectureOptions>('lectures/options').subscribe({ next: o => this.options.set(o), error: e => this.form.fail(errorMessage(e)) });
  }

  protected readonly chapters = signal<LectureChapters['chapters']>([]);

  protected toggleChapter(id: string): void {
    const list = this.model.chapterIds;
    this.model.chapterIds = list.includes(id) ? list.filter(x => x !== id) : [...list, id];
  }

  protected openRecord(): void {
    this.loadOptions();
    this.chapters.set([]);
    this.editing.set(null);
    this.model = this.blank();
    this.form.show();
  }

  protected openEdit(l: LectureCard): void {
    this.loadOptions();
    this.editing.set(l);
    this.chapters.set([]);
    this.api.get<LectureChapters>(`lectures/${l.id}/chapters`).subscribe({ next: c => this.chapters.set(c.chapters), error: () => this.chapters.set([]) });
    this.api.get<{ lecture: { facultyId: string | null; subjectId: string | null; topic: string; homework: string; chapterIds: string[]; courses: { id: string }[]; date: string } }>(`lectures/${l.id}/roll`).subscribe({
      next: r => {
        this.model = {
          date: r.lecture.date, startTime: this.localTime(l.startAtUtc), endTime: l.endAtUtc ? this.localTime(l.endAtUtc) : '',
          facultyId: r.lecture.facultyId ?? '', subjectId: r.lecture.subjectId ?? '', courseIds: r.lecture.courses.map(c => c.id), topic: r.lecture.topic,
          homework: r.lecture.homework, chapterIds: r.lecture.chapterIds,
        };
        this.form.show();
      },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  protected toggleCourse(id: string): void {
    const list = this.model.courseIds;
    this.model.courseIds = list.includes(id) ? list.filter(x => x !== id) : [...list, id];
  }

  protected saveLecture(): void {
    const m = this.model;
    const editing = this.editing();
    if (!m.courseIds.length) return this.form.fail('Pick the course or courses that attended.');
    if ((!editing || editing.byOffice) && (!m.date || !m.startTime || !m.endTime)) return this.form.fail('Enter the date, and when the lecture started and ended.');
    const body = { ...m, facultyId: m.facultyId || null, subjectId: m.subjectId || null, chapterIds: editing ? m.chapterIds : null };
    const request = editing ? this.api.put(`lectures/${editing.id}`, body) : this.api.post<{ id: string }>('lectures', body);
    this.form.submit(request, (r: unknown) => {
      this.notify.success(editing ? 'Lecture updated' : 'Lecture recorded — now take the roll');
      if (!editing && m.date !== this.date()) this.date.set(m.date);
      this.load();
      if (!editing) this.rollFor.set((r as { id: string }).id);
    });
  }

  protected rollSaved(): void {
    this.rollFor.set(null);
    this.notify.success('Attendance saved');
    this.load();
  }

  protected remove(id: string): void {
    this.confirmDelete.set('');
    this.api.delete(`lectures/${id}`).subscribe({
      next: () => { this.notify.success('Lecture deleted'); this.load(); },
      error: e => this.error.set(errorMessage(e)),
    });
  }
}
