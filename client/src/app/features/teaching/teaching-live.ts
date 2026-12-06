import { DestroyRef, inject, signal } from '@angular/core';
import { Api } from '../../core/api';
import { LiveState } from './teaching-model';

/**
 * The link between a live presentation's board and the teacher's phone. Both listen to the same server-sent event
 * stream and send commands; the server keeps the slide number, so either side can move the presentation on.
 * The browser reconnects the stream by itself after a network blip.
 */
export class LiveLink {
  private readonly api = inject(Api);
  private source: EventSource | null = null;

  /** The latest state from the server; null until the first message. */
  readonly state = signal<LiveState | null>(null);
  readonly connected = signal(false);

  constructor(private readonly deckId: string, role: 'board' | 'remote', onState?: (s: LiveState) => void) {
    if (typeof EventSource === 'undefined') return;
    const source = new EventSource(`/api/teaching/decks/${deckId}/live?role=${role}`, { withCredentials: true });
    this.source = source;
    source.onopen = () => this.connected.set(true);
    source.onerror = () => this.connected.set(false);
    source.onmessage = event => {
      try {
        const state = JSON.parse(event.data) as LiveState;
        this.connected.set(true);
        this.state.set(state);
        onState?.(state);
      } catch {
        // A malformed message is ignored; the next one carries the full state again.
      }
    };
    inject(DestroyRef).onDestroy(() => this.close());
  }

  /** For "reveal", <c>blank</c> carries whether the answer is shown. */
  send(action: 'goto' | 'next' | 'prev' | 'blank' | 'clear' | 'reveal', extra: { slide?: number; blank?: boolean } = {}): void {
    this.api.post<LiveState>(`teaching/decks/${this.deckId}/live`, { action, ...extra }).subscribe({
      next: state => this.state.set(state),
      // The board works on its own if the link is down; the next command or reconnect brings them back in step.
      error: () => undefined,
    });
  }

  close(): void {
    this.source?.close();
    this.source = null;
  }
}

/**
 * Keeps the screen on while presenting (where the browser allows it). The lock is dropped when the tab is hidden,
 * so it is asked for again when the tab comes back. Must be called in an injection context.
 */
export function keepScreenAwake(): void {
  type Lock = { release(): Promise<void> };
  const nav = navigator as Navigator & { wakeLock?: { request(type: 'screen'): Promise<Lock> } };
  if (!nav.wakeLock) return;
  let lock: Lock | null = null;
  const request = () => {
    if (document.visibilityState !== 'visible') return;
    nav.wakeLock!.request('screen').then(l => (lock = l), () => undefined);
  };
  request();
  document.addEventListener('visibilitychange', request);
  inject(DestroyRef).onDestroy(() => {
    document.removeEventListener('visibilitychange', request);
    void lock?.release().catch(() => undefined);
  });
}
