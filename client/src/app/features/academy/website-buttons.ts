import { Component, computed, effect, inject, signal } from '@angular/core';
import QRCode from 'qrcode';
import { Api } from '../../core/api';
import { AuthService } from '../../core/auth.service';
import { AdmissionSettings, Permission } from '../../core/models';

interface WebsiteButton {
  key: 'login' | 'apply';
  title: string;
  help: string;
  label: string;
  url: string;
  note: string;
}

/**
 * Links and button code for the academy's own website: Login opens its sign-in page with the academy code filled in
 * and locked (/login/<code>), Apply now opens its admission form (/apply/<code>). Plain links, so they take the
 * website's own look; nothing of ours runs on the academy's site.
 */
@Component({
  selector: 'app-website-buttons',
  template: `
    <div class="surface-title"><h2>Buttons for your website</h2></div>
    <p class="muted">Add these next to your website's own buttons, such as Enquire now. Each opens Ojas in a new tab with your academy already chosen.</p>
    @if (error()) {
      <div class="alert" role="alert">{{ error() }}</div>
    }
    @for (b of buttons(); track b.key) {
      <div class="share-card web-button">
        <div class="share-qr">
          @if (qr()[b.key]; as src) {
            <img [src]="src" [alt]="'QR code for the ' + b.title" />
            <a class="text-button" [href]="src" [download]="code() + '-' + b.key + '-qr.png'">Download QR</a>
          }
        </div>
        <div class="share-body">
          <h2>{{ b.title }}</h2>
          <p class="muted">{{ b.help }}</p>
          @if (b.note) {
            <p class="helper warn-text">{{ b.note }}</p>
          }
          <label [for]="b.key + '-link'">Link</label>
          <div class="link-box">
            <input [id]="b.key + '-link'" [value]="b.url" readonly (focus)="$any($event.target).select()" />
            <button type="button" class="secondary" (click)="copy(b.key + '-link', b.url)">{{ copied() === b.key + '-link' ? 'Copied ✓' : 'Copy link' }}</button>
          </div>
          <label [for]="b.key + '-code'">Button code</label>
          <p class="helper">For whoever looks after your website. It takes your website's own button style: change <code>class="btn"</code> to the class your buttons use. Website builders (Wix, WordPress, Hostinger) only need the link above, with "open in a new tab".</p>
          <div class="link-box">
            <input [id]="b.key + '-code'" [value]="html(b)" readonly (focus)="$any($event.target).select()" />
            <button type="button" class="secondary" (click)="copy(b.key + '-code', html(b))">{{ copied() === b.key + '-code' ? 'Copied ✓' : 'Copy code' }}</button>
          </div>
          <div class="button-row tight">
            <a class="secondary button-link" [href]="b.url" target="_blank" rel="noopener">Try it ↗</a>
          </div>
        </div>
      </div>
    }
  `,
})
export class WebsiteButtonsComponent {
  private readonly api = inject(Api);
  private readonly auth = inject(AuthService);

  protected readonly code = computed(() => this.auth.tenant()?.code ?? '');
  /** Whether the admission form takes applications; null when this user cannot see the setting. */
  private readonly admissionsOpen = signal<boolean | null>(null);
  /** The website's public address from the server, so links never carry another address the app happens to be open on. */
  private readonly baseUrl = signal('');
  protected readonly qr = signal<Partial<Record<WebsiteButton['key'], string>>>({});
  protected readonly copied = signal('');
  protected readonly error = signal('');

  protected readonly buttons = computed<WebsiteButton[]>(() => {
    const code = encodeURIComponent(this.code());
    const origin = this.baseUrl();
    if (!code || !origin) return [];
    return [
      {
        key: 'login', title: 'Login button', label: 'Login',
        help: 'Staff, faculty and students sign in here. Your academy code is filled in for them and cannot be changed on that page.',
        url: `${origin}/login/${code}`, note: '',
      },
      {
        key: 'apply', title: 'Apply now button', label: 'Apply now',
        help: 'New students fill in your admission form, no sign-in needed. Nobody becomes a student until you approve the application on the Admissions page.',
        url: `${origin}/apply/${code}`,
        note: this.admissionsOpen() === false ? 'Admissions are switched off, so the form says it is closed. Switch them on in Students → Admissions.' : '',
      },
    ];
  });

  constructor() {
    this.api.get<{ baseUrl: string }>('auth/site').subscribe({
      next: s => this.baseUrl.set((s.baseUrl || window.location.origin).replace(/\/+$/, '')),
      error: () => this.baseUrl.set(window.location.origin),
    });
    if (this.auth.can(Permission.AdmissionsManage)) {
      this.api.get<AdmissionSettings>('admissions/settings').subscribe({ next: s => this.admissionsOpen.set(s.open) });
    }
    effect(() => {
      const buttons = this.buttons();
      void Promise.all(buttons.map(async b => [b.key, await QRCode.toDataURL(b.url, { width: 480, margin: 1, errorCorrectionLevel: 'M' })] as const))
        .then(pairs => this.qr.set(Object.fromEntries(pairs)));
    });
  }

  protected html(b: WebsiteButton): string {
    return `<a href="${b.url}" target="_blank" rel="noopener" class="btn">${b.label}</a>`;
  }

  protected async copy(key: string, text: string): Promise<void> {
    try {
      await navigator.clipboard.writeText(text);
      this.error.set('');
      this.copied.set(key);
      setTimeout(() => this.copied.set(this.copied() === key ? '' : this.copied()), 2000);
    } catch {
      this.error.set('Copy did not work in this browser. Select the text and copy it by hand.');
    }
  }
}
