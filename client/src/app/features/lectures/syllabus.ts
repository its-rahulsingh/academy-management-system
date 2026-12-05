import { Component, inject, signal } from '@angular/core';
import { Api, FormState, Notify, errorMessage } from '../../core/api';
import { SyllabusChapterRow, SyllabusPage } from '../../core/models';
import { UI } from '../../shared/ui';

/**
 * Each course's syllabus by subject: its chapters in teaching order, and how far teaching has got. A chapter is done
 * when a lecture covered it (the teacher ticks it at clock-out) or when it is ticked here.
 */
@Component({
  selector: 'app-syllabus',
  imports: [UI],
  template: `
    <div class="page-header">
      <div>
        <div class="page-kicker">CLASSES AND ATTENDANCE</div>
        <h1>Syllabus progress</h1>
        <p>Chapters per course and subject. Teachers tick what they covered when they clock out; you can also tick them here.</p>
      </div>
      <div class="page-actions"><button type="button" class="primary" [disabled]="!page()?.courseId" (click)="openAdd()">＋ Add chapters</button></div>
    </div>
    @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }

    @if (page(); as p) {
      <div class="sy-courses">
        @for (c of p.courses; track c.id) {
          <button type="button" class="sy-course" [class.on]="c.id === p.courseId" (click)="load(c.id)">
            <strong>{{ c.name }}</strong>
            <small>{{ c.total ? c.done + ' of ' + c.total + ' chapters' : 'No chapters yet' }}</small>
            @if (c.total) { <span class="sy-bar"><i [style.width.%]="(100 * c.done) / c.total"></i></span> }
          </button>
        } @empty {
          <p class="empty">Add courses first.</p>
        }
      </div>

      @for (s of p.subjects; track s.subjectId) {
        <section class="surface sy-subject">
          <div class="sy-head">
            <h3>{{ s.subjectName }}</h3>
            <span>{{ s.total ? s.done + ' / ' + s.total + ' · ' + s.percent + '%' : 'No chapters' }}</span>
            <button type="button" class="text-button" (click)="openAdd(s.subjectId)">＋ Chapters</button>
          </div>
          @if (s.total) { <div class="sy-bar wide"><i [style.width.%]="s.percent"></i></div> }
          <ol class="sy-list">
            @for (c of s.chapters; track c.id; let first = $first; let last = $last) {
              <li [class.done]="c.done">
                <label class="check"><input type="checkbox" [checked]="c.done" [disabled]="c.taughtOn.length > 0" (change)="toggle(c)"
                  [title]="c.taughtOn.length ? 'Covered in a lecture' : 'Mark done'" /></label>
                <span class="sy-title">{{ c.title }}
                  <small>{{ c.taughtOn.length ? 'Taught ' + taught(c) : c.doneOn ? 'Marked done ' + (c.doneOn | day) : '' }}</small>
                </span>
                <span class="sy-tools">
                  <button type="button" class="icon-button" [disabled]="first" (click)="move(c, true)" aria-label="Move up">↑</button>
                  <button type="button" class="icon-button" [disabled]="last" (click)="move(c, false)" aria-label="Move down">↓</button>
                  <button type="button" class="icon-button" (click)="rename(c)" aria-label="Rename">✎</button>
                  <button type="button" class="icon-button" (click)="remove(c)" aria-label="Delete">✕</button>
                </span>
              </li>
            }
          </ol>
        </section>
      } @empty {
        @if (p.courseId) { <div class="surface empty">This course has no subjects yet. Link subjects to it on the Courses page, or add chapters for any subject.</div> }
      }
    } @else if (!error()) {
      <app-skeleton kind="page" />
    }

    @if (form.open()) {
      <app-modal title="Add chapters" saveLabel="Add" [busy]="form.busy()" [error]="form.error()" (closed)="form.close()" (saved)="add()">
        <label for="syS">Subject *</label>
        <select id="syS" [(ngModel)]="model.subjectId">
          <option value="">Pick a subject</option>
          @for (s of page()?.allSubjects ?? []; track s.id) { <option [value]="s.id">{{ s.name }}</option> }
        </select>
        <label for="syT">Chapters, one per line *</label>
        <textarea id="syT" rows="8" [(ngModel)]="model.text" placeholder="1. Units and measurement&#10;2. Motion in a straight line&#10;3. Laws of motion"></textarea>
        <p class="helper">They are added after the existing chapters, in this order.</p>
      </app-modal>
    }
  `,
  styles: [`
    .sy-courses { display: grid; grid-template-columns: repeat(auto-fill, minmax(180px, 1fr)); gap: 8px; margin-bottom: 14px; }
    .sy-course { display: flex; flex-direction: column; align-items: flex-start; gap: 2px; padding: 10px 12px; border: 1px solid #e3e5f2; border-radius: 10px; background: #fff; cursor: pointer; font: inherit; text-align: left; }
    .sy-course.on { border-color: #5147df; box-shadow: 0 0 0 1px #5147df inset; }
    .sy-course small { color: #6d7186; font-size: 12px; }
    .sy-bar { display: block; width: 100%; height: 5px; border-radius: 99px; background: #eceefa; overflow: hidden; margin-top: 4px; }
    .sy-bar i { display: block; height: 100%; background: #17a367; }
    .sy-bar.wide { margin: 0 0 8px; }
    .sy-subject { margin-bottom: 12px; }
    .sy-head { display: flex; align-items: baseline; gap: 10px; flex-wrap: wrap; }
    .sy-head h3 { margin: 0; font-size: 15px; }
    .sy-head span { color: #6d7186; font-size: 13px; }
    .sy-head .text-button { margin-left: auto; }
    .sy-list { list-style: none; margin: 0; padding: 0; counter-reset: ch; }
    .sy-list li { display: flex; align-items: center; gap: 8px; padding: 6px 0; border-top: 1px solid #f1f3f7; counter-increment: ch; }
    .sy-list li::before { content: counter(ch) "."; color: #a4a9bb; font-size: 12px; width: 22px; text-align: right; }
    .sy-list li.done .sy-title { color: #17784c; }
    .sy-title { flex: 1; display: flex; flex-direction: column; font-size: 13px; font-weight: 600; min-width: 0; }
    .sy-title small { color: #8a8ea3; font-weight: 400; font-size: 11px; }
    .sy-tools { display: flex; gap: 2px; }
    .icon-button { border: 0; background: transparent; color: #8a8ea3; cursor: pointer; padding: 4px 6px; border-radius: 6px; font: inherit; }
    .icon-button:hover:not(:disabled) { background: #f1f2f8; color: #3b3f58; }
    .icon-button:disabled { opacity: .3; cursor: default; }
  `],
})
export class SyllabusComponent {
  private readonly api = inject(Api);
  private readonly notify = inject(Notify);
  protected readonly page = signal<SyllabusPage | null>(null);
  protected readonly error = signal('');
  protected readonly form = new FormState();
  protected model = { subjectId: '', text: '' };

  constructor() {
    this.load();
  }

  protected load(courseId?: string): void {
    this.api.get<SyllabusPage>('syllabus', { courseId: courseId ?? this.page()?.courseId ?? null }).subscribe({
      next: p => { this.error.set(''); this.page.set(p); },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  protected taught(c: SyllabusChapterRow): string {
    const dates = c.taughtOn.map(d => new Date(`${d}T00:00:00Z`).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', timeZone: 'UTC' }));
    return dates.length > 3 ? `${dates.slice(0, 3).join(', ')} +${dates.length - 3}` : dates.join(', ');
  }

  protected openAdd(subjectId = ''): void {
    this.model = { subjectId, text: '' };
    this.form.show();
  }

  protected add(): void {
    const titles = this.model.text.split('\n').map(t => t.replace(/^\s*\d+[.)]\s*/, '').trim()).filter(Boolean);
    if (!this.model.subjectId || !titles.length) return this.form.fail('Pick the subject and enter at least one chapter.');
    this.form.submit(this.api.post('syllabus', { courseId: this.page()?.courseId, subjectId: this.model.subjectId, titles }), () => {
      this.notify.success(`${titles.length} ${titles.length === 1 ? 'chapter' : 'chapters'} added`);
      this.load();
    });
  }

  private update(c: SyllabusChapterRow, title: string, done: boolean): void {
    this.api.put(`syllabus/${c.id}`, { title, done }).subscribe({ next: () => this.load(), error: e => this.error.set(errorMessage(e)) });
  }

  protected toggle(c: SyllabusChapterRow): void {
    this.update(c, c.title, !c.doneOn);
  }

  protected rename(c: SyllabusChapterRow): void {
    const title = prompt('Chapter name', c.title)?.trim();
    if (title && title !== c.title) this.update(c, title, !!c.doneOn);
  }

  protected move(c: SyllabusChapterRow, up: boolean): void {
    this.api.post(`syllabus/${c.id}/move?up=${up}`, {}).subscribe({ next: () => this.load(), error: e => this.error.set(errorMessage(e)) });
  }

  protected remove(c: SyllabusChapterRow): void {
    if (!confirm(`Delete the chapter "${c.title}"?${c.taughtOn.length ? ' Lectures that covered it will no longer show it.' : ''}`)) return;
    this.api.delete(`syllabus/${c.id}`).subscribe({ next: () => { this.notify.success('Chapter deleted'); this.load(); }, error: e => this.error.set(errorMessage(e)) });
  }
}
