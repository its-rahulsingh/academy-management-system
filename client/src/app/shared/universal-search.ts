import { Component, ElementRef, HostListener, OnDestroy, computed, inject, input, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { Subscription, timer } from 'rxjs';
import { switchMap } from 'rxjs/operators';
import { Api } from '../core/api';
import { AuthService } from '../core/auth.service';

/** Three grey rows while records are searched. */
@Component({
  selector: 'app-search-skeleton',
  template: `
    @for (i of [1, 2, 3]; track i) {
      <div class="search-item search-sk"><span class="sk w60"></span><span class="sk w40 sm"></span></div>
    }
  `,
})
export class SearchSkeletonComponent {}

/** A page or action of the app, matched in the browser so it answers at once (even while the server wakes up). */
export interface SearchPage {
  label: string;
  link: string;
  section?: string;
  /** Other words people use for it ("fees" for Payments). */
  keywords?: string;
}

interface SearchItem {
  id: string;
  title: string;
  subtitle: string;
  url: string;
}

interface SearchGroup {
  key: string;
  title: string;
  items: SearchItem[];
}

const MIN_LENGTH = 2;
const RECENT_MAX = 6;
const PAGE_MAX = 6;

/**
 * Universal search: a button that opens a search box (also Ctrl+K, or / when not typing). Pages and actions are
 * matched here; records come from the server, which only returns what this login may open.
 */
@Component({
  selector: 'app-universal-search',
  imports: [FormsModule, SearchSkeletonComponent],
  template: `
    <button type="button" class="search-trigger" [class.round]="variant() === 'round'" (click)="show()" aria-label="Search" title="Search (Ctrl+K)">
      <span aria-hidden="true">⌕</span>
      @if (variant() !== 'round') {
        <span class="search-trigger-text">Search…</span><kbd>{{ shortcut }}</kbd>
      }
    </button>

    @if (open()) {
      <div class="search-backdrop" (click)="close()"></div>
      <div class="search-panel" role="dialog" aria-modal="true" aria-label="Search">
        <div class="search-input-row">
          <span aria-hidden="true">⌕</span>
          <input #box type="search" [placeholder]="placeholder()" [ngModel]="query()" (ngModelChange)="type($event)"
            (keydown)="key($event)" autocomplete="off" spellcheck="false" aria-label="Search"
            role="combobox" aria-controls="search-results" [attr.aria-activedescendant]="activeId()" aria-expanded="true" />
          <button type="button" class="search-esc" (click)="close()" aria-label="Close search">Esc</button>
        </div>

        <div class="search-results" id="search-results" role="listbox">
          @for (g of shown(); track g.key) {
            <div class="search-group">
              <div class="search-group-title">{{ g.title }}</div>
              @for (item of g.items; track item.url + item.id) {
                <button type="button" role="option" class="search-item" [id]="optionId(item)" [class.active]="isActive(item)"
                  [attr.aria-selected]="isActive(item)" (mouseenter)="hover(item)" (click)="go(item)">
                  <span class="search-item-title">{{ item.title }}</span>
                  @if (item.subtitle) {
                    <small>{{ item.subtitle }}</small>
                  }
                </button>
              }
            </div>
          }
          @if (loading()) {
            <div class="search-group" aria-busy="true">
              <div class="search-group-title">Searching records…</div>
              <app-search-skeleton />
            </div>
          }
          @if (message(); as m) {
            <p class="search-note">{{ m }}</p>
          }
        </div>
        <div class="search-foot"><span><kbd>↑</kbd><kbd>↓</kbd> move</span><span><kbd>Enter</kbd> open</span><span><kbd>Esc</kbd> close</span></div>
      </div>
    }
  `,
})
export class UniversalSearchComponent implements OnDestroy {
  private readonly api = inject(Api);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);

  /** Pages and actions this login may open. */
  readonly pages = input<SearchPage[]>([]);
  /** The server search to call ('search' or 'platform/search'); empty searches pages only. */
  readonly endpoint = input('search');
  readonly placeholder = input('Search students, payments, pages…');
  readonly variant = input<'bar' | 'round'>('bar');

  private readonly box = viewChild<ElementRef<HTMLInputElement>>('box');
  protected readonly shortcut = /Mac|iPhone|iPad/.test(navigator.platform) ? '⌘K' : 'Ctrl K';

  protected readonly open = signal(false);
  protected readonly query = signal('');
  private readonly records = signal<SearchGroup[]>([]);
  /** The text the records belong to, so an answer to an older search is never shown for a newer one. */
  private readonly recordsFor = signal('');
  protected readonly loading = signal(false);
  private readonly failed = signal(false);
  private readonly recent = signal<SearchItem[]>([]);
  private readonly active = signal(0);
  private search?: Subscription;

  private readonly pageMatches = computed<SearchGroup | null>(() => {
    const words = this.query().trim().toLowerCase().split(/\s+/).filter(Boolean);
    if (words.length === 0) return null;
    const items = this.pages()
      .map(p => ({ p, text: `${p.label} ${p.section ?? ''} ${p.keywords ?? ''}`.toLowerCase(), label: p.label.toLowerCase() }))
      .filter(x => words.every(w => x.text.includes(w)))
      // Pages whose name starts with what was typed first.
      .sort((a, b) => Number(!a.label.startsWith(words[0])) - Number(!b.label.startsWith(words[0])))
      .slice(0, PAGE_MAX)
      .map(({ p }) => ({ id: 'page', title: p.label, subtitle: p.section ?? 'Page', url: p.link }));
    return items.length ? { key: 'pages', title: 'Pages and actions', items } : null;
  });

  protected readonly shown = computed<SearchGroup[]>(() => {
    const text = this.query().trim();
    if (!text) return this.recent().length ? [{ key: 'recent', title: 'Recently opened', items: this.recent() }] : [];
    const groups: SearchGroup[] = [];
    const pages = this.pageMatches();
    if (pages) groups.push(pages);
    if (this.recordsFor() === text) groups.push(...this.records());
    return groups;
  });

  private readonly flat = computed(() => this.shown().flatMap(g => g.items));

  protected readonly message = computed(() => {
    const text = this.query().trim();
    if (!text) return this.recent().length ? '' : 'Type a name, phone number, receipt number or page.';
    if (this.loading()) return '';
    if (this.failed()) return this.flat().length ? 'Records could not be searched just now. Try again in a moment.' : 'Search did not work just now. Try again in a moment.';
    if (this.flat().length) return '';
    return text.length < MIN_LENGTH && this.endpoint() ? 'Keep typing to search records.' : `Nothing found for “${text}”.`;
  });

  protected readonly activeId = computed(() => {
    const item = this.flat()[this.active()];
    return item ? this.optionId(item) : null;
  });

  @HostListener('document:keydown', ['$event'])
  protected shortcutKey(event: KeyboardEvent): void {
    if (this.open()) return;
    const typing = event.target instanceof HTMLElement
      && (event.target.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(event.target.tagName));
    if (((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') || (event.key === '/' && !typing)) {
      event.preventDefault();
      this.show();
    }
  }

  protected show(): void {
    this.recent.set(this.loadRecent());
    this.open.set(true);
    this.active.set(0);
    setTimeout(() => this.box()?.nativeElement.focus());
  }

  protected close(): void {
    this.open.set(false);
    this.query.set('');
    this.records.set([]);
    this.recordsFor.set('');
    this.loading.set(false);
    this.failed.set(false);
    this.search?.unsubscribe();
  }

  protected type(text: string): void {
    this.query.set(text);
    this.active.set(0);
    this.failed.set(false);
    this.search?.unsubscribe();
    const q = text.trim();
    if (!this.endpoint() || q.length < MIN_LENGTH) {
      this.loading.set(false);
      return;
    }
    this.loading.set(true);
    // A short pause after typing, and a newer search replaces the one still on its way.
    this.search = timer(200)
      .pipe(switchMap(() => this.api.get<{ groups: SearchGroup[] }>(this.endpoint(), { q }, true)))
      .subscribe({
        next: r => {
          this.records.set(r.groups);
          this.recordsFor.set(q);
          this.loading.set(false);
        },
        error: () => {
          this.records.set([]);
          this.recordsFor.set(q);
          this.loading.set(false);
          this.failed.set(true);
        },
      });
  }

  protected key(event: KeyboardEvent): void {
    const count = this.flat().length;
    if (event.key === 'Escape') {
      event.preventDefault();
      this.close();
    } else if (event.key === 'ArrowDown' && count) {
      event.preventDefault();
      this.active.set((this.active() + 1) % count);
      this.scrollToActive();
    } else if (event.key === 'ArrowUp' && count) {
      event.preventDefault();
      this.active.set((this.active() - 1 + count) % count);
      this.scrollToActive();
    } else if (event.key === 'Enter') {
      event.preventDefault();
      const item = this.flat()[this.active()];
      if (item) this.go(item);
    }
  }

  protected hover(item: SearchItem): void {
    this.active.set(this.flat().indexOf(item));
  }

  protected isActive(item: SearchItem): boolean {
    return this.flat()[this.active()] === item;
  }

  protected optionId(item: SearchItem): string {
    return 'search-opt-' + this.flat().indexOf(item);
  }

  protected go(item: SearchItem): void {
    this.remember(item);
    this.close();
    void this.router.navigateByUrl(item.url);
  }

  ngOnDestroy(): void {
    this.search?.unsubscribe();
  }

  private scrollToActive(): void {
    setTimeout(() => document.getElementById(this.activeId() ?? '')?.scrollIntoView({ block: 'nearest' }));
  }

  /** Recent picks are kept per login on this device only. */
  private recentKey(): string {
    return `ojas.search.recent.${this.auth.user()?.id ?? 'anon'}`;
  }

  private loadRecent(): SearchItem[] {
    try {
      const items = JSON.parse(localStorage.getItem(this.recentKey()) ?? '[]') as SearchItem[];
      return Array.isArray(items) ? items.filter(i => typeof i?.url === 'string' && i.url.startsWith('/')).slice(0, RECENT_MAX) : [];
    } catch {
      return [];
    }
  }

  private remember(item: SearchItem): void {
    const { id, title, subtitle, url } = item;
    const items = [{ id, title, subtitle, url }, ...this.loadRecent().filter(i => i.url !== url)].slice(0, RECENT_MAX);
    try {
      localStorage.setItem(this.recentKey(), JSON.stringify(items));
    } catch {
      // Private mode or full storage: search still works, it just does not remember.
    }
  }
}

