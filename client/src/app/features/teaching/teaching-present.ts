import { Component, ElementRef, afterNextRender, computed, effect, inject, signal, viewChild } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import QRCode from 'qrcode';
import { Api, errorMessage } from '../../core/api';
import { AuthService } from '../../core/auth.service';
import { LiveLink, keepScreenAwake } from './teaching-live';
import { LiveState, TeachingDeck } from './teaching-model';
import { TeachingSlideComponent } from './teaching-slide';

type Tool = 'pen' | 'highlighter' | 'eraser' | 'off';

/** One line of ink. Points are fractions of the slide's width and height, so ink stays in place at any size. */
interface Stroke {
  tool: Tool;
  color: string;
  /** Line width as a fraction of the slide's width. */
  size: number;
  points: number[];
}

const DARK_INK = ['#ffffff', '#f3c86b', '#ff7a7a', '#79dfb8', '#7cc4ff'];
const LIGHT_INK = ['#17243a', '#d93636', '#1e6fd9', '#1f9d63', '#e08a00'];
const SIZES: Record<Tool, number> = { pen: 0.0028, highlighter: 0.016, eraser: 0.03, off: 0 };

/**
 * Presents a deck full screen on the classroom screen or smart board, with a pen to write and solve on each slide.
 * Ink is kept per slide while presenting (going back shows it again) and is never saved. The teacher's phone can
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
          <app-teaching-slide [deck]="d" [index]="slide() - 1" [academyName]="academyName()" [logoUrl]="logoUrl()" [flat]="true" />
          <canvas #ink class="tp-ink" [class.drawing]="tool() !== 'off'" [class.erasing]="tool() === 'eraser'"
            (pointerdown)="down($event)" (pointermove)="move($event)" (pointerup)="up()" (pointercancel)="up()" (pointerleave)="up()"
            aria-label="Writing area"></canvas>
          @if (blank()) { <div class="tp-blank" [class.light]="d.theme === 'Light'"><span>Paused</span></div> }
        </div>
      </div>

      <div class="tp-bar" role="toolbar" aria-label="Presentation controls">
        <button type="button" (click)="go(slide() - 1)" [disabled]="slide() === 0" aria-label="Previous slide" title="Previous (←)">◀</button>
        <span class="tp-count">{{ slide() + 1 }} / {{ total() }}</span>
        <button type="button" (click)="go(slide() + 1)" [disabled]="slide() >= total() - 1" aria-label="Next slide" title="Next (→)">▶</button>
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
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  private readonly frame = viewChild<ElementRef<HTMLDivElement>>('frame');
  private readonly canvas = viewChild<ElementRef<HTMLCanvasElement>>('ink');

  protected readonly deck = signal<TeachingDeck | null>(null);
  protected readonly error = signal('');
  /** 0 is the cover; slide k shows the deck's slide k - 1. */
  protected readonly slide = signal(0);
  protected readonly blank = signal(false);
  protected readonly tool = signal<Tool>('pen');
  protected readonly color = signal(DARK_INK[0]);
  protected readonly inkCount = signal(0);
  protected readonly remoteOpen = signal(false);
  protected readonly qr = signal('');
  protected readonly remoteUrl = `${location.origin}/remote/${this.id}`;

  protected readonly total = computed(() => (this.deck()?.slides.length ?? 0) + 1);
  protected readonly colors = computed(() => (this.deck()?.theme === 'Light' ? LIGHT_INK : DARK_INK));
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

  constructor() {
    keepScreenAwake();
    this.api.get<TeachingDeck>(`teaching/decks/${this.id}`).subscribe({
      next: d => {
        this.deck.set(d);
        this.color.set((d.theme === 'Light' ? LIGHT_INK : DARK_INK)[0]);
        const state = this.link.state();
        if (state) this.slide.set(Math.min(state.slide, d.slides.length));
      },
      error: e => this.error.set(errorMessage(e)),
    });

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
    this.lastLocalMove = Date.now();
    this.link.send('goto', { slide: next });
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
    const color = tool === 'highlighter' ? (this.deck()?.theme === 'Light' ? '#ffd400' : '#fff27a') : this.color();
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
    this.drawing = null;
  }

  protected undo(): void {
    this.strokes().pop();
    this.inkCount.set(this.strokes().length);
    this.scheduleRedraw();
  }

  /** Wipes the ink on the current slide; from the toolbar it is also sent, so the phone's button stays in step. */
  protected clearInk(fromBoard: boolean): void {
    this.ink.set(this.slide(), []);
    this.inkCount.set(0);
    this.scheduleRedraw();
    if (fromBoard) this.link.send('clear');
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
    this.inkCount.set(this.ink.get(this.slide())?.length ?? 0);
    const w = canvas.clientWidth;
    const h = canvas.clientHeight;
    const dpr = window.devicePixelRatio || 1;
    if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
      canvas.width = Math.round(w * dpr);
      canvas.height = Math.round(h * dpr);
    }
    const ctx = canvas.getContext('2d');
    if (!ctx) return;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, h);
    for (const s of this.ink.get(this.slide()) ?? []) this.paint(ctx, s, w, h);
  }

  private paint(ctx: CanvasRenderingContext2D, s: Stroke, w: number, h: number): void {
    const p = s.points;
    if (p.length < 2) return;
    ctx.save();
    ctx.globalCompositeOperation = s.tool === 'eraser' ? 'destination-out' : 'source-over';
    ctx.globalAlpha = s.tool === 'highlighter' ? 0.35 : 1;
    ctx.strokeStyle = s.tool === 'eraser' ? '#000' : s.color;
    ctx.lineWidth = Math.max(1.5, s.size * w);
    ctx.lineCap = 'round';
    ctx.lineJoin = 'round';
    ctx.beginPath();
    ctx.moveTo(p[0] * w, p[1] * h);
    if (p.length === 2) {
      ctx.lineTo(p[0] * w + 0.1, p[1] * h + 0.1);
    } else {
      // Smooth the line through the midpoints of the sampled points.
      for (let i = 2; i < p.length - 2; i += 2) {
        const mx = ((p[i] + p[i + 2]) / 2) * w;
        const my = ((p[i + 1] + p[i + 3]) / 2) * h;
        ctx.quadraticCurveTo(p[i] * w, p[i + 1] * h, mx, my);
      }
      ctx.lineTo(p[p.length - 2] * w, p[p.length - 1] * h);
    }
    ctx.stroke();
    ctx.restore();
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

  protected exit(): void {
    if (document.fullscreenElement) void document.exitFullscreen().catch(() => undefined);
    this.link.close();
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
      ArrowRight: () => this.go(this.slide() + 1), ArrowDown: () => this.go(this.slide() + 1), PageDown: () => this.go(this.slide() + 1),
      ' ': () => this.go(this.slide() + 1), Enter: () => this.go(this.slide() + 1),
      ArrowLeft: () => this.go(this.slide() - 1), ArrowUp: () => this.go(this.slide() - 1), PageUp: () => this.go(this.slide() - 1),
      Backspace: () => this.go(this.slide() - 1),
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
