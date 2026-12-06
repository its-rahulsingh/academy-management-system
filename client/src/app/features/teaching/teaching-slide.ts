import { Component, computed, input } from '@angular/core';
import { SlideDeck, answerShown, pointsOf, slideLabel } from './teaching-model';

/**
 * One slide drawn the way it looks in the PowerPoint: the academy's logo and name, the subject label and number,
 * the question, options and a work area. Used by the editor's preview, the live presentation and the student portal.
 * Index -1 is the cover. Sizes are in container units, so the slide scales with whatever width it is given.
 */
@Component({
  selector: 'app-teaching-slide',
  styleUrl: './teaching-slide.css',
  template: `
    <div class="ts-slide" [class.light]="deck().theme === 'Light'" [class.flat]="flat()" [style.--accent]="deck().accent">
      @if (index() < 0) {
        <div class="ts-cover">
          @if (logoUrl()) { <img [src]="logoUrl()" alt="" /> }
          <span class="ts-cover-academy">{{ academyName() }}</span>
          <strong>{{ deck().title }}</strong>
          <span class="ts-cover-sub">{{ coverLine() }}</span>
          <span class="ts-cover-powered">Powered by Ojas</span>
        </div>
      } @else if (slide(); as s) {
        <div class="ts-slide-head">
          <span class="ts-brand">
            @if (logoUrl()) { <img [src]="logoUrl()" alt="" /> }
            {{ academyName() }}
          </span>
          @if (s.type !== 'title') { <span class="ts-label">{{ label() }}</span> }
        </div>
        @if (s.type === 'title') {
          <div class="ts-slide-title">{{ s.question }}<small>{{ deck().subject }}</small></div>
        } @else {
          @if (s.type === 'points') {
            <div class="ts-slide-body">
              <ul class="ts-slide-points">
                @for (p of points(); track $index) { <li><i></i><span>{{ p }}</span></li> }
              </ul>
              @if (s.image) { <img class="ts-slide-img" [src]="s.image" alt="" /> }
            </div>
          } @else {
            @if (s.type !== 'blank') { <div class="ts-slide-q" [class.big]="s.space === 'small' && !s.image">{{ s.question }}</div> }
            @if (s.options?.length) {
              <div class="ts-slide-options">
                @for (o of s.options!; track $index; let k = $index) { <span>({{ letter(k) }}) {{ o }}</span> }
              </div>
            }
            @if (s.image) {
              <div class="ts-slide-body" [class.wide-img]="!showAnswer()">
                <img class="ts-slide-img" [src]="s.image" alt="" />
                @if (showAnswer()) {
                  <div class="ts-slide-answer">@for (l of answerLines(); track $index) { <p [class.pt]="l.point">{{ l.text }}</p> }</div>
                } @else {
                  <div class="ts-slide-work"><span>{{ workLabel() }}</span></div>
                }
              </div>
            } @else if (showAnswer()) {
              <div class="ts-slide-answer">@for (l of answerLines(); track $index) { <p [class.pt]="l.point">{{ l.text }}</p> }</div>
            } @else {
              <div class="ts-slide-work"><span>{{ workLabel() }}</span></div>
            }
          }
        }
        <div class="ts-slide-foot"><span>{{ footer() }}</span><span class="ts-powered">Powered by Ojas</span><span>{{ index() + 2 }}</span></div>
      }
    </div>
  `,
})
export class TeachingSlideComponent {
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
  protected readonly coverLine = computed(() => [this.deck().subject, this.deck().className].filter(Boolean).join('  ·  '));
  protected readonly footer = computed(() => [this.academyName(), this.deck().subject, this.deck().title].filter(Boolean).join(' · '));
  protected readonly label = computed(() => slideLabel(this.deck(), this.index()));
  protected readonly points = computed(() => pointsOf(this.slide()?.question ?? ''));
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
