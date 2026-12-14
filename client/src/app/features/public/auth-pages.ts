import { Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Api, errorMessage } from '../../core/api';
import { AuthService } from '../../core/auth.service';
import { PublicAcademy } from '../../core/models';
import { BrandMarkComponent, PasswordToggleDirective } from '../../shared/ui';

const MIN_PASSWORD = 5;

@Component({
  selector: 'app-login',
  imports: [FormsModule, RouterLink, BrandMarkComponent, PasswordToggleDirective],
  template: `
    <div class="login-page">
      <div class="login-intro">
        <a class="logo-line" routerLink="/"><img class="brand-mark ojas-logo" src="ojas-logo.svg" alt="Ojas logo" /><strong>Ojas</strong></a>
        <h1>Run your academy<br /><span>with clarity.</span></h1>
        <p>Manage students, fee collection, faculty payouts and expenses from one connected workspace.</p>
      </div>
      <form class="login-card" (ngSubmit)="submit()">
        <div class="mobile-logo"><img class="brand-mark ojas-logo" src="ojas-logo.svg" alt="Ojas logo" /> Ojas</div>
        @if (academy(); as a) {
          <div class="login-academy">
            <app-brand-mark [name]="a.name" [logoUrl]="a.logoUrl" />
            <div>
              <strong>{{ a.name }}</strong>
              @if (a.tagline) {
                <small>{{ a.tagline }}</small>
              }
            </div>
          </div>
        }
        @if (invalidLink()) {
          <h2>This login link isn't valid</h2>
          <p>No academy uses the code <b>{{ code() }}</b>. Check the link with your academy, or sign in with your academy code.</p>
          <a class="primary wide" routerLink="/login">Go to sign in →</a>
        } @else {
          <h2>Welcome back</h2>
          <p>Sign in with the details your academy administrator gave you.</p>
          @if (error()) {
            <div class="alert" role="alert">{{ error() }}</div>
          }
          <label for="code">Academy code</label>
          <input id="code" name="code" [(ngModel)]="academyCode" (blur)="lookUpAcademy()" [readonly]="locked()" [class.locked]="locked()"
            placeholder="e.g. brightminds" autocomplete="organization" autocapitalize="none" />
          @if (!locked()) {
            <div class="helper">Platform administrators leave this blank.</div>
          }
          <label for="email">Email address</label>
          <input id="email" name="email" type="email" [(ngModel)]="email" placeholder="name@academy.com" autocomplete="username" required />
          <label for="password">Password</label>
          <input id="password" name="password" type="password" [(ngModel)]="password" autocomplete="current-password" required />
          <button type="submit" class="primary wide" [disabled]="busy()">{{ busy() ? 'Signing in…' : 'Sign in →' }}</button>
          <div class="private-note"><a class="text-button" routerLink="/forgot-password" [queryParams]="locked() ? { academy: academyCode } : {}">Forgot your password?</a></div>
        }
      </form>
    </div>
  `,
})
export class LoginComponent implements OnInit {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly api = inject(Api);

  /** From /login/:code, an academy's own login link: the code is filled in and cannot be changed here. */
  readonly code = input<string>();
  protected readonly locked = computed(() => !!this.code()?.trim());
  /** The link names an academy that does not exist. */
  protected readonly invalidLink = signal(false);

  protected academyCode = '';
  protected email = '';
  protected password = '';
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  /** The academy the typed code belongs to, so staff see their own logo before signing in. */
  protected readonly academy = signal<PublicAcademy | null>(null);
  private lookedUp = '';

  ngOnInit(): void {
    // /login starts empty; only an academy's own link (/login/<code>) fills the code in.
    this.academyCode = this.locked() ? this.code()!.trim().toLowerCase() : '';
    this.lookUpAcademy();
  }

  protected lookUpAcademy(): void {
    const code = this.academyCode.trim().toLowerCase();
    if (code === this.lookedUp) return;
    this.lookedUp = code;
    if (!code) {
      this.academy.set(null);
      return;
    }
    this.api.get<PublicAcademy>(`public/academies/${encodeURIComponent(code)}`).subscribe({
      next: a => this.academy.set(this.lookedUp === code ? a : this.academy()),
      // On the general page an unknown code is reported when signing in; on a link it means the link is wrong.
      error: e => {
        this.academy.set(null);
        if (this.locked() && e?.status === 404) this.invalidLink.set(true);
      },
    });
  }

  protected async submit(): Promise<void> {
    if (!this.email.trim() || !this.password) {
      this.error.set('Enter your email and password.');
      return;
    }
    this.busy.set(true);
    this.error.set('');
    try {
      await this.auth.login(this.academyCode, this.email, this.password);
      // Back to the page that asked for sign-in (e.g. the phone remote's QR code); only paths inside the app.
      const next = new URLSearchParams(location.search).get('next');
      await this.router.navigateByUrl(next && /^\/(present|remote)\//.test(next) ? next : this.auth.homeUrl());
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}

@Component({
  selector: 'app-forgot-password',
  imports: [FormsModule, RouterLink],
  template: `
    <div class="login-page single">
      <form class="login-card" (ngSubmit)="submit()">
        <h2>Reset your password</h2>
        @if (sent()) {
          <div class="success">If that account exists, a reset link is on its way. It works once and expires in 60 minutes.</div>
        } @else {
          <p>Enter your academy code and email. We will send a link to choose a new password.</p>
          @if (error()) {
            <div class="alert" role="alert">{{ error() }}</div>
          }
          <label for="code">Academy code</label>
          <input id="code" name="code" [(ngModel)]="academyCode" autocapitalize="none" />
          <label for="email">Email address</label>
          <input id="email" name="email" type="email" [(ngModel)]="email" required />
          <button type="submit" class="primary wide" [disabled]="busy()">{{ busy() ? 'Sending…' : 'Send reset link' }}</button>
        }
        <div class="private-note"><a class="text-button" [routerLink]="academy() ? '/login/' + academy() : '/login'">← Back to sign in</a></div>
      </form>
    </div>
  `,
})
export class ForgotPasswordComponent implements OnInit {
  private readonly api = inject(Api);
  /** ?academy= from an academy's login link, so the code stays filled in. */
  readonly academy = input<string>();
  protected academyCode = '';

  ngOnInit(): void {
    this.academyCode = this.academy()?.trim().toLowerCase() ?? '';
  }
  protected email = '';
  protected readonly busy = signal(false);
  protected readonly sent = signal(false);
  protected readonly error = signal('');

  protected submit(): void {
    if (!this.email.trim()) {
      this.error.set('Enter your email address.');
      return;
    }
    this.busy.set(true);
    this.api.post('auth/forgot-password', { academyCode: this.academyCode.trim() || null, email: this.email }).subscribe({
      next: () => this.sent.set(true),
      error: error => {
        this.error.set(errorMessage(error));
        this.busy.set(false);
      },
    });
  }
}

@Component({
  selector: 'app-reset-password',
  imports: [FormsModule, RouterLink, PasswordToggleDirective],
  template: `
    <div class="login-page single">
      <form class="login-card" (ngSubmit)="submit()">
        <h2>Choose a new password</h2>
        @if (done()) {
          <div class="success">Your password has been changed.</div>
          @if (external()) {
            <p>Sign in from your academy's website: click <b>Login</b> there.</p>
            <a class="primary wide" [href]="signInUrl()">Go to your academy's website →</a>
          } @else {
            <a class="primary wide" [routerLink]="signInUrl()">Go to sign in →</a>
          }
        } @else {
          @if (error()) {
            <div class="alert" role="alert">{{ error() }}</div>
          }
          <label for="password">New password (at least 5 characters)</label>
          <input id="password" name="password" type="password" [(ngModel)]="password" autocomplete="new-password" required />
          <label for="confirm">Repeat the new password</label>
          <input id="confirm" name="confirm" type="password" [(ngModel)]="confirm" autocomplete="new-password" required />
          <button type="submit" class="primary wide" [disabled]="busy()">{{ busy() ? 'Saving…' : 'Change password' }}</button>
        }
      </form>
    </div>
  `,
})
export class ResetPasswordComponent {
  private readonly api = inject(Api);
  /** Bound from the ?token= query parameter in the emailed link. */
  readonly token = input('');
  protected password = '';
  protected confirm = '';
  protected readonly busy = signal(false);
  protected readonly done = signal(false);
  protected readonly error = signal('');
  /** Where to sign in next, from the server: the academy's website, its own login link, or the general page. */
  protected readonly signInUrl = signal('/login');
  protected readonly external = computed(() => /^https?:\/\//i.test(this.signInUrl()));

  protected submit(): void {
    if (this.password.length < MIN_PASSWORD) return this.error.set('Password must contain at least 5 characters.');
    if (this.password !== this.confirm) return this.error.set('The two passwords do not match.');

    this.busy.set(true);
    this.api.post<{ signInUrl?: string }>('auth/reset-password', { token: this.token(), password: this.password }).subscribe({
      next: r => {
        const url = r?.signInUrl ?? '';
        if (url.startsWith('/') || /^https?:\/\//i.test(url)) this.signInUrl.set(url);
        this.done.set(true);
      },
      error: error => {
        this.error.set(errorMessage(error));
        this.busy.set(false);
      },
    });
  }
}

/** Shown to academy users who cannot fix a lapsed subscription themselves. */
@Component({
  selector: 'app-locked',
  template: `
    <div class="login-page single">
      <section class="login-card">
        <h2>Access is paused</h2>
        <p>{{ auth.access()?.reason ?? 'This academy does not have an active subscription.' }}</p>
        <p>Please ask your academy's Super Admin to sort out the subscription. Your data is safe.</p>
        <button type="button" class="secondary wide" (click)="signOut()">Sign out</button>
      </section>
    </div>
  `,
})
export class LockedComponent {
  protected readonly auth = inject(AuthService);
  private readonly router = inject(Router);

  protected async signOut(): Promise<void> {
    await this.router.navigateByUrl(await this.auth.logout());
  }
}
