import { Component, computed, inject, input } from '@angular/core';
import { AuthService } from '../../core/auth.service';
import { SlideDeck, academyLine, answerShown, pointsSlide, slideLabel, templateOf, textOnAccent, textParts } from './teaching-model';

/** Slide text with "F_y"-style subscripts drawn as real subscripts. */
@Component({
  selector: 'app-slide-text',
  template: `@for (p of parts(); track $index) {@if (p.sub) {<sub>{{ p.text }}</sub>} @else {{{ p.text }}}}`,
})
export class SlideTextComponent {
  readonly text = input('');
  protected readonly parts = computed(() => textParts(this.text()));
}

/**
 * One slide drawn the way it looks in the PowerPoint: a top line with the slide's label, the chapter and the
 * academy's logo, a divider, the content, and a footer with the academy's name, address and phone. Used by the
 * editor's preview, the live presentation, the student portal and the PDF. Index -1 is the cover. Sizes are in
 * container units, so the slide scales with whatever width it is given; colours come from the deck's template.
 */
@Component({
  selector: 'app-teaching-slide',
  imports: [SlideTextComponent],
  styleUrl: './teaching-slide.css',
  template: `
    <div class="ts-slide" [class.light]="template().light" [class.flat]="flat()" [style]="colors()">
      @if (index() < 0) {
        <div class="ts-cover">
          @if (logoUrl()) { <img [src]="logoUrl()" alt="" /> }
          <span class="ts-cover-academy">{{ academyName() }}</span>
          <strong>{{ deck().title }}</strong>
          <span class="ts-cover-sub">{{ coverLine() }}</span>
          @if (contactLine()) { <span class="ts-cover-contact">{{ contactLine() }}</span> }
        </div>
      } @else if (slide(); as s) {
        <div class="ts-slide-head">
          @if (s.type !== 'title') { <span class="ts-label">{{ label() }}</span> }
          <span class="ts-topic">{{ deck().title }}</span>
          @if (logoUrl()) { <img class="ts-logo" [src]="logoUrl()" alt="" /> }
        </div>
        @if (s.type === 'title') {
          <div class="ts-slide-title"><app-slide-text [text]="s.question" /><small>{{ deck().subject }}</small></div>
        } @else {
          @if (s.type === 'points') {
            @if (pointsView().heading) { <div class="ts-slide-q ts-points-heading"><app-slide-text [text]="pointsView().heading" /></div> }
            <div class="ts-slide-body">
              <ul class="ts-slide-points">
                @for (p of pointsView().points; track $index) { <li><i></i><span><app-slide-text [text]="p" /></span></li> }
              </ul>
              @if (s.image) { <img class="ts-slide-img" [src]="s.image" alt="" /> }
            </div>
          } @else {
            @if (s.type !== 'blank') { <div class="ts-slide-q" [class.big]="s.space === 'small' && !s.image"><app-slide-text [text]="s.question" /></div> }
            @if (s.options?.length) {
              <div class="ts-slide-options">
                @for (o of s.options!; track $index; let k = $index) { <span>({{ letter(k) }}) <app-slide-text [text]="o" /></span> }
              </div>
            }
            @if (s.image) {
              <div class="ts-slide-body" [class.wide-img]="!showAnswer()">
                <img class="ts-slide-img" [src]="s.image" alt="" />
                @if (showAnswer()) {
                  <div class="ts-slide-answer">@for (l of answerLines(); track $index) { <p [class.pt]="l.point"><app-slide-text [text]="l.text" /></p> }</div>
                } @else {
                  <div class="ts-slide-work"><span>{{ workLabel() }}</span></div>
                }
              </div>
            } @else if (showAnswer()) {
              <div class="ts-slide-answer">@for (l of answerLines(); track $index) { <p [class.pt]="l.point"><app-slide-text [text]="l.text" /></p> }</div>
            } @else {
              <div class="ts-slide-work"><span>{{ workLabel() }}</span></div>
            }
          }
        }
        <div class="ts-slide-foot"><span>{{ footer() }}</span><span>{{ index() + 2 }}</span></div>
      }
    </div>
  `,
})
export class TeachingSlideComponent {
  private readonly auth = inject(AuthService);

  readonly deck = input.required<SlideDeck>();
  /** Which slide; -1 is the cover. */
  readonly index = input(0);
  readonly academyName = input('');
  readonly logoUrl = input<string | null>(null);
  /** No rounded corners or label on the work area: for the full-screen presentation. */
  readonly flat = input(false);
  /** A show-on-click slide's answer has been revealed (presenting), or should be drawn revealed (editor, notes). */
  readonly revealed = input(false);

  protected readonly slide = computed(() => this.deck().slides[this.index()] ?? null);
  protected readonly template = computed(() => templateOf(this.deck().theme));
  protected readonly colors = computed(() => {
    const t = this.template();
    const accent = this.deck().accent || t.accent;
    return {
      '--bg': t.bg, '--fg': t.fg, '--dim': t.dim, '--line': t.line, '--card': t.card,
      '--accent': accent, '--on-accent': textOnAccent(accent),
    };
  });
  protected readonly coverLine = computed(() => [this.deck().subject, this.deck().className].filter(Boolean).join('  ·  '));
  /** The academy's address and phone, from its branding. */
  protected readonly contactLine = computed(() => {
    const t = this.auth.tenant();
    return academyLine({ name: '', address: t?.address, phone: t?.phone });
  });
  protected readonly footer = computed(() => {
    const t = this.auth.tenant();
    return academyLine({ name: this.academyName(), address: t?.address, phone: t?.phone });
  });
  protected readonly label = computed(() => slideLabel(this.deck(), this.index()));
  protected readonly pointsView = computed(() => pointsSlide(this.slide() ?? { question: '', answer: '' }));
  protected readonly showAnswer = computed(() => { const s = this.slide(); return !!s && answerShown(s, this.revealed()); });
  /** The answer's lines; "• " and numbered lines are drawn as points. */
  protected readonly answerLines = computed(() =>
    (this.slide()?.answer ?? '').split('\n').map(l => l.trim()).filter(Boolean)
      .map(l => ({ point: /^[-•*▪●]\s*/.test(l), text: l.replace(/^(?:[-•*▪●])\s*/, '') })));
  protected readonly workLabel = computed(() => (this.flat() ? '' : 'Work area'));

  protected letter(k: number): string {
    return String.fromCharCode(97 + k);
  }
}
