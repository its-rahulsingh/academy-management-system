import { Component, computed, effect, inject, signal } from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AcademicYearService } from '../../core/academic-year.service';
import { Notify, errorMessage } from '../../core/api';
import { AuthService } from '../../core/auth.service';
import { Permission } from '../../core/models';
import { UI, initials } from '../../shared/ui';
import { NotificationBellComponent } from '../../shared/notification-bell';
import { SearchPage, UniversalSearchComponent } from '../../shared/universal-search';

interface NavItem {
  label: string;
  icon?: string;
  link: string;
  permission?: string;
  exact?: boolean;
}

/** A parent menu: opens to show its pages. */
interface NavGroup {
  label: string;
  icon: string;
  children: NavItem[];
}

type NavEntry = NavItem | NavGroup;

const isGroup = (entry: NavEntry): entry is NavGroup => 'children' in entry;

const ACADEMY_NAV: NavEntry[] = [
  { label: 'Dashboard', icon: '▦', link: '/app/dashboard' },
  {
    label: 'Students', icon: '♙', children: [
      { label: 'All students', link: '/app/students', permission: Permission.StudentsRead },
      { label: 'Admissions', link: '/app/admissions', permission: Permission.AdmissionsManage },
      { label: 'Tests & report cards', link: '/app/tests', permission: Permission.TestsRead },
    ],
  },
  {
    label: 'Academics', icon: '▤', children: [
      { label: 'Courses', link: '/app/courses', permission: Permission.CoursesRead },
      { label: 'Subjects', link: '/app/subjects', permission: Permission.CoursesRead },
      { label: 'Timetable', link: '/app/lectures/timetable', permission: Permission.LecturesManage },
      { label: 'Syllabus', link: '/app/lectures/syllabus', permission: Permission.LecturesManage },
      { label: 'Teaching studio', link: '/app/teaching', permission: Permission.TeachingStudio },
    ],
  },
  {
    label: 'Attendance', icon: '◷', children: [
      { label: 'Day view', link: '/app/lectures', permission: Permission.LecturesManage, exact: true },
      { label: 'Register', link: '/app/lectures/register', permission: Permission.LecturesManage },
      { label: 'Insights', link: '/app/lectures/insights', permission: Permission.LecturesManage },
      { label: 'Leave & holidays', link: '/app/lectures/leave', permission: Permission.LecturesManage },
    ],
  },
  {
    label: 'Faculty', icon: '♧', children: [
      { label: 'Faculty', link: '/app/faculty', permission: Permission.FacultyRead },
      { label: 'Class check-in', link: '/app/attendance', permission: Permission.AttendanceManage },
    ],
  },
  {
    label: 'Finance', icon: '▣', children: [
      { label: 'Payments', link: '/app/payments', permission: Permission.PaymentsRead },
      { label: 'Expenses', link: '/app/expenses', permission: Permission.ExpensesRead },
      { label: 'Reports', link: '/app/reports', permission: Permission.ReportsRead },
    ],
  },
  {
    label: 'Administration', icon: '⚙', children: [
      { label: 'Notices', link: '/app/notices', permission: Permission.RemindersSend },
      { label: 'Users', link: '/app/users', permission: Permission.UsersManage },
      { label: 'Academic years', link: '/app/academic-years', permission: Permission.YearsManage },
      { label: 'Academy profile', link: '/app/profile', permission: Permission.BrandingManage },
      { label: 'Daily report', link: '/app/daily-report', permission: Permission.ReportsActivity },
      { label: 'Activity log', link: '/app/audit', permission: Permission.AuditRead },
      { label: 'Subscription', link: '/app/billing', permission: Permission.BillingManage },
    ],
  },
];

/** Other words people use for a page, so "fees" finds Payments. */
const SEARCH_WORDS: Record<string, string> = {
  '/app/dashboard': 'home overview summary',
  '/app/students': 'pupils learners due balance pending',
  '/app/admissions': 'applications enquiries apply form',
  '/app/tests': 'exams marks results report cards',
  '/app/lectures/timetable': 'schedule classes week',
  '/app/lectures/syllabus': 'chapters topics portion',
  '/app/teaching': 'slides presentation notes ai deck',
  '/app/lectures': 'lectures classes today roll',
  '/app/lectures/register': 'attendance roll register',
  '/app/lectures/insights': 'attendance analysis absent',
  '/app/lectures/leave': 'holidays absence',
  '/app/faculty': 'teachers staff payouts salary',
  '/app/attendance': 'qr clock in check in classes running',
  '/app/payments': 'fees receipts collect collection',
  '/app/expenses': 'bills spend spending costs',
  '/app/reports': 'income profit summary export',
  '/app/users': 'accounts logins staff roles',
  '/app/academic-years': 'session year',
  '/app/profile': 'branding logo tagline website buttons login link',
  '/app/daily-report': 'activity day',
  '/app/audit': 'activity log history changes',
  '/app/billing': 'subscription plan pay invoice',
  '/platform/academies': 'tenants clients',
  '/platform/invoices': 'billing payments',
};

const BILLING_NAV: NavItem = { label: 'Subscription', icon: '◈', link: '/app/billing', permission: Permission.BillingManage };

const PLATFORM_NAV: NavEntry[] = [
  { label: 'Overview', icon: '▦', link: '/platform', exact: true },
  { label: 'Analytics', icon: '◔', link: '/platform/analytics' },
  { label: 'Academies', icon: '⌂', link: '/platform/academies' },
  { label: 'Plans', icon: '▤', link: '/platform/plans' },
  { label: 'Invoices', icon: '▣', link: '/platform/invoices' },
  { label: 'Activity log', icon: '☰', link: '/platform/audit' },
];

/** Frame around every signed-in screen: navigation, account controls, notices. Used by academies and by the owner. */
@Component({
  selector: 'app-shell',
  host: { '(document:keydown.escape)': 'navOpen.set(false)' },
  imports: [RouterOutlet, RouterLink, RouterLinkActive, UI, UniversalSearchComponent, NotificationBellComponent],
  template: `
    <div class="shell" [class.menu-open]="navOpen()">
      <aside id="main-menu" class="sidebar no-print">
        <button type="button" class="drawer-close" data-menu-close aria-label="Close menu" (click)="navOpen.set(false)">✕</button>
        <div class="side-brand">
          <app-brand-mark [name]="auth.tenant()?.name ?? 'Ojas'" [logoUrl]="auth.tenant() ? (auth.tenant()?.logoUrl ?? null) : 'ojas-logo.svg'" />
          <div>
            <strong>{{ auth.tenant()?.name ?? 'Ojas' }}</strong>
            @if (auth.isOwner()) {
              <small>Platform console</small>
            } @else if (auth.tenant()?.tagline) {
              <small>{{ auth.tenant()?.tagline }}</small>
            }
          </div>
          @if (auth.tenant()) { <app-notification-bell class="side-bell" /> }
        </div>
        <div class="side-search">
          <app-universal-search [pages]="searchPages()" [endpoint]="searchEndpoint()" [placeholder]="searchPlaceholder()" />
        </div>
        <div class="sidebar-caption">{{ auth.isOwner() ? 'PLATFORM' : 'WORKSPACE' }}</div>
        <nav aria-label="Main">
          @for (entry of nav(); track entry.label) {
            @if (asGroup(entry); as g) {
              <div class="nav-group" [class.open]="isOpen(g)" [class.has-active]="groupActive(g)">
                <button type="button" class="nav-item nav-parent" [attr.aria-expanded]="isOpen(g)" (click)="toggle(g)">
                  <span class="nav-ico">{{ g.icon }}</span><span class="nav-label">{{ g.label }}</span><span class="nav-caret" aria-hidden="true">›</span>
                </button>
                @if (isOpen(g)) {
                  <div class="nav-children">
                    @for (item of g.children; track item.link) {
                      <a class="nav-item nav-child" [routerLink]="item.link" routerLinkActive="active" [routerLinkActiveOptions]="{ exact: item.exact ?? false }">{{ item.label }}</a>
                    }
                  </div>
                }
              </div>
            } @else if (asItem(entry); as item) {
              <a class="nav-item" [routerLink]="item.link" routerLinkActive="active" [routerLinkActiveOptions]="{ exact: item.exact ?? false }">
                <span class="nav-ico">{{ item.icon }}</span>{{ item.label }}
              </a>
            }
          }
        </nav>
        <div class="sidebar-foot">
          <div class="user-chip">
            <div class="avatar">{{ userInitials() }}</div>
            <div>
              <strong>{{ auth.user()?.name }}</strong>
              <small>{{ auth.user()?.role }}</small>
            </div>
          </div>
          <button type="button" class="sign-out" (click)="openPassword()">⚿ &nbsp; Change password</button>
          <button type="button" class="sign-out" (click)="signOut()">↪ &nbsp; Sign out</button>
        </div>
      </aside>

      <div class="nav-backdrop no-print" (click)="navOpen.set(false)"></div>
      <main class="main">
        <header class="mobile-top no-print">
          <button type="button" class="menu-toggle" aria-controls="main-menu" [attr.aria-expanded]="navOpen()" aria-label="Open menu" (click)="navOpen.set(true)">☰</button>
          <app-brand-mark [name]="auth.tenant()?.name ?? 'Ojas'" [logoUrl]="auth.tenant() ? (auth.tenant()?.logoUrl ?? null) : 'ojas-logo.svg'" /><strong>{{ auth.tenant()?.name ?? 'Ojas' }}</strong>
          <app-universal-search variant="round" [pages]="searchPages()" [endpoint]="searchEndpoint()" [placeholder]="searchPlaceholder()" />
          @if (auth.tenant()) { <app-notification-bell /> }
        </header>
        <div class="page">
          @if (years.selected(); as year) {
            <div class="year-bar no-print">
              <label for="academic-year">Academic year</label>
              <select id="academic-year" [ngModel]="years.selectedId()" (ngModelChange)="years.select($event)">
                @for (y of years.years(); track y.id) {
                  <option [value]="y.id">{{ y.name }}{{ y.isCurrent ? ' (current)' : y.isClosed ? ' (ended)' : ' (upcoming)' }}</option>
                }
              </select>
              <span class="year-dates">{{ year.startDate | day }} – {{ year.endDate | day }}</span>
              @if (!years.isCurrent() && years.currentId()) {
                <button type="button" class="text-button" (click)="years.select(years.currentId()!)">Back to current year</button>
              }
            </div>
            @if (year.isClosed) {
              <div class="alert no-print" role="status">
                <span>You are viewing {{ year.name }}, which has ended. New admissions are closed for it; outstanding fees can still be collected.</span>
              </div>
            }
          }
          @if (auth.access()?.inGrace) {
            <div class="alert no-print" role="status">
              <span>{{ auth.access()?.reason }}</span>
              @if (auth.can(billingPermission)) {
                <a class="text-button" routerLink="/app/billing">Pay now →</a>
              }
            </div>
          }
          @if (notify.message()) {
            <div class="success no-print" role="status">
              ✓ {{ notify.message() }} <button type="button" (click)="notify.clear()" aria-label="Dismiss">✕</button>
            </div>
          }
          @if (years.ready()) {
            <!-- Re-created when the year changes, so every screen reloads its data for the new year. -->
            @for (key of [years.selectedId()]; track key) {
              <router-outlet />
            }
          }
          <footer class="no-print">Powered by Ojas <span>•</span> Secure academy workspace</footer>
        </div>
      </main>
    </div>

    @if (passwordOpen() || auth.session().mustChangePassword) {
      <app-modal
        [title]="auth.session().mustChangePassword ? 'Choose your own password' : 'Change password'"
        saveLabel="Change password"
        [busy]="busy()"
        [error]="error()"
        (closed)="closePassword()"
        (saved)="changePassword()"
      >
        @if (auth.session().mustChangePassword) {
          <p class="helper">Your password was set by an administrator. Choose one only you know before continuing.</p>
        }
        <label for="current">Current password</label>
        <input id="current" type="password" autocomplete="current-password" [(ngModel)]="currentPassword" />
        <label for="new">New password (at least 5 characters)</label>
        <input id="new" type="password" autocomplete="new-password" [(ngModel)]="newPassword" />
        <label for="repeat">Repeat the new password</label>
        <input id="repeat" type="password" autocomplete="new-password" [(ngModel)]="repeatPassword" />
      </app-modal>
    }
  `,
})
export class ShellComponent {
  protected readonly auth = inject(AuthService);
  protected readonly notify = inject(Notify);
  protected readonly years = inject(AcademicYearService);
  private readonly router = inject(Router);
  /** Phones: the side menu is a drawer behind the ☰ button (styles.css, max-width 700px). Opening a page closes it. */
  protected readonly navOpen = signal(false);
  private readonly closeNavOnPage = this.router.events.subscribe(e => { if (e instanceof NavigationEnd) this.navOpen.set(false); });
  private readonly lockScroll = effect(() => document.documentElement.classList.toggle('nav-locked', this.navOpen()));

  protected readonly billingPermission = Permission.BillingManage;
  protected readonly passwordOpen = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected currentPassword = '';
  protected newPassword = '';
  protected repeatPassword = '';

  /** The address shown, to open the menu holding the current page. */
  private readonly url = signal(this.router.url);
  /** Parent menus the user has open; remembered on this device. */
  protected readonly open = signal<string[]>(this.savedOpen());

  constructor() {
    this.router.events.subscribe(e => {
      if (!(e instanceof NavigationEnd)) return;
      this.url.set(e.urlAfterRedirects);
      // Going to a page opens its menu.
      const group = this.nav().find(n => isGroup(n) && this.groupActive(n)) as NavGroup | undefined;
      if (group && !this.open().includes(group.label)) this.setOpen([...this.open(), group.label]);
    });
    // Only an academy with access has year-based screens; the owner and a locked academy skip straight on.
    if (this.auth.tenant() && this.auth.hasAccess()) void this.years.load();
    else this.years.ready.set(true);
  }

  protected readonly userInitials = computed(() => initials(this.auth.user()?.name));

  /** The menu for this login: pages it may not open are left out, and a parent menu with one page left becomes that page. */
  protected readonly nav = computed<NavEntry[]>(() => {
    if (this.auth.isOwner()) return PLATFORM_NAV;
    // With a lapsed subscription the only useful destination is the page where it can be paid.
    if (!this.auth.hasAccess()) return this.auth.can(BILLING_NAV.permission!) ? [BILLING_NAV] : [];
    const allowed = (item: NavItem) => !item.permission || this.auth.can(item.permission);
    return ACADEMY_NAV.flatMap((entry): NavEntry[] => {
      if (!isGroup(entry)) return allowed(entry) ? [entry] : [];
      const children = entry.children.filter(allowed);
      if (children.length === 0) return [];
      if (children.length === 1) return [{ ...children[0], icon: entry.icon }];
      return [{ ...entry, children }];
    });
  });

  /** Every page in the menu, plus a few actions, for the search box. */
  protected readonly searchPages = computed<SearchPage[]>(() => {
    const pages = this.nav().flatMap(entry => isGroup(entry)
      ? entry.children.map(c => ({ label: c.label, link: c.link, section: entry.label, keywords: SEARCH_WORDS[c.link] }))
      : [{ label: entry.label, link: entry.link, section: 'Page', keywords: SEARCH_WORDS[entry.link] }]);
    if (this.auth.hasAccess() && this.auth.can(Permission.StudentsWrite)) {
      pages.push({ label: 'Add student', link: '/app/students?new=1', section: 'Action', keywords: 'new admission enrol enroll' });
    }
    return pages;
  });
  protected readonly searchEndpoint = computed(() => this.auth.isOwner() ? 'platform/search' : this.auth.hasAccess() ? 'search' : '');
  protected readonly searchPlaceholder = computed(() => this.auth.isOwner()
    ? 'Search academies, pages…'
    : this.auth.can(Permission.StudentsRead) ? 'Search students, payments, pages…' : 'Search pages and records…');

  protected asGroup(entry: NavEntry): NavGroup | null {
    return isGroup(entry) ? entry : null;
  }

  protected asItem(entry: NavEntry): NavItem | null {
    return isGroup(entry) ? null : entry;
  }

  private matches(item: NavItem): boolean {
    const path = this.url().split(/[?#]/)[0];
    return item.exact ? path === item.link : path === item.link || path.startsWith(item.link + '/');
  }

  protected groupActive(group: NavGroup): boolean {
    return group.children.some(c => this.matches(c));
  }

  protected isOpen(group: NavGroup): boolean {
    return this.open().includes(group.label);
  }

  protected toggle(group: NavGroup): void {
    this.setOpen(this.isOpen(group) ? this.open().filter(l => l !== group.label) : [...this.open(), group.label]);
  }

  private setOpen(labels: string[]): void {
    this.open.set(labels);
    try { localStorage.setItem('academyflow.navOpen', JSON.stringify(labels)); } catch { /* private window */ }
  }

  private savedOpen(): string[] {
    let saved: string[] = [];
    try { saved = JSON.parse(localStorage.getItem('academyflow.navOpen') ?? '[]') as string[]; } catch { /* nothing saved */ }
    const here = ACADEMY_NAV.find(n => isGroup(n) && n.children.some(c => this.router.url.startsWith(c.link))) as NavGroup | undefined;
    return here && !saved.includes(here.label) ? [...saved, here.label] : saved;
  }

  protected openPassword(): void {
    this.currentPassword = this.newPassword = this.repeatPassword = '';
    this.error.set('');
    this.passwordOpen.set(true);
  }

  protected closePassword(): void {
    // A forced change cannot be dismissed; signing out is the only other way forward.
    if (!this.auth.session().mustChangePassword) this.passwordOpen.set(false);
  }

  protected async changePassword(): Promise<void> {
    if (this.newPassword.length < 5) return this.error.set('Password must contain at least 5 characters.');
    if (this.newPassword !== this.repeatPassword) return this.error.set('The two new passwords do not match.');

    this.busy.set(true);
    this.error.set('');
    try {
      await this.auth.changePassword(this.currentPassword, this.newPassword);
      this.passwordOpen.set(false);
      this.notify.success('Password changed');
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  protected async signOut(): Promise<void> {
    const back = await this.auth.logout();
    this.years.reset();
    await this.router.navigateByUrl(back);
  }
}
