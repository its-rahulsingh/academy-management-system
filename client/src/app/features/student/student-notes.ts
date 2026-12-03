import { Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, errorMessage } from '../../core/api';
import { AuthService } from '../../core/auth.service';
import { UI } from '../../shared/ui';
import { StudentNote, StudentNoteRow } from '../teaching/teaching-model';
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
    <div class="sn-grid">
      @for (n of notes(); track n.id) {
        <a class="sn-card" [routerLink]="['/student/notes', n.id]" [style.--accent]="n.accent">
          <span class="sn-swatch" [class.light]="n.theme === 'Light'"><b>{{ n.subject }}</b></span>
          <strong>{{ n.title }}</strong>
          <small>{{ n.slideCount }} slides{{ n.teacher ? ' · ' + n.teacher : '' }}</small>
          <small class="muted">Shared {{ n.publishedAtUtc | day }}{{ n.shareAnswers ? ' · with answers' : '' }}</small>
        </a>
      } @empty {
        @if (loaded()) {
          <div class="sn-empty"><strong>No notes yet</strong><p>When a teacher shares a chapter's slides with your course, they appear here.</p></div>
        }
      }
    </div>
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
    .sn-empty { grid-column: 1 / -1; text-align: center; padding: 36px 16px; background: #fff; border: 1px dashed #d8d6f5; border-radius: 12px; }
    .sn-empty p { margin: 6px 0 0; color: #6d7186; font-size: 13px; }
  `],
})
export class StudentNotesComponent {
  private readonly api = inject(Api);
  protected readonly notes = signal<StudentNoteRow[]>([]);
  protected readonly loaded = signal(false);
  protected readonly error = signal('');

  constructor() {
    this.api.get<StudentNoteRow[]>('me/student/notes').subscribe({
      next: n => { this.notes.set(n); this.loaded.set(true); },
      error: e => this.error.set(errorMessage(e)),
    });
  }
}

/** One shared presentation, slide after slide, with answers when the teacher shared them. */
@Component({
  selector: 'app-student-note',
  imports: [UI, RouterLink, TeachingSlideComponent],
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
        <button type="button" class="primary" [disabled]="exporting()" (click)="download()">{{ exporting() ? 'Preparing…' : '⤓ Download' }}</button>
      </div>
      <div class="sn-slides">
        <app-teaching-slide [deck]="n" [index]="-1" [academyName]="academyName()" [logoUrl]="logoUrl()" />
        @for (s of n.slides; track $index; let i = $index) {
          <app-teaching-slide [deck]="n" [index]="i" [academyName]="academyName()" [logoUrl]="logoUrl()" />
          @if (s.answer) {
            <details class="sn-answer"><summary>Show answer</summary><p>{{ s.answer }}</p></details>
          }
        }
      </div>
    }
  `,
  styles: [`
    .sn-slides { display: grid; gap: 14px; max-width: 900px; }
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
  protected readonly academyName = computed(() => this.auth.tenant()?.name ?? '');
  protected readonly logoUrl = computed(() => this.auth.tenant()?.logoUrl ?? null);

  constructor() {
    const id = inject(ActivatedRoute).snapshot.paramMap.get('id');
    this.api.get<StudentNote>(`me/student/notes/${id}`).subscribe({ next: n => this.note.set(n), error: e => this.error.set(errorMessage(e)) });
  }

  protected async download(): Promise<void> {
    const n = this.note();
    if (!n) return;
    this.exporting.set(true);
    try {
      await downloadPptx(n, { name: this.academyName(), logoUrl: this.logoUrl() });
    } catch {
      this.error.set('The file could not be created. Please try again.');
    } finally {
      this.exporting.set(false);
    }
  }
}
