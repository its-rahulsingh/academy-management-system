import { HttpContext, HttpContextToken, HttpInterceptorFn } from '@angular/common/http';
import { Component, Injectable, computed, effect, inject, signal } from '@angular/core';
import { NavigationCancel, NavigationEnd, NavigationError, NavigationStart, Router } from '@angular/router';
import { finalize } from 'rxjs';

/** Marks a request the user did not ask for (a background refresh), so it does not show the progress bar. */
export const QUIET = new HttpContextToken<boolean>(() => false);
export const quiet = () => new HttpContext().set(QUIET, true);

/** Waits this long before showing the bar, so quick answers cause no flicker. */
const SHOW_AFTER_MS = 300;
/** After this long the bar is joined by a short "taking longer than usual" note. */
const SLOW_AFTER_MS = 8000;
/** A request that starts this soon after a button is pressed belongs to that button. */
const CLICK_WINDOW_MS = 150;

/**
 * Counts requests and page changes in flight, so one bar at the top shows that something is happening. The button
 * that started a request also shows a small spinner and ignores more presses until the request ends, on every
 * screen, without each screen having to track it.
 */
@Injectable({ providedIn: 'root' })
export class Loading {
  private readonly requests = signal(0);
  private readonly navigating = signal(false);
  readonly busy = computed(() => this.requests() > 0 || this.navigating());
  /** The bar: busy for longer than a moment. */
  readonly visible = signal(false);
  /** Busy for long enough to say so. */
  readonly slow = signal(false);
  private showTimer?: ReturnType<typeof setTimeout>;
  private slowTimer?: ReturnType<typeof setTimeout>;
  private pressed: { button: HTMLElement; at: number } | null = null;
  private readonly working = new WeakMap<HTMLElement, number>();

  constructor() {
    effect(() => {
      clearTimeout(this.showTimer);
      clearTimeout(this.slowTimer);
      if (this.busy()) {
        this.showTimer = setTimeout(() => this.visible.set(true), SHOW_AFTER_MS);
        this.slowTimer = setTimeout(() => this.slow.set(true), SLOW_AFTER_MS);
      } else {
        this.visible.set(false);
        this.slow.set(false);
      }
    });
    const router = inject(Router);
    router.events.subscribe(event => {
      if (event instanceof NavigationStart) this.navigating.set(true);
      else if (event instanceof NavigationEnd || event instanceof NavigationCancel || event instanceof NavigationError) this.navigating.set(false);
    });
    if (typeof document !== 'undefined') {
      document.addEventListener('click', event => {
        const button = (event.target as Element | null)?.closest?.('button, a.btn');
        if (button instanceof HTMLElement) this.pressed = { button, at: performance.now() };
      }, true);
      document.addEventListener('submit', event => {
        const button = (event as SubmitEvent).submitter;
        if (button instanceof HTMLElement) this.pressed = { button, at: performance.now() };
      }, true);
    }
  }

  /** A request began. Returns what to call when it ends. */
  started(): () => void {
    this.requests.update(n => n + 1);
    const button = this.pressed && performance.now() - this.pressed.at < CLICK_WINDOW_MS ? this.pressed.button : null;
    if (button) this.mark(button, 1);
    let done = false;
    return () => {
      if (done) return;
      done = true;
      this.requests.update(n => Math.max(0, n - 1));
      if (button) this.mark(button, -1);
    };
  }

  private mark(button: HTMLElement, change: number): void {
    const count = Math.max(0, (this.working.get(button) ?? 0) + change);
    this.working.set(button, count);
    button.classList.toggle('is-busy', count > 0);
    if (count > 0) button.setAttribute('aria-busy', 'true');
    else button.removeAttribute('aria-busy');
  }
}

/** Every request the user is waiting for counts towards the progress bar. */
export const loadingInterceptor: HttpInterceptorFn = (request, next) => {
  if (request.context.get(QUIET)) return next(request);
  const done = inject(Loading).started();
  return next(request).pipe(finalize(done));
};

/** The thin bar at the top of every screen, and the note when something takes long. */
@Component({
  selector: 'app-progress',
  template: `
    @if (loading.visible()) {
      <div class="top-progress" role="progressbar" aria-label="Loading" aria-busy="true"><span></span></div>
    }
    @if (loading.slow()) {
      <div class="slow-note" role="status">
        <span class="spinner small" aria-hidden="true"></span>
        Taking longer than usual…
      </div>
    }
  `,
})
export class ProgressComponent {
  protected readonly loading = inject(Loading);
}
