import { Component, EnvironmentInjector, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, errorMessage } from '../../core/api';
import { AuthService } from '../../core/auth.service';
import { UI } from '../../shared/ui';
import { TeachingInkedSlideComponent } from '../teaching/teaching-ink';
import { StudentClass, StudentClassRow, StudentNote, StudentNoteRow, templateOf } from '../teaching/teaching-model';
import { downloadPdf, pdfName } from '../teaching/teaching-pdf';
import { downloadPptx } from '../teaching/teaching-pptx';
import { TeachingSlideComponent } from '../teaching/teaching-slide';

/** The presentations teachers have shared with the student's course. */
@Component({
  selector: 'app-student-notes',
  imports: [UI, RouterLink],
  template: `
    <div class="page-header">
      <div>
        <div class="page-kicker">STUDY NOTES</div>
        <h1>Notes from your teachers</h1>
        <p>Chapter slides your teachers have shared with your course. Open one to revise, or download it.</p>
      </div>
    </div>
    @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }
    @if (groups().length > 1) {
      <nav class="sn-jump" aria-label="Subjects">
        @for (g of groups(); track g.subject) { <a [href]="'#sn-' + $index" (click)="jump($event, $index)">{{ g.subject }} <small>{{ g.count }}</small></a> }
      </nav>
    }
    @for (g of groups(); track g.subject; let gi = $index) {
      <section class="sn-subject" [id]="'sn-' + gi">
        <h2>{{ g.subject }}</h2>
        @for (c of g.chapters; track c.title) {
          <h3>{{ c.title }}</h3>
          <div class="sn-grid">
            @for (n of c.notes; track n.id) {
              <a class="sn-card" [routerLink]="['/student/notes', n.id]" [style.--accent]="n.accent">
                <span class="sn-swatch" [style.background]="bgOf(n.theme)" [class.light]="lightOf(n.theme)"><b>{{ n.subject }}</b></span>
                <strong>{{ n.title }}</strong>
                <small>{{ n.slideCount }} slides{{ n.teacher ? ' · ' + n.teacher : '' }}</small>
                <small class="muted">Shared {{ n.publishedAtUtc | day }}{{ n.shareAnswers ? ' · with answers' : '' }}</small>
              </a>
            }
          </div>
        }
      </section>
    } @empty {
      @if (loaded()) {
        <div class="sn-empty"><strong>No notes yet</strong><p>When a teacher shares a chapter's slides with your course, they appear here.</p></div>
      }
    }
  `,
  styles: [`
    .sn-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(240px, 1fr)); gap: 14px; }
    .sn-card { display: flex; flex-direction: column; gap: 4px; padding-bottom: 12px; background: #fff; border: 1px solid #edf0f5; border-radius: 12px; overflow: hidden; color: inherit; text-decoration: none; }
    .sn-card:hover { border-color: #c9c5f5; }
    .sn-card:focus-visible { outline: 2px solid #5147df; outline-offset: 2px; }
    .sn-card strong { padding: 8px 14px 0; font-size: 15px; }
    .sn-card small { padding: 0 14px; font-size: 12px; color: #6d7186; }
    .sn-swatch { display: flex; align-items: flex-end; height: 70px; padding: 10px 14px; background: #101b2c; border-bottom: 4px solid var(--accent); }
    .sn-swatch.light { background: #f5f7fa; }
    .sn-swatch b { font-size: 11px; letter-spacing: .08em; text-transform: uppercase; color: #101b2c; background: var(--accent); padding: 3px 8px; border-radius: 6px; }
    .sn-subject { margin-bottom: 22px; scroll-margin-top: 80px; }
    .sn-subject h2 { margin: 0 0 4px; font-size: 18px; }
    .sn-subject h3 { margin: 14px 0 8px; font-size: 13px; color: #4b5068; text-transform: uppercase; letter-spacing: .06em; }
    .sn-jump { display: flex; flex-wrap: wrap; gap: 8px; margin-bottom: 16px; }
    .sn-jump a { padding: 6px 12px; border-radius: 999px; background: #fff; border: 1px solid #e3e6ee; color: inherit; text-decoration: none; font-size: 13px; font-weight: 600; }
    .sn-jump a small { color: #6d7186; font-weight: 400; margin-left: 2px; }
    .sn-jump a:hover { border-color: #c9c5f5; }
    .sn-empty { grid-column: 1 / -1; text-align: center; padding: 36px 16px; background: #fff; border: 1px dashed #d8d6f5; border-radius: 12px; }
    .sn-empty p { margin: 6px 0 0; color: #6d7186; font-size: 13px; }
  `],
})
export class StudentNotesComponent {
  protected bgOf(theme: string): string { return templateOf(theme).bg; }
  protected lightOf(theme: string): boolean { return templateOf(theme).light; }
  private readonly api = inject(Api);
  protected readonly notes = signal<StudentNoteRow[]>([]);
  protected readonly loaded = signal(false);
  protected readonly error = signal('');
  /** Notes by subject, then by syllabus chapter in syllabus order; notes without a chapter come last. */
  protected readonly groups = computed(() => {
    const bySubject = new Map<string, StudentNoteRow[]>();
    for (const n of this.notes()) {
      const key = n.subject.trim() || 'Other';
      bySubject.set(key, [...(bySubject.get(key) ?? []), n]);
    }
    return [...bySubject.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([subject, list]) => {
      const byChapter = new Map<string, { title: string; position: number; notes: StudentNoteRow[] }>();
      for (const n of list) {
        const title = n.chapter || 'Other notes';
        const entry = byChapter.get(title) ?? { title, position: n.chapter ? n.chapterPosition ?? 9_000 : 10_000, notes: [] };
        entry.notes.push(n);
        byChapter.set(title, entry);
      }
      const chapters = [...byChapter.values()].sort((a, b) => a.position - b.position || a.title.localeCompare(b.title));
      return { subject, count: list.length, chapters };
    });
  });

  protected jump(event: Event, index: number): void {
    event.preventDefault();
    document.getElementById('sn-' + index)?.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  constructor() {
    this.api.get<StudentNoteRow[]>('me/student/notes').subscribe({
      next: n => { this.notes.set(n); this.loaded.set(true); },
      error: e => this.error.set(errorMessage(e)),
    });
  }
}

/**
 * One shared presentation, slide after slide, with answers when the teacher shared them. Classes the teacher
 * shared show the same slides with what the teacher wrote on them in class.
 */
@Component({
  selector: 'app-student-note',
  imports: [UI, RouterLink, TeachingSlideComponent, TeachingInkedSlideComponent],
  template: `
    @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }
    <a class="text-button" routerLink="/student/notes">← All notes</a>
    @if (note(); as n) {
      <div class="page-header gap-top">
        <div>
          <div class="page-kicker">{{ n.subject }}{{ n.className ? ' · ' + n.className : '' }}</div>
          <h1>{{ n.title }}</h1>
          <p>{{ n.slides.length }} slides{{ n.shareAnswers ? ' with answers' : '' }} · updated {{ n.updatedAtUtc | day }}</p>
        </div>
        <div class="button-row tight">
          <button type="button" class="primary" [disabled]="!!pdfProgress() || loadingClass()" (click)="downloadPdf()">{{ pdfProgress() || '⤓ PDF' }}</button>
          @if (!lesson()) {
            <button type="button" class="secondary" [disabled]="exporting()" (click)="download()">{{ exporting() ? 'Preparing…' : '⤓ PowerPoint' }}</button>
          }
        </div>
      </div>
      @if (n.classes.length) {
        <div class="sn-tabs" role="tablist" aria-label="Slides or a class">
          <button type="button" role="tab" [attr.aria-selected]="!lesson()" [class.active]="!lesson() && !loadingClass()" (click)="showSlides()">Slides</button>
          @for (c of n.classes; track c.id) {
            <button type="button" role="tab" [attr.aria-selected]="lesson()?.session?.id === c.id" [class.active]="lesson()?.session?.id === c.id" (click)="openClass(c)">
              ✍ {{ classLabel(c) }}
            </button>
          }
        </div>
      }
      @if (lesson(); as c) {
        <p class="muted small">The slides as your teacher taught them, with what they wrote in class.</p>
        <div class="sn-slides">
          <app-teaching-inked-slide [deck]="c.deck" [index]="-1" [academyName]="academyName()" [logoUrl]="logoUrl()" [strokes]="c.ink[0]" />
          @for (s of c.deck.slides; track $index; let i = $index) {
            <app-teaching-inked-slide [deck]="c.deck" [index]="i" [academyName]="academyName()" [logoUrl]="logoUrl()" [strokes]="c.ink[i + 1]" />
            @if (s.answer && s.show !== 'always') {
              <details class="sn-answer"><summary>Show answer</summary><p>{{ s.answer }}</p></details>
            }
          }
        </div>
      } @else {
        <div class="sn-slides">
          <app-teaching-slide [deck]="n" [index]="-1" [academyName]="academyName()" [logoUrl]="logoUrl()" />
          @for (s of n.slides; track $index; let i = $index) {
            <app-teaching-slide [deck]="n" [index]="i" [academyName]="academyName()" [logoUrl]="logoUrl()" />
            @if (s.answer && s.show !== 'always') {
              <details class="sn-answer"><summary>Show answer</summary><p>{{ s.answer }}</p></details>
            }
          }
        </div>
      }
    }
  `,
  styles: [`
    .sn-slides { display: grid; gap: 14px; max-width: 900px; }
    .sn-tabs { display: flex; flex-wrap: wrap; gap: 8px; margin: 0 0 12px; }
    .sn-tabs button { border: 1px solid #d8d6f5; background: #fff; color: #3b3f58; border-radius: 999px; padding: 6px 14px; font-size: 13px; font-weight: 600; cursor: pointer; }
    .sn-tabs button.active { background: #5147df; border-color: #5147df; color: #fff; }
    .sn-answer { margin-top: -6px; background: #fff7e0; border-radius: 10px; padding: 10px 14px; }
    .sn-answer summary { cursor: pointer; font-weight: 700; color: #6a5310; }
    .sn-answer p { margin: 8px 0 0; white-space: pre-wrap; line-height: 1.5; }
  `],
})
export class StudentNoteComponent {
  private readonly api = inject(Api);
  private readonly auth = inject(AuthService);
  protected readonly note = signal<StudentNote | null>(null);
  protected readonly error = signal('');
  protected readonly exporting = signal(false);
  protected readonly pdfProgress = signal('');
  /** The shared class on screen; null shows the plain slides. */
  protected readonly lesson = signal<StudentClass | null>(null);
  protected readonly loadingClass = signal(false);
  protected readonly academyName = computed(() => this.auth.tenant()?.name ?? '');
  protected readonly logoUrl = computed(() => this.auth.tenant()?.logoUrl ?? null);
  private readonly injector = inject(EnvironmentInjector);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id');

  constructor() {
    this.api.get<StudentNote>(`me/student/notes/${this.id}`).subscribe({ next: n => this.note.set(n), error: e => this.error.set(errorMessage(e)) });
  }

  protected classLabel(c: StudentClassRow): string {
    const when = new Date(c.createdAtUtc).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' });
    return c.title ? `${c.title} (${when})` : `Class of ${when}`;
  }

  protected showSlides(): void {
    this.lesson.set(null);
  }

  protected openClass(c: StudentClassRow): void {
    this.loadingClass.set(true);
    this.error.set('');
    this.api.get<StudentClass>(`me/student/notes/${this.id}/classes/${c.id}`).subscribe({
      next: l => { this.lesson.set(l); this.loadingClass.set(false); },
      error: e => { this.loadingClass.set(false); this.error.set(errorMessage(e)); },
    });
  }

  /** The slides on screen as a PDF: the plain slides, or the class with the teacher's writing. */
  protected async downloadPdf(): Promise<void> {
    const n = this.note();
    if (!n) return;
    const l = this.lesson();
    this.pdfProgress.set('Making PDF…');
    try {
      await downloadPdf(l?.deck ?? n, {
        academy: { name: this.academyName(), logoUrl: this.logoUrl() }, injector: this.injector,
        fileName: pdfName(n.title, l ? this.classLabel(l.session) : ''), ink: l?.ink, answers: l ? l.shareAnswers : n.shareAnswers,
        onProgress: (done, total) => this.pdfProgress.set(`Making PDF… ${done}/${total}`),
      });
    } catch {
      this.error.set('The PDF could not be made. Please try again.');
    } finally {
      this.pdfProgress.set('');
    }
  }

  protected async download(): Promise<void> {
    const n = this.note();
    if (!n) return;
    this.exporting.set(true);
    try {
      await downloadPptx(n, { name: this.academyName(), logoUrl: this.logoUrl(), address: this.auth.tenant()?.address, phone: this.auth.tenant()?.phone });
    } catch {
      this.error.set('The file could not be created. Please try again.');
    } finally {
      this.exporting.set(false);
    }
  }
}
