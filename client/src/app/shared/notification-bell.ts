import { Component, ElementRef, OnDestroy, inject, signal } from '@angular/core';
import { NavigationStart, Router } from '@angular/router';
import { AppNotification, NotificationCenter } from '../core/notifications';

const ICONS: Record<string, string> = {
  Fees: '₹', Payment: '₹', Marks: '☑', ReportCard: '▤', Attendance: '◷', Leave: '☂', Homework: '✎', Notice: '✉',
};

/** The bell: how many notifications are unread, and the list of them. Used in every top bar and the office side menu. */
@Component({
  selector: 'app-notification-bell',
  host: { '(document:keydown.escape)': 'open.set(false)' },
  template: `
    <button type="button" class="bell-button" (click)="toggle()" [attr.aria-expanded]="open()"
      [attr.aria-label]="center.unread() ? 'Notifications, ' + center.unread() + ' unread' : 'Notifications'" title="Notifications">
      <svg viewBox="0 0 24 24" width="19" height="19" aria-hidden="true"><path fill="currentColor"
        d="M12 22a2.5 2.5 0 0 0 2.45-2h-4.9A2.5 2.5 0 0 0 12 22Zm7-6V11a7 7 0 0 0-5.5-6.84V3.5a1.5 1.5 0 0 0-3 0v.66A7 7 0 0 0 5 11v5l-1.7 1.7A1 1 0 0 0 4 19.4h16a1 1 0 0 0 .7-1.7Z" /></svg>
      @if (center.unread()) { <span class="bell-badge">{{ center.unread() > 99 ? '99+' : center.unread() }}</span> }
    </button>
    @if (open()) {
      <div class="bell-backdrop" (click)="open.set(false)"></div>
      <div class="bell-panel" role="dialog" aria-label="Notifications" [style.top.px]="pos().top" [style.left.px]="pos().left" [style.right.px]="pos().right">
        <div class="bell-head">
          <strong>Notifications</strong>
          @if (center.unread()) { <button type="button" class="bell-link" (click)="center.markAll()">Mark all read</button> }
          <button type="button" class="bell-close" data-menu-close aria-label="Close" (click)="open.set(false)">✕</button>
        </div>
        <div class="bell-list">
          @for (n of center.items(); track n.id) {
            <button type="button" class="bell-item" [class.unread]="!n.read" (click)="pick(n)">
              <span class="bell-ico" aria-hidden="true">{{ icon(n.kind) }}</span>
              <span class="bell-text">
                <strong>{{ n.title }}</strong>
                <span>{{ n.body }}</span>
                <small>{{ ago(n.createdAtUtc) }}</small>
              </span>
            </button>
          } @empty {
            <p class="bell-empty">{{ center.loaded() ? 'Nothing yet. Fee receipts, marks, attendance, homework and notices will show up here.' : 'Loading…' }}</p>
          }
        </div>
      </div>
    }
  `,
  styles: [`
    :host { position: relative; display: inline-flex; flex-shrink: 0; }
    .bell-button { position: relative; display: inline-flex; align-items: center; justify-content: center; width: 38px; height: 38px;
      border-radius: 50%; background: #f1f2f7; color: #4b5068; }
    .bell-button:hover { background: #e7e6fb; color: #5147df; }
    .bell-badge { position: absolute; top: -3px; right: -4px; min-width: 18px; height: 18px; padding: 0 5px; border-radius: 9px;
      background: #e5484d; color: white; font-size: 10px; font-weight: 800; line-height: 18px; text-align: center; border: 2px solid white; }
    .bell-backdrop { position: fixed; inset: 0; z-index: 70; }
    .bell-panel { position: fixed; z-index: 71; width: min(380px, calc(100vw - 16px)); max-height: min(560px, calc(100vh - 90px)); display: flex;
      flex-direction: column; background: white; border: 1px solid #eceef5; border-radius: 14px; box-shadow: 0 18px 44px #1d1b4a2e; overflow: hidden; }
    .bell-head { display: flex; align-items: center; gap: 8px; padding: 12px 12px 10px 16px; border-bottom: 1px solid #f0f1f6; }
    .bell-head strong { font-size: 14px; margin-right: auto; }
    .bell-link { font-size: 12px; font-weight: 700; color: #5447de; padding: 6px 8px; border-radius: 6px; }
    .bell-link:hover { background: #f1f0fe; }
    .bell-close { width: 32px; height: 32px; border-radius: 8px; color: #6b7085; }
    .bell-close:hover { background: #f1f2f7; }
    .bell-list { overflow-y: auto; overscroll-behavior: contain; }
    .bell-item { display: flex; gap: 12px; width: 100%; text-align: left; padding: 12px 16px; border-bottom: 1px solid #f4f5f9; }
    .bell-item:hover { background: #f8f8fd; }
    .bell-item.unread { background: #f5f4ff; }
    .bell-ico { flex-shrink: 0; width: 34px; height: 34px; border-radius: 10px; display: grid; place-items: center; background: #efedff; color: #5147df; font-size: 15px; }
    .bell-text { display: flex; flex-direction: column; gap: 3px; min-width: 0; }
    .bell-text strong { font-size: 13px; color: #24263a; }
    .bell-item.unread .bell-text strong::after { content: ''; display: inline-block; width: 7px; height: 7px; margin-left: 6px; border-radius: 50%; background: #5447de; vertical-align: middle; }
    .bell-text span { font-size: 12px; color: #5f6478; line-height: 1.45; overflow-wrap: anywhere; }
    .bell-text small { font-size: 11px; color: #9ba2b6; }
    .bell-empty { padding: 28px 20px; text-align: center; font-size: 13px; color: #8a90a3; line-height: 1.5; }
  `],
})
export class NotificationBellComponent implements OnDestroy {
  protected readonly center = inject(NotificationCenter);
  private readonly host = inject(ElementRef<HTMLElement>);
  protected readonly open = signal(false);
  protected readonly pos = signal<{ top: number; left: number | null; right: number | null }>({ top: 0, left: null, right: null });
  private readonly closeOnPage = inject(Router).events.subscribe(e => { if (e instanceof NavigationStart) this.open.set(false); });

  constructor() {
    this.center.start();
  }

  ngOnDestroy(): void {
    this.closeOnPage.unsubscribe();
    this.center.stop();
  }

  protected toggle(): void {
    if (this.open()) { this.open.set(false); return; }
    const box = (this.host.nativeElement as HTMLElement).getBoundingClientRect();
    const width = window.innerWidth;
    // Phones: across the screen. Otherwise lined up with the bell, opening towards the middle of the screen.
    this.pos.set(width <= 560 ? { top: box.bottom + 8, left: 8, right: null }
      : box.left < width / 2 ? { top: box.bottom + 8, left: Math.max(8, box.left), right: null }
      : { top: box.bottom + 8, left: null, right: Math.max(8, width - box.right) });
    this.open.set(true);
    this.center.refresh();
  }

  protected pick(n: AppNotification): void {
    this.open.set(false);
    this.center.open(n);
  }

  protected icon(kind: string): string {
    return ICONS[kind] ?? '•';
  }

  protected ago(utc: string): string {
    const when = new Date(utc.endsWith('Z') ? utc : utc + 'Z');
    const minutes = Math.round((Date.now() - when.getTime()) / 60_000);
    if (minutes < 1) return 'Just now';
    if (minutes < 60) return `${minutes} min ago`;
    if (minutes < 24 * 60) return `${Math.round(minutes / 60)} h ago`;
    if (minutes < 48 * 60) return 'Yesterday';
    return when.toLocaleDateString('en-IN', { day: 'numeric', month: 'short' });
  }
}
