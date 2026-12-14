import { currentPushToken } from './native-app';
import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ANONYMOUS, Session } from './models';

const ACADEMY_CODE_KEY = 'academyflow.academyCode';

/** Holds who is signed in. Everything that depends on identity reads the `session` signal. */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);

  readonly session = signal<Session>(ANONYMOUS);
  /** True once the first session check has answered; until then `session` is a guess (anonymous). */
  readonly known = signal(false);
  private first?: Promise<Session>;
  readonly user = computed(() => this.session().user);
  readonly tenant = computed(() => this.session().tenant);
  readonly access = computed(() => this.session().access);
  readonly isOwner = computed(() => this.session().user?.role === 'Owner');
  /** A faculty member's own login: it sees the faculty portal only. */
  readonly isFaculty = computed(() => this.session().user?.role === 'Faculty');
  /** A student's own login: it sees the student portal only. */
  readonly isStudent = computed(() => this.session().user?.role === 'Student');
  /** True when an academy user's subscription lets them use the product. */
  readonly hasAccess = computed(() => this.session().access?.allowed === true);

  can(permission: string): boolean {
    return this.session().permissions.includes(permission);
  }

  /** Where a signed-in user belongs. */
  homeUrl(): string {
    if (!this.session().authenticated) return '/';
    if (this.isOwner()) return '/platform';
    if (this.isFaculty()) return this.hasAccess() ? '/teacher' : '/locked';
    if (this.isStudent()) return this.hasAccess() ? '/student' : '/locked';
    if (this.hasAccess()) return '/app/dashboard';
    return this.can('billing.manage') ? '/app/billing' : '/locked';
  }

  /**
   * The first session check, started once. The app does not wait for it to start: public pages show straight away,
   * and only the guards of signed-in pages wait for the answer.
   */
  ready(): Promise<Session> {
    return (this.first ??= this.refresh());
  }

  async refresh(): Promise<Session> {
    try {
      this.session.set(await firstValueFrom(this.http.get<Session>('/api/auth/session')));
    } catch {
      this.session.set(ANONYMOUS);
    }
    this.known.set(true);
    return this.session();
  }

  async login(academyCode: string, email: string, password: string): Promise<Session> {
    const session = await firstValueFrom(
      this.http.post<Session>('/api/auth/login', { academyCode: academyCode.trim() || null, email, password }),
    );
    this.rememberAcademyCode(academyCode.trim());
    this.session.set(session);
    return session;
  }

  /** Where to sign in again: an academy's own login link (/login/<code>) for its users, the general page for the owner. */
  loginUrl(): string {
    const code = this.tenant()?.code;
    return code ? `/login/${encodeURIComponent(code)}` : '/login';
  }

  /** Signs out. Returns the login page to show next, worked out before the session is cleared. */
  async logout(): Promise<string> {
    const back = this.loginUrl();
    try {
      const token = currentPushToken();
      if (token) await firstValueFrom(this.http.post('/api/push/devices/remove', { token })).catch(() => undefined);
      await firstValueFrom(this.http.post('/api/auth/logout', {}));
    } finally {
      this.session.set(ANONYMOUS);
    }
    return back;
  }

  async changePassword(currentPassword: string, newPassword: string): Promise<void> {
    this.session.set(
      await firstValueFrom(this.http.post<Session>('/api/auth/change-password', { currentPassword, newPassword })),
    );
  }

  clear(): void {
    this.session.set(ANONYMOUS);
  }

  /** The academy code is not a secret; remembering it saves staff retyping it at every sign-in. */
  rememberedAcademyCode(): string {
    try {
      return localStorage.getItem(ACADEMY_CODE_KEY) ?? '';
    } catch {
      return '';
    }
  }

  private rememberAcademyCode(code: string): void {
    try {
      if (code) localStorage.setItem(ACADEMY_CODE_KEY, code);
    } catch {
      // Storage can be unavailable (private browsing); sign-in still works without it.
    }
  }
}
