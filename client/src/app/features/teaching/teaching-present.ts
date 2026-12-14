import { Component, DestroyRef, ElementRef, afterNextRender, computed, effect, inject, signal, viewChild } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import QRCode from 'qrcode';
import { firstValueFrom } from 'rxjs';
import { Api, errorMessage } from '../../core/api';
import { AuthService } from '../../core/auth.service';
import { DARK_INK, LIGHT_INK, SIZES, Stroke, Tool, compactStrokes, drawInk } from './teaching-ink';
import { LiveLink, keepScreenAwake } from './teaching-live';
import { LiveState, TeachingClass, TeachingDeck, TeachingSessionRow, templateOf } from './teaching-model';
import { TeachingSlideComponent } from './teaching-slide';

/** How long after the pen lifts the slide's writing is saved. */
const SAVE_AFTER_MS = 1500;

/**
 * Presents a deck full screen on the classroom screen or smart board, with a pen to write and solve on each slide.
 * Ink is kept per slide while presenting (going back shows it again). The first stroke starts a class (a
 * TeachingSession): from then on each slide's writing is saved a moment after the pen lifts, so a closed tab or a
 * crash loses almost nothing, and the class can be continued, downloaded as a PDF or shared with students from the
 * studio. Opening with ?session= continues that class on the slides as they were then. The teacher's phone can
 * be paired as a remote that shows the private answers (see TeachingRemoteComponent); both stay in step through
 * the server, so the phone, the keyboard, a presentation clicker or the toolbar can move the slides.
 */
@Component({
  selector: 'app-teaching-present',
  imports: [TeachingSlideComponent],
  styleUrl: './teaching-present.css',
  host: { '(document:keydown)': 'onKey($event)' },
  template: `
    @if (error()) {
      <div class="tp-error" role="alert">
        <p>{{ error() }}</p>
        <button type="button" (click)="exit()">← Back to Teaching studio</button>
      </div>
    }
    @if (deck(); as d) {
      <div class="tp-stage">
        <div class="tp-frame" #frame>
          <app-teaching-slide [deck]="d" [index]="slide() - 1" [academyName]="academyName()" [logoUrl]="logoUrl()" [flat]="true" [revealed]="revealed()" />
          <canvas #ink class="tp-ink" [class.drawing]="tool() !== 'off'" [class.erasing]="tool() === 'eraser'"
            (pointerdown)="down($event)" (pointermove)="move($event)" (pointerup)="up()" (pointercancel)="up()" (pointerleave)="up()"
            aria-label="Writing area"></canvas>
          @if (blank()) { <div class="tp-blank" [class.light]="isLight()"><span>Paused</span></div> }
        </div>
      </div>

      <div class="tp-bar" role="toolbar" aria-label="Presentation controls">
        <button type="button" (click)="back()" [disabled]="slide() === 0 && !revealed()" aria-label="Previous slide" title="Previous (←)">◀</button>
        <span class="tp-count">{{ slide() + 1 }} / {{ total() }}</span>
        <button type="button" (click)="forward()" [disabled]="slide() >= total() - 1 && !canReveal()" [attr.aria-label]="canReveal() ? 'Show the answer' : 'Next slide'"
          [title]="canReveal() ? 'Show the answer (→)' : 'Next (→)'">▶</button>
        @if (clickSlide()) {
          <button type="button" class="tp-reveal" (click)="toggleReveal()" [attr.aria-pressed]="revealed()" title="Show or hide the answer (a)">
            {{ revealed() ? 'Hide answer' : 'Show answer' }}
          </button>
        }
        <span class="tp-sep" aria-hidden="true"></span>
        @for (c of colors(); track c) {
          <button type="button" class="tp-color" [style.--ink]="c" [class.active]="tool() === 'pen' && color() === c"
            (click)="pick('pen', c)" [attr.aria-label]="'Pen ' + c" title="Pen (P)"></button>
        }
        <button type="button" [class.active]="tool() === 'highlighter'" (click)="pick('highlighter')" title="Highlighter (H)">▮ Mark</button>
        <button type="button" [class.active]="tool() === 'eraser'" (click)="pick('eraser')" title="Eraser (E)">⌫ Erase</button>
        <button type="button" [class.active]="tool() === 'off'" (click)="pick('off')" title="Stop writing">✋</button>
        <button type="button" (click)="undo()" [disabled]="!inkCount()" title="Undo (Ctrl+Z)">↶</button>
        <button type="button" (click)="clearInk(true)" [disabled]="!inkCount()" title="Clear this slide (C)">Clear</button>
        @if (saveState() !== 'idle') {
          <span class="tp-saved" [class.bad]="saveState() === 'error'" role="status"
            [title]="saveState() === 'error' ? 'Will try again in a moment' : 'Your writing is saved with this class'">
            {{ saveState() === 'saving' ? 'Saving…' : saveState() === 'saved' ? '✓ Saved' : '⚠ Not saved yet' }}
          </span>
        }
        <span class="tp-sep" aria-hidden="true"></span>
        <button type="button" [class.active]="blank()" (click)="toggleBlank()" title="Blank the screen (B)">{{ blank() ? 'Show' : 'Blank' }}</button>
        <button type="button" (click)="openRemote()" title="Use your phone as a remote">📱{{ remotes() ? ' ✓' : '' }}</button>
        <button type="button" (click)="fullscreen()" title="Full screen (F)">⛶</button>
        <button type="button" (click)="exit()" title="End the presentation">✕</button>
      </div>

      @if (remoteOpen()) {
        <div class="tp-modal" role="dialog" aria-modal="true" aria-labelledby="tp-remote-title" (click)="remoteOpen.set(false)">
          <div class="tp-card" (click)="$event.stopPropagation()">
            <h2 id="tp-remote-title">Your phone as the remote</h2>
            <p>Scan with your phone's camera and sign in with your own account. The phone shows each slide's answer and moves the slides; the class sees only this screen.</p>
            @if (qr()) { <img [src]="qr()" alt="QR code to open the phone remote" width="240" height="240" /> }
            <p class="tp-link">{{ remoteUrl }}</p>
            <p class="tp-state">{{ remotes() ? '✓ Phone connected' : 'Waiting for your phone…' }}</p>
            <button type="button" (click)="remoteOpen.set(false)">Done</button>
          </div>
        </div>
      }
    } @else if (!error()) {
      <div class="tp-loading">Opening the presentation…</div>
    }
  `,
})
export class TeachingPresentComponent {
  private readonly api = inject(Api);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly id = this.route.snapshot.paramMap.get('id') ?? '';
  /** The class being taught; created on the first stroke unless continuing one. */
  private sessionId: string | null = this.route.snapshot.queryParamMap.get('session');
  private creating: Promise<string> | null = null;
  /** Slides whose writing changed since it was last saved. */
  private readonly dirty = new Set<number>();
  private saveTimer: ReturnType<typeof setTimeout> | undefined;
  private saving: Promise<void> | null = null;
  protected readonly saveState = signal<'idle' | 'saving' | 'saved' | 'error'>('idle');
  private readonly frame = viewChild<ElementRef<HTMLDivElement>>('frame');
  private readonly canvas = viewChild<ElementRef<HTMLCanvasElement>>('ink');

  protected readonly deck = signal<TeachingDeck | null>(null);
  protected readonly error = signal('');
  /** 0 is the cover; slide k shows the deck's slide k - 1. */
  protected readonly slide = signal(0);
  protected readonly blank = signal(false);
  /** The answer of a show-on-click slide is on the board. */
  protected readonly revealed = signal(false);
  /** The slide on the board shows its answer after a click. */
  protected readonly clickSlide = computed(() => {
    const s = this.deck()?.slides[this.slide() - 1];
    return !!s && s.show === 'click' && !!s.answer?.trim();
  });
  protected readonly canReveal = computed(() => this.clickSlide() && !this.revealed());
  protected readonly tool = signal<Tool>('pen');
  protected readonly color = signal(DARK_INK[0]);
  protected readonly inkCount = signal(0);
  protected readonly remoteOpen = signal(false);
  protected readonly qr = signal('');
  protected readonly remoteUrl = `${location.origin}/remote/${this.id}`;

  protected readonly total = computed(() => (this.deck()?.slides.length ?? 0) + 1);
  protected readonly isLight = computed(() => templateOf(this.deck()?.theme).light);
  protected readonly colors = computed(() => (this.isLight() ? LIGHT_INK : DARK_INK));
  protected readonly academyName = computed(() => this.auth.tenant()?.name ?? '');
  protected readonly logoUrl = computed(() => this.auth.tenant()?.logoUrl ?? null);

  private readonly link = new LiveLink(this.id, 'board', s => this.onLive(s));
  protected readonly remotes = computed(() => this.link.state()?.remotes ?? 0);

  private readonly ink = new Map<number, Stroke[]>();
  private drawing: Stroke | null = null;
  private penSeen = false;
  private lastLocalMove = 0;
  private followTimer: ReturnType<typeof setTimeout> | undefined;
  private clearSeen: number | null = null;
  private frameRequest = 0;
  /** The furthest slide (1 = cover) the lecture has been told about; nothing is sent when not clocked in. */
  private reported = 0;
  private notInLecture = false;
  private shownTimer: ReturnType<typeof setTimeout> | undefined;

  private reportShown(): void {
    const slide = Math.max(this.reported, this.slide() + 1);
    if (slide <= this.reported) return;
    this.api.post<{ linked: boolean }>(`teaching/decks/${this.id}/shown`, { slide, total: this.total() }).subscribe({
      next: r => { if (r.linked) this.reported = slide; else this.notInLecture = true; },
      error: () => { this.notInLecture = true; },
    });
  }

  constructor() {
    keepScreenAwake();
    const opened = (d: TeachingDeck) => {
      this.deck.set(d);
      this.color.set((templateOf(d.theme).light ? LIGHT_INK : DARK_INK)[0]);
      const state = this.link.state();
      if (state) this.slide.set(Math.min(state.slide, d.slides.length));
    };
    if (this.sessionId) {
      // Continuing a class: its slides as they were, and what was already written on them.
      this.api.get<TeachingClass>(`teaching/decks/${this.id}/sessions/${this.sessionId}`).subscribe({
        next: c => {
          for (const [slide, strokes] of Object.entries(c.ink ?? {})) this.ink.set(Number(slide), strokes);
          opened({ ...c.deck, id: this.id } as TeachingDeck);
          this.scheduleRedraw();
        },
        error: e => this.error.set(errorMessage(e)),
      });
    } else {
      this.api.get<TeachingDeck>(`teaching/decks/${this.id}`).subscribe({ next: opened, error: e => this.error.set(errorMessage(e)) });
    }
    // Closing the tab or the window: send what is not saved yet. keepalive lets the request finish after the page goes.
    const leaving = () => this.sendNow();
    window.addEventListener('pagehide', leaving);
    inject(DestroyRef).onDestroy(() => window.removeEventListener('pagehide', leaving));

    // While the teacher is clocked in, the lecture keeps how far into the deck the class got.
    effect(() => {
      const shown = this.slide() + 1;
      if (!this.deck() || shown <= this.reported || this.notInLecture) return;
      clearTimeout(this.shownTimer);
      this.shownTimer = setTimeout(() => this.reportShown(), 1500);
    });
    inject(DestroyRef).onDestroy(() => clearTimeout(this.shownTimer));

    // Redraw the ink whenever the slide changes or the slide is resized (window, full screen).
    effect(() => {
      this.slide();
      this.deck();
      this.scheduleRedraw();
    });
    let observer: ResizeObserver | undefined;
    effect(onCleanup => {
      const frame = this.frame()?.nativeElement;
      if (!frame || typeof ResizeObserver === 'undefined') return;
      observer = new ResizeObserver(() => this.scheduleRedraw());
      observer.observe(frame);
      onCleanup(() => observer?.disconnect());
    });
    afterNextRender(() => this.scheduleRedraw());
  }

  // ---- slides ----

  protected go(n: number): void {
    const next = Math.max(0, Math.min(this.total() - 1, n));
    if (next === this.slide() && !this.blank()) return;
    this.slide.set(next);
    this.blank.set(false);
    this.revealed.set(false);
    this.lastLocalMove = Date.now();
    this.link.send('goto', { slide: next });
  }

  /** Next: on a show-on-click slide the first press shows the answer, the next one moves on. */
  protected forward(): void {
    if (this.canReveal()) this.setReveal(true);
    else this.go(this.slide() + 1);
  }

  /** Back: hides a revealed answer first. */
  protected back(): void {
    if (this.revealed()) this.setReveal(false);
    else this.go(this.slide() - 1);
  }

  protected toggleReveal(): void {
    if (this.clickSlide()) this.setReveal(!this.revealed());
  }

  private setReveal(on: boolean): void {
    this.revealed.set(on);
    this.blank.set(false);
    this.lastLocalMove = Date.now();
    this.link.send('reveal', { blank: on });
  }

  /**
   * A state from the server (moved from the phone, or the echo of the board's own move). Right after a move on the
   * board, echoes of earlier moves are ignored for a moment, so quick key presses do not make the slide jump back.
   */
  private onLive(s: LiveState): void {
    if (this.clearSeen !== null && s.clearCount > this.clearSeen) this.clearInk(false);
    this.clearSeen = s.clearCount;
    this.blank.set(s.blank);
    clearTimeout(this.followTimer);
    const wait = 700 - (Date.now() - this.lastLocalMove);
    if (wait > 0) {
      this.followTimer = setTimeout(() => this.follow(this.link.state()?.slide ?? s.slide), wait);
    } else {
      this.follow(s.slide);
    }
  }

  private follow(n: number): void {
    if (!this.deck()) return;
    this.slide.set(Math.max(0, Math.min(this.total() - 1, n)));
    this.revealed.set(this.link.state()?.revealed ?? false);
  }

  protected toggleBlank(): void {
    const next = !this.blank();
    this.blank.set(next);
    this.link.send('blank', { blank: next });
  }

  // ---- ink ----

  protected pick(tool: Tool, color?: string): void {
    this.tool.set(tool);
    if (color) this.color.set(color);
  }

  private strokes(): Stroke[] {
    let list = this.ink.get(this.slide());
    if (!list) this.ink.set(this.slide(), (list = []));
    return list;
  }

  private point(e: PointerEvent): [number, number] {
    const rect = this.canvas()!.nativeElement.getBoundingClientRect();
    return [(e.clientX - rect.left) / rect.width, (e.clientY - rect.top) / rect.height];
  }

  protected down(e: PointerEvent): void {
    if (this.tool() === 'off' || e.button > 0) return;
    if (e.pointerType === 'pen') this.penSeen = true;
    // With a stylus in use, a resting palm or finger does not draw.
    if (this.penSeen && e.pointerType === 'touch') return;
    e.preventDefault();
    (e.target as HTMLElement).setPointerCapture?.(e.pointerId);
    const tool = this.tool();
    const color = tool === 'highlighter' ? (this.isLight() ? '#ffd400' : '#fff27a') : this.color();
    this.drawing = { tool, color, size: SIZES[tool], points: this.point(e) };
    this.strokes().push(this.drawing);
    this.inkCount.set(this.strokes().length);
    this.scheduleRedraw();
  }

  protected move(e: PointerEvent): void {
    if (!this.drawing) return;
    const events = typeof e.getCoalescedEvents === 'function' ? e.getCoalescedEvents() : [e];
    for (const ev of events.length ? events : [e]) this.drawing.points.push(...this.point(ev));
    this.scheduleRedraw();
  }

  protected up(): void {
    if (!this.drawing) return;
    this.drawing = null;
    this.changed(this.slide());
  }

  protected undo(): void {
    if (!this.strokes().pop()) return;
    this.inkCount.set(this.strokes().length);
    this.scheduleRedraw();
    this.changed(this.slide());
  }

  /** Wipes the ink on the current slide; from the toolbar it is also sent, so the phone's button stays in step. */
  protected clearInk(fromBoard: boolean): void {
    const had = (this.ink.get(this.slide())?.length ?? 0) > 0;
    this.ink.set(this.slide(), []);
    this.inkCount.set(0);
    this.scheduleRedraw();
    if (fromBoard) this.link.send('clear');
    if (had) this.changed(this.slide());
  }

  // ---- saving the class ----

  private changed(slide: number): void {
    this.dirty.add(slide);
    clearTimeout(this.saveTimer);
    this.saveTimer = setTimeout(() => void this.flush(), SAVE_AFTER_MS);
  }

  private async ensureSession(): Promise<string> {
    if (this.sessionId) return this.sessionId;
    this.creating ??= firstValueFrom(this.api.post<TeachingSessionRow>(`teaching/decks/${this.id}/sessions`, {})).then(s => {
      this.sessionId = s.id;
      // A reload now continues this class instead of starting another.
      void this.router.navigate([], { relativeTo: this.route, queryParams: { session: s.id }, replaceUrl: true });
      return s.id;
    }).finally(() => (this.creating = null));
    return this.creating;
  }

  /** Saves every changed slide, one request per slide. Runs one at a time; a failure is retried a little later. */
  private async flush(): Promise<void> {
    clearTimeout(this.saveTimer);
    while (this.saving) await this.saving;
    if (!this.dirty.size) return;
    this.saveState.set('saving');
    this.saving = (async () => {
      try {
        const session = await this.ensureSession();
        for (const slide of [...this.dirty]) {
          this.dirty.delete(slide);
          try {
            await firstValueFrom(this.api.put(`teaching/decks/${this.id}/sessions/${session}/ink/${slide}`,
              { strokes: compactStrokes(this.ink.get(slide) ?? []) }));
          } catch (e) {
            this.dirty.add(slide);
            throw e;
          }
        }
        this.saveState.set(this.dirty.size ? 'saving' : 'saved');
      } catch {
        this.saveState.set('error');
        this.saveTimer = setTimeout(() => void this.flush(), 5000);
      } finally {
        this.saving = null;
      }
    })();
    await this.saving;
    if (this.dirty.size && this.saveState() !== 'error') await this.flush();
  }

  /** The page is going away: hand the unsaved slides to the browser to deliver. Only once the class exists. */
  private sendNow(): void {
    if (!this.sessionId || !this.dirty.size) return;
    const token = decodeURIComponent(document.cookie.split('; ').find(c => c.startsWith('XSRF-TOKEN='))?.slice(11) ?? '');
    for (const slide of this.dirty) {
      void fetch(`/api/teaching/decks/${this.id}/sessions/${this.sessionId}/ink/${slide}`, {
        method: 'PUT', keepalive: true, credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json', 'X-XSRF-TOKEN': token },
        body: JSON.stringify({ strokes: compactStrokes(this.ink.get(slide) ?? []) }),
      }).catch(() => undefined);
    }
    this.dirty.clear();
  }

  private scheduleRedraw(): void {
    if (this.frameRequest || typeof requestAnimationFrame === 'undefined') return;
    this.frameRequest = requestAnimationFrame(() => {
      this.frameRequest = 0;
      this.redraw();
    });
  }

  private redraw(): void {
    const canvas = this.canvas()?.nativeElement;
    if (!canvas) return;
    const strokes = this.ink.get(this.slide()) ?? [];
    this.inkCount.set(strokes.length);
    drawInk(canvas, strokes);
  }

  // ---- screen ----

  protected async openRemote(): Promise<void> {
    this.remoteOpen.set(true);
    if (!this.qr()) this.qr.set(await QRCode.toDataURL(this.remoteUrl, { width: 480, margin: 1, errorCorrectionLevel: 'M' }));
  }

  protected fullscreen(): void {
    if (document.fullscreenElement) void document.exitFullscreen();
    else void document.documentElement.requestFullscreen?.().catch(() => undefined);
  }

  protected async exit(): Promise<void> {
    if (document.fullscreenElement) void document.exitFullscreen().catch(() => undefined);
    this.link.close();
    // Save the last of the writing before leaving; if the network is down it is retried once by the browser.
    await this.flush().catch(() => undefined);
    this.sendNow();
    void this.router.navigate([this.auth.isFaculty() ? '/teacher/teaching' : '/app/teaching'], { queryParams: this.deck() ? { deck: this.id } : {} });
  }

  protected onKey(e: KeyboardEvent): void {
    if (!this.deck() || e.altKey) return;
    if (e.ctrlKey || e.metaKey) {
      if (e.key.toLowerCase() === 'z') { e.preventDefault(); this.undo(); }
      return;
    }
    if (this.remoteOpen()) {
      if (e.key === 'Escape') this.remoteOpen.set(false);
      return;
    }
    const actions: Record<string, () => void> = {
      ArrowRight: () => this.forward(), ArrowDown: () => this.forward(), PageDown: () => this.forward(),
      ' ': () => this.forward(), Enter: () => this.forward(),
      ArrowLeft: () => this.back(), ArrowUp: () => this.back(), PageUp: () => this.back(),
      Backspace: () => this.back(), a: () => this.toggleReveal(),
      Home: () => this.go(0), End: () => this.go(this.total() - 1),
      b: () => this.toggleBlank(), '.': () => this.toggleBlank(),
      p: () => this.pick('pen'), h: () => this.pick('highlighter'), e: () => this.pick('eraser'),
      c: () => this.clearInk(true), f: () => this.fullscreen(),
    };
    const action = actions[e.key.length === 1 ? e.key.toLowerCase() : e.key];
    if (!action) return;
    e.preventDefault();
    action();
  }
}
