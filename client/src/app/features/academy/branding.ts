import { LocationSettingsComponent } from './location-settings';
import { WebsiteButtonsComponent } from './website-buttons';
import { Component, effect, inject, input, output, signal } from '@angular/core';
import { Api, Notify, errorMessage } from '../../core/api';
import { AuthService } from '../../core/auth.service';
import { Branding } from '../../core/models';
import { UI, readLogo } from '../../shared/ui';

/**
 * Logo and tagline editor. The Super Admin uses it for their own academy (`branding`);
 * the platform owner uses it from an academy's page (`platform/tenants/{id}/branding`).
 */
@Component({
  selector: 'app-branding-editor',
  imports: [UI],
  template: `
    @if (error()) {
      <div class="alert" role="alert">{{ error() }}</div>
    }
    @if (branding(); as b) {
      <div class="branding-editor">
        <div class="branding-preview" aria-label="Preview">
          <app-brand-mark [name]="b.name" [logoUrl]="b.logoUrl" />
          <div>
            <strong>{{ b.name }}</strong>
            @if (tagline.trim()) {
              <small>{{ tagline.trim() }}</small>
            }
          </div>
        </div>

        <div>
          <label>Logo</label>
          <p class="helper">Shown beside the academy name for everyone who signs in, on the browser tab, the admission form and Teaching Studio slides, on every plan. A square PNG or JPEG works best; it is resized automatically.</p>
          <div class="button-row tight">
            <label class="secondary file-button">
              {{ b.logoUrl ? 'Replace logo' : 'Upload logo' }}
              <input type="file" accept="image/png,image/jpeg,image/webp" (change)="upload($event)" [disabled]="busy()" />
            </label>
            @if (b.logoUrl) {
              <button type="button" class="secondary danger-text" (click)="removeLogo()" [disabled]="busy()">Remove logo</button>
            }
          </div>
        </div>

        <div>
          <label for="tagline">Tagline</label>
          <input id="tagline" [(ngModel)]="tagline" maxlength="120" placeholder="e.g. Excellence in coaching since 2010" />
          <p class="helper">Appears under the academy name. Leave it empty to show only the name.</p>
          <button type="button" class="primary" (click)="saveTagline()" [disabled]="busy() || tagline.trim() === b.tagline">Save tagline</button>
        </div>
      </div>

      <div class="email-identity">
        <h3 class="section-title">Academy website</h3>
        <p class="helper">
          When this is filled in, account emails (new accounts and password resets) tell staff, faculty and students to sign in
          from this website by clicking its <b>Login</b> button, so they get used to starting there.
          Add the Login button to the website first (see <b>Buttons for your website</b>), then save the address here.
        </p>
        <div class="two-fields">
          <div>
            <label for="websiteUrl">Website address</label>
            <input id="websiteUrl" type="url" [(ngModel)]="websiteUrl" maxlength="300" placeholder="e.g. https://youracademy.com" />
          </div>
          <div class="align-end">
            @if (b.websiteUrl) {
              <a class="secondary button-link" [href]="b.websiteUrl" target="_blank" rel="noopener">Open website ↗</a>
            }
          </div>
        </div>
        <p class="helper">
          @if (websiteUrl.trim()) {
            Emails will say: <b>Sign in from your academy's website: {{ websiteUrl.trim() }} (click Login there)</b>
          } @else {
            Without a website, emails give your academy's own login link, with the academy code already filled in.
          }
        </p>
        <div class="button-row">
          <button type="button" class="primary" (click)="saveWebsite()" [disabled]="busy() || websiteUrl.trim() === b.websiteUrl">Save website</button>
        </div>
      </div>

      <div class="email-identity">
        <h3 class="section-title">Slides and PDFs</h3>
        <p class="helper">
          Printed in the footer of every Teaching Studio slide and PDF after the academy's name, like
          <b>{{ footerPreview() }}</b>. Leave a field blank to leave it out.
        </p>
        <div class="two-fields">
          <div>
            <label for="shortAddress">Short address</label>
            <input id="shortAddress" [(ngModel)]="shortAddress" maxlength="80" placeholder="e.g. Dahisar East" />
          </div>
          <div>
            <label for="publicPhone">Phone number</label>
            <input id="publicPhone" type="tel" [(ngModel)]="publicPhone" maxlength="32" placeholder="e.g. 98200 12345" />
          </div>
        </div>
        <div class="button-row">
          <button type="button" class="primary" (click)="saveContact()"
            [disabled]="busy() || (shortAddress.trim() === b.shortAddress && publicPhone.trim() === b.publicPhone)">Save address and phone</button>
        </div>
      </div>

      <div class="email-identity">
        <h3 class="section-title">Emails</h3>
        <p class="helper">
          Fee reminders, receipts and other emails to students show this name as the sender, and replies go to this address.
          They are sent from the platform's verified email address, so they reach inboxes reliably.
        </p>
        <div class="two-fields">
          <div>
            <label for="senderName">Sender name</label>
            <input id="senderName" [(ngModel)]="senderName" maxlength="80" [placeholder]="b.name" />
          </div>
          <div>
            <label for="replyTo">Replies go to</label>
            <input id="replyTo" type="email" [(ngModel)]="replyTo" maxlength="240" placeholder="e.g. office@youracademy.com" />
          </div>
        </div>
        <p class="helper">A parent sees: <b>{{ senderName.trim() || b.name }}</b>{{ replyTo.trim() ? ' — and pressing Reply writes to ' + replyTo.trim() : ' — replies are not delivered until you add an address' }}.</p>
        <div class="button-row">
          <button type="button" class="primary" (click)="saveEmail()" [disabled]="busy()">Save email settings</button>
        </div>
        <div class="two-fields gap-top">
          <div>
            <label for="testTo">Send a test email to</label>
            <input id="testTo" type="email" [(ngModel)]="testTo" placeholder="you@example.com" />
          </div>
          <div class="align-end">
            <button type="button" class="secondary" (click)="sendTest()" [disabled]="busy() || !testTo.trim()">✉ Send test email</button>
          </div>
        </div>
      </div>
    } @else if (!error()) {
      <app-skeleton kind="form" [count]="4" />
    }
  `,
})
export class BrandingEditorComponent {
  private readonly api = inject(Api);
  private readonly notify = inject(Notify);

  /** API path of the branding resource. */
  readonly endpoint = input.required<string>();
  /** Fired after any change, so the page can refresh what depends on it. */
  readonly changed = output<void>();

  protected readonly branding = signal<Branding | null>(null);
  protected readonly error = signal('');
  protected readonly busy = signal(false);
  protected tagline = '';
  protected senderName = '';
  protected replyTo = '';
  protected websiteUrl = '';
  protected shortAddress = '';
  protected publicPhone = '';
  protected testTo = inject(AuthService).user()?.email ?? '';

  constructor() {
    effect(() => this.load(this.endpoint()));
  }

  private load(endpoint = this.endpoint()): void {
    this.api.get<Branding>(endpoint).subscribe({
      next: b => {
        this.branding.set(b);
        this.tagline = b.tagline;
        this.senderName = b.emailSenderName ?? '';
        this.replyTo = b.replyToEmail ?? '';
        this.websiteUrl = b.websiteUrl ?? '';
        this.shortAddress = b.shortAddress ?? '';
        this.publicPhone = b.publicPhone ?? '';
      },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  private run(request: ReturnType<Api['put']>, message: string): void {
    this.busy.set(true);
    this.error.set('');
    request.subscribe({
      next: () => {
        this.busy.set(false);
        this.notify.success(message);
        this.load();
        this.changed.emit();
      },
      error: e => {
        this.busy.set(false);
        this.error.set(errorMessage(e));
      },
    });
  }

  protected async upload(event: Event): Promise<void> {
    const inputElement = event.target as HTMLInputElement;
    const file = inputElement.files?.[0];
    inputElement.value = '';
    if (!file) return;
    try {
      const dataUrl = await readLogo(file);
      this.run(this.api.put(`${this.endpoint()}/logo`, { dataUrl }), 'Logo updated');
    } catch (e) {
      this.error.set((e as Error).message);
    }
  }

  protected removeLogo(): void {
    this.run(this.api.delete(`${this.endpoint()}/logo`), 'Logo removed');
  }

  protected saveEmail(): void {
    this.run(this.api.put(`${this.endpoint()}/email`, { senderName: this.senderName.trim(), replyTo: this.replyTo.trim() }), 'Email settings saved');
  }

  protected saveWebsite(): void {
    const url = this.websiteUrl.trim();
    this.run(this.api.put(`${this.endpoint()}/website`, { url }), url ? 'Website saved' : 'Website removed');
  }

  protected saveContact(): void {
    this.run(this.api.put(`${this.endpoint()}/contact`, { address: this.shortAddress.trim(), phone: this.publicPhone.trim() }),
      'Address and phone saved. They appear on slides the next time the page is opened.');
  }

  protected footerPreview(): string {
    return [this.branding()?.name || 'Academy name', this.shortAddress.trim(), this.publicPhone.trim()].filter(Boolean).join('  |  ');
  }

  protected sendTest(): void {
    this.busy.set(true);
    this.error.set('');
    this.api.post<{ from: string; replyTo: string | null }>(`${this.endpoint()}/test-email`, { to: this.testTo.trim() }).subscribe({
      next: r => {
        this.busy.set(false);
        this.notify.success(`Test email sent as "${r.from}" to ${this.testTo.trim()}. Check the inbox (and spam folder).`);
      },
      error: e => {
        this.busy.set(false);
        this.error.set(errorMessage(e));
      },
    });
  }

  protected saveTagline(): void {
    this.run(this.api.put(this.endpoint(), { tagline: this.tagline.trim() }), 'Tagline saved');
  }
}

/** The Super Admin's "Academy profile" page. */
@Component({
  selector: 'app-branding-page',
  imports: [BrandingEditorComponent, LocationSettingsComponent, WebsiteButtonsComponent],
  template: `
    <div class="page-header">
      <div>
        <div class="page-kicker">ACADEMY WORKSPACE</div>
        <h1>Academy profile</h1>
        <p>How your academy appears to staff, students and parents.</p>
      </div>
    </div>
    <section class="surface">
      <app-branding-editor endpoint="branding" (changed)="auth.refresh()" />
    </section>
    <section class="surface gap-top">
      <app-website-buttons />
    </section>
    <section class="surface gap-top">
      <app-location-settings />
    </section>
  `,
})
export class BrandingPageComponent {
  protected readonly auth = inject(AuthService);
}
