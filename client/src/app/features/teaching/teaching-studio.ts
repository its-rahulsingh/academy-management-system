import { Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { Api, Notify, errorMessage } from '../../core/api';
import { AuthService } from '../../core/auth.service';
import { UI } from '../../shared/ui';
import { ACCENTS, SLIDE_TYPES, SUBJECTS, SlideType, TeachingDeck, TeachingDeckRow, TeachingSlide, TeachingStatus, questionNumber } from './teaching-model';
import { downloadPptx } from './teaching-pptx';
import { TeachingSlideComponent } from './teaching-slide';

type View = 'list' | 'new' | 'edit';

/**
 * Teaching Studio: turn chapter notes into classroom presentations. Paste or upload notes, get one question per
 * slide in the academy's style, review the slides and the private answers, then download a PowerPoint.
 * Used by staff (/app/teaching) and by faculty in their portal (/teacher/teaching).
 */
@Component({
  selector: 'app-teaching-studio',
  imports: [UI, TeachingSlideComponent],
  styleUrl: './teaching-studio.css',
  template: `
    @if (view() === 'list') {
      <div class="page-header">
        <div>
          <div class="page-kicker">TEACHING STUDIO</div>
          <h1>Presentations</h1>
          <p>Turn chapter notes into classroom slides: one question per slide, in your academy's style, with your answers kept private.</p>
        </div>
        <button type="button" class="primary" (click)="startNew()">＋ New presentation</button>
      </div>
      @if (status(); as st) {
        <div class="ts-status" [class.on]="aiLeft()">
          @if (!st.aiEnabled) {
            AI conversion is not set up yet. Neatly numbered notes still convert with the built-in rules; PDFs and photos need AI.
          } @else if (st.aiLimit === 0) {
            Your academy's plan does not include AI conversion. Neatly numbered notes convert with the built-in rules; upgrading the plan adds AI.
          } @else if (st.aiLimit === null) {
            ✦ AI conversion is on: any notes, PDFs and photos of notes work.
          } @else {
            ✦ AI conversion: {{ st.aiUsed }} of {{ st.aiLimit }} used this month{{ aiLeft() ? '' : ' — the rest of the month uses the built-in rules' }}.
          }
        </div>
      }
      @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }
      <div class="ts-grid">
        @for (d of decks(); track d.id) {
          <article class="ts-card" [style.--accent]="d.accent">
            <button type="button" class="ts-card-main" (click)="open(d.id)">
              <span class="ts-swatch" [class.light]="d.theme === 'Light'"><b>{{ d.pattern }}</b></span>
              <strong>{{ d.title }}</strong>
              <small>{{ d.subject }}{{ d.className ? ' · ' + d.className : '' }} · {{ d.slideCount }} slides</small>
              <small class="muted">{{ d.owner ? d.owner + ' · ' : '' }}{{ d.updatedAtUtc | day }} · {{ d.convertedBy === 'AI' ? 'AI' : 'Rules' }}</small>
              @if (d.publishedCourses) { <small class="ts-shared">Shared with students · {{ d.publishedCourses }} {{ d.publishedCourses === 1 ? 'course' : 'courses' }}</small> }
            </button>
            <div class="ts-card-actions">
              <button type="button" class="table-action" (click)="presentDeck(d.id)">▶ Present</button>
              <button type="button" class="table-action" (click)="duplicate(d.id)">Duplicate</button>
              @if (confirmDelete() === d.id) {
                <button type="button" class="table-action danger-text" (click)="remove(d.id)">Confirm delete</button>
                <button type="button" class="table-action" (click)="confirmDelete.set('')">Keep</button>
              } @else {
                <button type="button" class="table-action danger-text" (click)="confirmDelete.set(d.id)">Delete</button>
              }
            </div>
          </article>
        } @empty {
          <div class="ts-empty">
            <strong>No presentations yet</strong>
            <p>Start with a chapter's notes: paste them, or upload a Word file, PDF or photo.</p>
            <button type="button" class="primary" (click)="startNew()">＋ New presentation</button>
          </div>
        }
      </div>
    }

    @if (view() === 'new') {
      <div class="page-header">
        <div>
          <div class="page-kicker">TEACHING STUDIO</div>
          <h1>New presentation</h1>
          <p>Add the chapter's notes. Each question becomes a slide; answers go into the presenter notes.</p>
        </div>
        <button type="button" class="secondary" (click)="view.set('list')">← Presentations</button>
      </div>
      @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }
      <section class="surface ts-form">
        <div class="three-fields">
          <div><label for="ts-title">Chapter *</label><input id="ts-title" [(ngModel)]="form.title" maxlength="200" placeholder="e.g. Laws of Motion" /></div>
          <div>
            <label for="ts-subject">Subject *</label>
            <input id="ts-subject" [(ngModel)]="form.subject" maxlength="80" list="ts-subjects" placeholder="e.g. Physics" />
            <datalist id="ts-subjects">@for (s of subjects; track s) { <option [value]="s"></option> }</datalist>
          </div>
          <div><label for="ts-class">Class / batch</label><input id="ts-class" [(ngModel)]="form.className" maxlength="80" placeholder="e.g. Class 11" /></div>
        </div>
        <label for="ts-notes">Paste the notes</label>
        <textarea id="ts-notes" rows="12" [(ngModel)]="form.notes" placeholder="Q1. State Newton's first law.&#10;Ans: ...&#10;&#10;Q2. A force of 10 N acts on 2 kg. Find the acceleration."></textarea>
        <div class="ts-or">or</div>
        <label class="proof-drop">
          <input type="file" accept=".txt,.md,.docx,.pdf,.png,.jpg,.jpeg,.webp" (change)="pickFile($event)" />
          <span>{{ file() ? '📄 ' + file()!.name : '＋ Upload notes: Word, PDF, text or a photo' }}</span>
          <small>Up to {{ status()?.maxFileMb ?? 10 }} MB. PDFs and photos need AI conversion.</small>
        </label>
        @if (file()) { <button type="button" class="text-button" (click)="file.set(null)">Remove file</button> }
        <label class="check gap-top">
          <input type="checkbox" [(ngModel)]="form.useAi" [disabled]="!aiLeft()" />
          Use AI to find the questions and write answers{{ aiLeft() ? '' : !status()?.aiEnabled ? ' (not set up yet)' : status()?.aiLimit === 0 ? ' (not in your plan)' : ' (this month’s AI conversions are used up)' }}
        </label>
        <div class="ts-actions">
          <button type="button" class="primary" [disabled]="busy()" (click)="convert()">{{ busy() ? (form.useAi && aiLeft() ? 'Converting with AI… up to a minute' : 'Converting…') : '✦ Make slides' }}</button>
        </div>
      </section>
    }

    @if (view() === 'edit' && deck(); as d) {
      <div class="ts-top">
        <button type="button" class="secondary" (click)="back()">← Presentations</button>
        <div class="ts-top-title">
          <strong>{{ d.title }}</strong>
          <small>{{ d.slides.length }} slides · {{ d.convertedBy === 'AI' ? 'made with AI' : 'made with the built-in rules' }}{{ dirty() ? ' · unsaved changes' : '' }}</small>
        </div>
        <button type="button" class="secondary" [disabled]="busy() || !dirty()" (click)="save()">{{ busy() ? 'Saving…' : 'Save' }}</button>
        <button type="button" class="secondary" [disabled]="exporting()" (click)="download()">{{ exporting() ? 'Preparing…' : '⤓ PowerPoint' }}</button>
        <button type="button" class="primary" [disabled]="busy()" (click)="present()">▶ Present</button>
      </div>
      @if (note()) { <div class="ts-status">{{ note() }}</div> }
      @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }

      <div class="ts-editor">
        <aside class="ts-rail" aria-label="Slides">
          @for (s of d.slides; track $index; let i = $index) {
            <button type="button" class="ts-thumb" [class.active]="i === selected()" (click)="selected.set(i)">
              <span class="ts-num">{{ s.type === 'title' ? '§' : s.type === 'blank' ? '□' : questionNumber(d.slides, i) }}</span>
              <span class="ts-thumb-text">{{ s.question || '(empty)' }}</span>
            </button>
          }
          <div class="ts-rail-actions">
            <button type="button" class="text-button" (click)="addSlide('question')">＋ Question</button>
            <button type="button" class="text-button" (click)="addSlide('blank')">＋ Blank board</button>
          </div>
        </aside>

        <div class="ts-main">
          @if (current(); as s) {
            <app-teaching-slide [deck]="d" [index]="selected()" [academyName]="academyName()" [logoUrl]="logoUrl()" />

            <section class="surface ts-fields">
              <div class="two-fields">
                <div>
                  <label for="ts-type">Slide type</label>
                  <select id="ts-type" [ngModel]="s.type" (ngModelChange)="update({ type: $event })">
                    @for (t of slideTypes; track t.value) { <option [value]="t.value">{{ t.label }}</option> }
                  </select>
                </div>
                <div>
                  <label for="ts-space">Writing space</label>
                  <select id="ts-space" [ngModel]="s.space" (ngModelChange)="update({ space: $event })">
                    <option value="small">Small</option><option value="medium">Medium</option><option value="large">Large</option>
                  </select>
                </div>
              </div>
              <label for="ts-q">{{ s.type === 'title' ? 'Section title' : s.type === 'blank' ? 'Board label (optional)' : 'Question on the slide' }}</label>
              <textarea id="ts-q" rows="4" [ngModel]="s.question" (ngModelChange)="update({ question: $event })"></textarea>
              @if (s.type === 'mcq') {
                <label>Options</label>
                @for (o of s.options ?? []; track $index; let k = $index) {
                  <div class="ts-option">
                    <span>({{ letter(k) }})</span>
                    <input [id]="'ts-opt-' + k" [ngModel]="o" (ngModelChange)="setOption(k, $event)" [attr.aria-label]="'Option ' + letter(k)" />
                    <button type="button" class="table-action danger-text" (click)="removeOption(k)">Remove</button>
                  </div>
                }
                @if ((s.options?.length ?? 0) < 6) { <button type="button" class="text-button" (click)="addOption()">＋ Option</button> }
              }
              @if (s.type !== 'title' && s.type !== 'blank') {
                <label for="ts-a">Your answer / explanation <span class="muted">(private: presenter notes only)</span></label>
                <textarea id="ts-a" rows="4" [ngModel]="s.answer" (ngModelChange)="update({ answer: $event })"></textarea>
              }
              <div class="ts-slide-actions">
                <button type="button" class="secondary" [disabled]="selected() === 0" (click)="move(-1)">↑ Move up</button>
                <button type="button" class="secondary" [disabled]="selected() === d.slides.length - 1" (click)="move(1)">↓ Move down</button>
                <button type="button" class="secondary danger-text" [disabled]="d.slides.length === 1" (click)="deleteSlide()">Delete slide</button>
              </div>
            </section>
          }
        </div>

        <aside class="surface ts-design" aria-label="Design">
          <h3>Presentation</h3>
          <label for="ts-d-title">Chapter</label><input id="ts-d-title" [ngModel]="d.title" (ngModelChange)="patch({ title: $event })" maxlength="200" />
          <label for="ts-d-subject">Subject</label><input id="ts-d-subject" [ngModel]="d.subject" (ngModelChange)="patch({ subject: $event })" maxlength="80" />
          <label for="ts-d-class">Class / batch</label><input id="ts-d-class" [ngModel]="d.className" (ngModelChange)="patch({ className: $event })" maxlength="80" />
          <h3 class="gap-top">Style</h3>
          <label for="ts-d-pattern">Label on question slides</label>
          <input id="ts-d-pattern" [ngModel]="d.pattern" (ngModelChange)="patch({ pattern: $event.toUpperCase() })" maxlength="40" />
          <label>Colour</label>
          <div class="ts-accents">
            @for (c of accents; track c) {
              <button type="button" [style.background]="c" [class.active]="d.accent === c" (click)="patch({ accent: c })" [attr.aria-label]="'Colour ' + c"></button>
            }
            <input type="color" [ngModel]="d.accent" (ngModelChange)="patch({ accent: $event })" aria-label="Custom colour" />
          </div>
          <label>Board</label>
          <div class="segmented">
            <button type="button" [class.active]="d.theme === 'Dark'" (click)="patch({ theme: 'Dark' })">Blackboard</button>
            <button type="button" [class.active]="d.theme === 'Light'" (click)="patch({ theme: 'Light' })">Whiteboard</button>
          </div>
          <p class="helper">The academy's logo and name appear on every slide. Answers are kept in the presenter notes, so the class sees only the question.</p>

          <h3 class="gap-top">Share with students</h3>
          @if (courses().length) {
            <div class="ts-courses">
              @for (c of courses(); track c.id) {
                <label class="check"><input type="checkbox" [checked]="shareTo().includes(c.id)" (change)="toggleCourse(c.id)" /> {{ c.name }}</label>
              }
            </div>
            <label class="check"><input type="checkbox" [ngModel]="shareAnswers()" (ngModelChange)="shareAnswers.set($event)" /> Students can see the answers</label>
            <button type="button" class="secondary ts-publish" [disabled]="busy() || (!shareTo().length && !d.publishedAtUtc)" (click)="publish()">
              {{ !shareTo().length ? 'Stop sharing' : d.publishedAtUtc ? 'Update sharing' : 'Publish to students' }}
            </button>
            <p class="helper">
              @if (d.publishedAtUtc) { Shared with {{ d.courseIds.length }} {{ d.courseIds.length === 1 ? 'course' : 'courses' }} since {{ d.publishedAtUtc | day }}. }
              Students read the slides in their portal and can download them; they always see your latest saved version.
            </p>
          } @else {
            <p class="helper">Add a course first: students see presentations shared with their course.</p>
          }
        </aside>
      </div>
    }
  `,
})
export class TeachingStudioComponent {
  private readonly api = inject(Api);
  private readonly auth = inject(AuthService);
  private readonly notify = inject(Notify);
  private readonly router = inject(Router);

  protected readonly subjects = SUBJECTS;
  protected readonly accents = ACCENTS;
  protected readonly slideTypes = SLIDE_TYPES;
  protected readonly questionNumber = questionNumber;

  protected readonly view = signal<View>('list');
  protected readonly status = signal<TeachingStatus | null>(null);
  protected readonly decks = signal<TeachingDeckRow[]>([]);
  protected readonly deck = signal<TeachingDeck | null>(null);
  protected readonly selected = signal(0);
  protected readonly dirty = signal(false);
  protected readonly busy = signal(false);
  protected readonly exporting = signal(false);
  protected readonly error = signal('');
  protected readonly note = signal('');
  protected readonly confirmDelete = signal('');
  protected readonly file = signal<{ name: string; dataUrl: string } | null>(null);
  protected form = { title: '', subject: '', className: '', notes: '', useAi: true };
  protected readonly courses = signal<{ id: string; name: string }[]>([]);
  protected readonly shareTo = signal<string[]>([]);
  protected readonly shareAnswers = signal(false);
  /** AI can be used for the next conversion: set up, in the plan, and not used up this month. */
  protected readonly aiLeft = computed(() => {
    const st = this.status();
    return !!st?.aiEnabled && (st.aiLimit === null || st.aiUsed < st.aiLimit);
  });

  protected readonly current = computed(() => this.deck()?.slides[this.selected()] ?? null);
  protected readonly academyName = computed(() => this.auth.tenant()?.name ?? 'Academy');
  protected readonly logoUrl = computed(() => this.auth.tenant()?.logoUrl ?? null);

  constructor() {
    this.loadStatus();
    this.loadList();
    this.api.get<{ id: string; name: string }[]>('teaching/courses').subscribe({ next: c => this.courses.set(c), error: () => this.courses.set([]) });
    // Back from presenting: reopen the deck that was on screen.
    const deckId = inject(ActivatedRoute).snapshot.queryParamMap.get('deck');
    if (deckId) this.open(deckId);
  }

  private loadStatus(): void {
    this.api.get<TeachingStatus>('teaching/status').subscribe({ next: s => this.status.set(s), error: e => this.error.set(errorMessage(e)) });
  }

  private loadList(): void {
    this.api.get<TeachingDeckRow[]>('teaching/decks').subscribe({ next: d => this.decks.set(d), error: e => this.error.set(errorMessage(e)) });
  }

  protected startNew(): void {
    this.form = { title: '', subject: '', className: '', notes: '', useAi: this.aiLeft() };
    this.file.set(null);
    this.error.set('');
    this.view.set('new');
  }

  protected pickFile(event: Event): void {
    const input = event.target as HTMLInputElement;
    const chosen = input.files?.[0];
    input.value = '';
    if (!chosen) return;
    const max = (this.status()?.maxFileMb ?? 10) * 1024 * 1024;
    if (chosen.size > max) return this.error.set(`${chosen.name} is larger than ${this.status()?.maxFileMb ?? 10} MB.`);
    const reader = new FileReader();
    reader.onload = () => { this.file.set({ name: chosen.name, dataUrl: String(reader.result) }); this.error.set(''); };
    reader.onerror = () => this.error.set('The file could not be read.');
    reader.readAsDataURL(chosen);
  }

  protected convert(): void {
    if (!this.form.title.trim()) return this.error.set('Enter the chapter name.');
    if (!this.form.subject.trim()) return this.error.set('Enter the subject.');
    if (!this.form.notes.trim() && !this.file()) return this.error.set('Paste the notes or upload a file.');
    this.busy.set(true);
    this.error.set('');
    const body = { ...this.form, fileName: this.file()?.name, fileDataUrl: this.file()?.dataUrl };
    this.api.post<{ deck: TeachingDeck; note: string | null }>('teaching/decks', body).subscribe({
      next: r => {
        this.busy.set(false);
        this.showDeck(r.deck);
        this.note.set(r.note ?? '');
        this.notify.success(`${r.deck.slides.length} slides ready — review them, then present or download`);
        this.loadList();
        this.loadStatus();
      },
      error: e => { this.busy.set(false); this.error.set(errorMessage(e)); },
    });
  }

  protected open(id: string): void {
    this.error.set('');
    this.api.get<TeachingDeck>(`teaching/decks/${id}`).subscribe({ next: d => { this.showDeck(d); this.note.set(''); }, error: e => this.error.set(errorMessage(e)) });
  }

  private showDeck(d: TeachingDeck): void {
    this.deck.set(d);
    this.shareTo.set([...(d.courseIds ?? [])]);
    this.shareAnswers.set(d.shareAnswers);
    this.selected.set(0);
    this.dirty.set(false);
    this.view.set('edit');
  }

  protected back(): void {
    if (this.dirty() && !this.confirmLeave) {
      this.confirmLeave = true;
      this.error.set('You have unsaved changes. Save them, or press "← Presentations" again to leave without saving.');
      return;
    }
    this.confirmLeave = false;
    this.error.set('');
    this.view.set('list');
    this.loadList();
  }
  private confirmLeave = false;

  // ---- editing ----
  protected patch(change: Partial<TeachingDeck>): void {
    const d = this.deck();
    if (!d) return;
    this.deck.set({ ...d, ...change });
    this.dirty.set(true);
    this.confirmLeave = false;
  }

  private setSlides(slides: TeachingSlide[]): void {
    this.patch({ slides });
  }

  protected update(change: Partial<TeachingSlide>): void {
    const d = this.deck();
    if (!d) return;
    const i = this.selected();
    const next = { ...d.slides[i], ...change };
    if (change.type === 'mcq' && !next.options?.length) next.options = ['', '', '', ''];
    if (change.type && change.type !== 'mcq') next.options = null;
    this.setSlides(d.slides.map((s, k) => (k === i ? next : s)));
  }

  protected setOption(k: number, value: string): void {
    const options = [...(this.current()?.options ?? [])];
    options[k] = value;
    this.update({ options });
  }

  protected addOption(): void {
    this.update({ options: [...(this.current()?.options ?? []), ''] });
  }

  protected removeOption(k: number): void {
    this.update({ options: (this.current()?.options ?? []).filter((_, i) => i !== k) });
  }

  protected addSlide(type: SlideType): void {
    const d = this.deck();
    if (!d) return;
    const at = this.selected() + 1;
    const slide: TeachingSlide = { type, question: type === 'blank' ? '' : 'New question', answer: '', space: type === 'blank' ? 'large' : 'medium' };
    this.setSlides([...d.slides.slice(0, at), slide, ...d.slides.slice(at)]);
    this.selected.set(at);
  }

  protected move(by: number): void {
    const d = this.deck();
    if (!d) return;
    const i = this.selected();
    const j = i + by;
    if (j < 0 || j >= d.slides.length) return;
    const slides = [...d.slides];
    [slides[i], slides[j]] = [slides[j], slides[i]];
    this.setSlides(slides);
    this.selected.set(j);
  }

  protected deleteSlide(): void {
    const d = this.deck();
    if (!d || d.slides.length < 2) return;
    const i = this.selected();
    this.setSlides(d.slides.filter((_, k) => k !== i));
    this.selected.set(Math.max(0, Math.min(i, d.slides.length - 2)));
  }

  protected save(after?: () => void): void {
    const d = this.deck();
    if (!d) return;
    this.busy.set(true);
    this.error.set('');
    const body = { title: d.title, subject: d.subject, className: d.className, pattern: d.pattern, accent: d.accent, theme: d.theme, slides: d.slides };
    this.api.put<TeachingDeck>(`teaching/decks/${d.id}`, body).subscribe({
      next: saved => {
        this.busy.set(false);
        this.deck.set(saved);
        this.dirty.set(false);
        this.notify.success('Presentation saved');
        after?.();
      },
      error: e => { this.busy.set(false); this.error.set(errorMessage(e)); },
    });
  }

  protected async download(): Promise<void> {
    const d = this.deck();
    if (!d) return;
    this.exporting.set(true);
    try {
      await downloadPptx(d, { name: this.academyName(), logoUrl: this.logoUrl() });
    } catch {
      this.error.set('The PowerPoint could not be created. Please try again.');
    } finally {
      this.exporting.set(false);
    }
  }

  /** Presents the saved version, saving first if there are changes. */
  protected present(): void {
    const d = this.deck();
    if (!d) return;
    if (this.dirty()) this.save(() => this.presentDeck(d.id));
    else this.presentDeck(d.id);
  }

  protected presentDeck(id: string): void {
    void this.router.navigate(['/present', id]);
  }

  protected toggleCourse(id: string): void {
    this.shareTo.update(list => (list.includes(id) ? list.filter(x => x !== id) : [...list, id]));
  }

  /** Shares the deck with the chosen courses' students (none: private again). Unsaved edits are saved first. */
  protected publish(): void {
    const d = this.deck();
    if (!d) return;
    if (this.dirty()) return this.save(() => this.publish());
    this.busy.set(true);
    this.error.set('');
    const stopping = !this.shareTo().length;
    this.api.put<TeachingDeck>(`teaching/decks/${d.id}/publish`, { courseIds: this.shareTo(), shareAnswers: this.shareAnswers() }).subscribe({
      next: saved => {
        this.busy.set(false);
        this.deck.set(saved);
        this.notify.success(stopping ? 'Students can no longer see this presentation' : 'Shared with students');
      },
      error: e => { this.busy.set(false); this.error.set(errorMessage(e)); },
    });
  }

  protected duplicate(id: string): void {
    this.api.post<TeachingDeck>(`teaching/decks/${id}/duplicate`).subscribe({
      next: () => { this.notify.success('Presentation duplicated'); this.loadList(); },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  protected remove(id: string): void {
    this.confirmDelete.set('');
    this.api.delete(`teaching/decks/${id}`).subscribe({
      next: () => { this.notify.success('Presentation deleted'); this.loadList(); },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  protected letter(k: number): string {
    return String.fromCharCode(97 + k);
  }
}
