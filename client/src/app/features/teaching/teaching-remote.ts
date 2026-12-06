import { Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, errorMessage } from '../../core/api';
import { AuthService } from '../../core/auth.service';
import { LiveLink, keepScreenAwake } from './teaching-live';
import { TeachingDeck, questionNumber } from './teaching-model';

/**
 * The teacher's phone while presenting: the slide on the board with its private answer, what comes next, and big
 * buttons to move the slides, blank the board or wipe the ink. Opened from the QR code on the board, signed in
 * as the same teacher. Swiping left or right also moves the slides.
 */
@Component({
  selector: 'app-teaching-remote',
  imports: [RouterLink],
  styleUrl: './teaching-remote.css',
  template: `
    @if (error()) {
      <div class="tr-error" role="alert"><p>{{ error() }}</p><a [routerLink]="home()">Back</a></div>
    }
    @if (deck(); as d) {
      <header class="tr-top">
        <div>
          <strong>{{ d.title }}</strong>
          <small>Slide {{ slide() + 1 }} of {{ total() }}</small>
        </div>
        <span class="tr-pill" [class.on]="boards() > 0">{{ boards() > 0 ? '● Board connected' : link.connected() ? '○ Open the board' : '○ Connecting…' }}</span>
      </header>

      <main class="tr-main" (touchstart)="touchStart($event)" (touchend)="touchEnd($event)">
        <section class="tr-card" [style.--accent]="d.accent">
          <span class="tr-label">{{ label() }}</span>
          @if (slide() === 0) {
            <p class="tr-q">Cover: {{ d.title }}</p>
          } @else if (current(); as s) {
            <p class="tr-q">{{ s.question || (s.type === 'blank' ? 'Blank board' : '(empty)') }}</p>
            @if (s.options?.length) {
              <ol class="tr-options" type="a">@for (o of s.options!; track $index) { <li>{{ o }}</li> }</ol>
            }
          }
        </section>

        @if (slide() > 0 && current()?.type !== 'title' && current()?.type !== 'blank') {
          <section class="tr-answer">
            <h2>Answer <small>{{ answerWhere() }}</small></h2>
            <p>{{ current()?.answer || 'No answer saved for this slide.' }}</p>
          </section>
        }

        @if (nextSlide(); as n) {
          <section class="tr-next"><small>NEXT</small><p>{{ n }}</p></section>
        }
      </main>

      <footer class="tr-controls">
        <div class="tr-small">
          <button type="button" [class.active]="blank()" (click)="link.send('blank', { blank: !blank() })">{{ blank() ? 'Show board' : 'Blank board' }}</button>
          <button type="button" (click)="link.send('clear')">Wipe ink</button>
        </div>
        <div class="tr-big">
          <button type="button" (click)="prev()" [disabled]="slide() === 0 && !revealed()" [attr.aria-label]="revealed() ? 'Hide the answer' : 'Previous slide'">
            {{ revealed() ? '◀ Hide answer' : '◀ Back' }}
          </button>
          <button type="button" class="next" (click)="next()" [disabled]="slide() >= total() - 1 && !canReveal()" [attr.aria-label]="canReveal() ? 'Show the answer' : 'Next slide'">
            {{ canReveal() ? 'Show answer ▶' : 'Next ▶' }}
          </button>
        </div>
      </footer>
    } @else if (!error()) {
      <div class="tr-error"><p>Connecting to the presentation…</p></div>
    }
  `,
})
export class TeachingRemoteComponent {
  private readonly api = inject(Api);
  private readonly auth = inject(AuthService);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';

  protected readonly deck = signal<TeachingDeck | null>(null);
  protected readonly error = signal('');
  protected readonly link = new LiveLink(this.id, 'remote');

  protected readonly total = computed(() => (this.deck()?.slides.length ?? 0) + 1);
  protected readonly slide = computed(() => Math.min(this.link.state()?.slide ?? 0, this.total() - 1));
  protected readonly blank = computed(() => this.link.state()?.blank ?? false);
  protected readonly boards = computed(() => this.link.state()?.boards ?? 0);
  protected readonly current = computed(() => this.deck()?.slides[this.slide() - 1] ?? null);
  protected readonly revealed = computed(() => this.link.state()?.revealed ?? false);
  /** The slide shows its answer after a click, and it has not been shown yet. */
  protected readonly canReveal = computed(() => {
    const s = this.current();
    return !!s && s.show === 'click' && !!s.answer?.trim() && !this.revealed();
  });
  protected readonly answerWhere = computed(() => {
    const s = this.current();
    if (!s?.answer?.trim()) return 'only you see this';
    if (s.show === 'always') return 'on the slide';
    if (s.show === 'click') return this.revealed() ? 'on the board now' : 'Next shows it on the board';
    return 'only you see this';
  });
  protected readonly home = computed(() => (this.auth.isFaculty() ? '/teacher/teaching' : '/app/teaching'));

  protected readonly label = computed(() => {
    const d = this.deck();
    const s = this.current();
    if (!d || this.slide() === 0 || !s) return 'COVER';
    if (s.type === 'title') return 'SECTION';
    if (s.type === 'blank') return 'BOARD';
    if (s.type === 'points') return 'KEY POINTS';
    return `${d.pattern} ${String(questionNumber(d.slides, this.slide() - 1)).padStart(2, '0')}`;
  });

  protected readonly nextSlide = computed(() => {
    const s = this.deck()?.slides[this.slide()];
    if (!s) return '';
    return s.type === 'blank' ? 'Blank board' : s.question.length > 140 ? s.question.slice(0, 140) + '…' : s.question;
  });

  private touchX = 0;

  constructor() {
    keepScreenAwake();
    this.api.get<TeachingDeck>(`teaching/decks/${this.id}`).subscribe({ next: d => this.deck.set(d), error: e => this.error.set(errorMessage(e)) });
  }

  protected next(): void {
    this.vibrate();
    this.link.send('next');
  }

  protected prev(): void {
    this.vibrate();
    this.link.send('prev');
  }

  protected touchStart(e: TouchEvent): void {
    this.touchX = e.changedTouches[0]?.clientX ?? 0;
  }

  protected touchEnd(e: TouchEvent): void {
    const dx = (e.changedTouches[0]?.clientX ?? 0) - this.touchX;
    if (Math.abs(dx) < 70) return;
    if (dx < 0) this.next();
    else this.prev();
  }

  private vibrate(): void {
    navigator.vibrate?.(12);
  }
}
