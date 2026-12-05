import { Component, computed, inject, input } from '@angular/core';
import { Loading } from '../core/loading';

export type SkeletonKind = 'rows' | 'cards' | 'page' | 'panel' | 'lines' | 'form';

/**
 * Grey placeholder shapes shown while a screen's data is on its way, so the page keeps its layout instead of
 * looking empty or frozen. `rows`: table rows; `cards`: the row of four stat cards; `page`: cards above a table;
 * `panel`: a titled box; `lines`: a few lines of text; `form`: labels and fields.
 */
@Component({
  selector: 'app-skeleton',
  host: { role: 'status', 'aria-label': 'Loading', 'aria-busy': 'true', class: 'skeleton' },
  template: `
    @switch (kind()) {
      @case ('cards') {
        <div class="stats four">
          @for (i of four; track i) {
            <div class="stat white sk-card"><span class="sk w40 sm"></span><span class="sk w70 lg"></span><span class="sk w50 sm"></span></div>
          }
        </div>
      }
      @case ('page') {
        <div class="stats four">
          @for (i of four; track i) {
            <div class="stat white sk-card"><span class="sk w40 sm"></span><span class="sk w70 lg"></span><span class="sk w50 sm"></span></div>
          }
        </div>
        <div class="surface sk-panel">
          <span class="sk w25 md"></span>
          @for (i of list(); track i) { <div class="sk-row"><span class="sk sk-dot"></span><span class="sk w35"></span><span class="sk w20"></span><span class="sk w15"></span></div> }
        </div>
      }
      @case ('panel') {
        <div class="surface sk-panel">
          <span class="sk w30 md"></span>
          @for (i of list(); track i) { <span class="sk" [class]="width(i)"></span> }
        </div>
      }
      @case ('lines') {
        @for (i of list(); track i) { <span class="sk" [class]="width(i)"></span> }
      }
      @case ('form') {
        @for (i of list(); track i) { <div class="sk-field"><span class="sk w20 sm"></span><span class="sk sk-input"></span></div> }
      }
      @default {
        @for (i of list(); track i) { <div class="sk-row"><span class="sk sk-dot"></span><span class="sk w35"></span><span class="sk w20"></span><span class="sk w15"></span></div> }
      }
    }
  `,
})
export class SkeletonComponent {
  readonly kind = input<SkeletonKind>('rows');
  /** How many rows, lines or fields. */
  readonly count = input(5);
  protected readonly four = [0, 1, 2, 3];
  protected readonly list = computed(() => Array.from({ length: this.count() }, (_, i) => i));
  protected width(i: number): string {
    return ['w90', 'w75', 'w85', 'w60'][i % 4];
  }
}

/**
 * The "nothing here" message of a list, which shows placeholder rows instead while the list is still loading.
 * Give `loading` when the screen tracks it; otherwise any request in flight counts, so "No students found"
 * does not flash before the students arrive.
 */
@Component({
  selector: 'app-empty',
  imports: [SkeletonComponent],
  template: `
    @if (waiting()) {
      <app-skeleton kind="rows" [count]="rows()" />
    } @else {
      <ng-content />
    }
  `,
})
export class EmptyComponent {
  readonly loading = input<boolean | undefined>(undefined);
  readonly rows = input(3);
  private readonly global = inject(Loading);
  protected readonly waiting = computed(() => this.loading() ?? this.global.busy());
}
