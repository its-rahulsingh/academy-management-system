import { Injectable, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { Api, Notify } from './api';
import { AuthService } from './auth.service';
import { enablePush, isNativeApp } from './native-app';

export interface AppNotification {
  id: string;
  kind: string;
  title: string;
  body: string;
  link: string | null;
  studentId: string | null;
  createdAtUtc: string;
  read: boolean;
}

/**
 * The signed-in login's notifications (the bell). Checks for new ones every minute while the page is in view, and at
 * once when the phone app receives a push. Opening one marks it read and goes to its page.
 */
@Injectable({ providedIn: 'root' })
export class NotificationCenter {
  private readonly api = inject(Api);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly toast = inject(Notify);

  readonly items = signal<AppNotification[]>([]);
  readonly unread = signal(0);
  readonly loaded = signal(false);
  private users = 0;
  private timer: ReturnType<typeof setInterval> | undefined;
  private readonly onVisible = () => { if (document.visibilityState === 'visible') this.refresh(); };

  /** Called by each bell on the page; checking stops when the last one goes (on sign-out). */
  start(): void {
    if (this.users++ > 0) return;
    this.refresh();
    this.timer = setInterval(() => { if (document.visibilityState === 'visible') this.refresh(); }, 60_000);
    document.addEventListener('visibilitychange', this.onVisible);
    // In the phone app: ask to show notifications, and tell the server where to push them.
    if (isNativeApp()) void enablePush({
      registered: (token, platform) => this.api.put('push/devices', { token, platform }).subscribe({ error: () => undefined }),
      received: title => { this.refresh(); if (title) this.toast.success(title); },
      opened: (link, studentId) => { this.refresh(); this.go(link, studentId); },
    });
  }

  stop(): void {
    if (--this.users > 0) return;
    clearInterval(this.timer);
    document.removeEventListener('visibilitychange', this.onVisible);
    this.items.set([]);
    this.unread.set(0);
    this.loaded.set(false);
  }

  refresh(): void {
    if (!this.auth.tenant()) return;
    this.api.get<{ unread: number; items: AppNotification[] }>('notifications', {}, true).subscribe({
      next: r => { this.items.set(r.items); this.unread.set(r.unread); this.loaded.set(true); },
      error: () => this.loaded.set(true),
    });
  }

  open(n: AppNotification): void {
    if (!n.read) {
      this.api.post(`notifications/${n.id}/read`).subscribe({ error: () => undefined });
      this.items.update(list => list.map(x => (x.id === n.id ? { ...x, read: true } : x)));
      this.unread.update(count => Math.max(0, count - 1));
    }
    this.go(n.link, n.studentId);
  }

  /** Opens a notification's page. */
  go(link: string | null | undefined, _studentId?: string | null): void {
    if (link) void this.router.navigateByUrl(link);
  }

  markAll(): void {
    this.api.post('notifications/read-all').subscribe({ error: () => undefined });
    this.items.update(list => list.map(x => ({ ...x, read: true })));
    this.unread.set(0);
  }
}
