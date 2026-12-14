/**
 * The Android and iOS apps (folder `mobile/`) are a thin native shell that opens this same website, so every login and every
 * screen works in them unchanged. This file is the website's side of that shell and does nothing in a normal browser.
 *
 * A phone's web view cannot download files, print, or know what the hardware back button should do, so inside the app:
 * - every file link (`<a download>`, a generated file, or a link to `/api/...` such as an Excel export or a bill photo)
 *   is fetched, saved to the app's cache and handed to the phone's share sheet (save to Files, open in Excel, WhatsApp...);
 * - `window.print()` opens the phone's print dialog (which can also save as PDF);
 * - the back button closes an open dialog or menu first, then goes back, and leaves the app on the first screen;
 * - notifications pop up on the phone (once the app is built with push set up: see mobile/README.md), and tapping one
 *   opens its page;
 * - the public home page is skipped: the app opens on the sign-in page.
 *
 * The shell adds `<AppName>Mobile/<version>` to the user agent, so the app is recognised before its native bridge loads.
 */

/** The parts of Capacitor's injected bridge (window.Capacitor) that are used here. */
interface NativeBridge {
  isNativePlatform?: () => boolean;
  getPlatform?: () => string;
  Plugins: Record<string, any>;
}

const APP_AGENT = /\b(Ojas|SchoolFlow)Mobile\/[\d.]+/;

/** True inside the Android or iOS app. */
export function isNativeApp(): boolean {
  return typeof navigator !== 'undefined' && APP_AGENT.test(navigator.userAgent);
}

function bridge(): NativeBridge | null {
  const cap = (window as unknown as { Capacitor?: NativeBridge }).Capacitor;
  return cap?.Plugins ? cap : null;
}

/** The bridge is injected while the page loads; wait for it briefly. */
async function plugins(): Promise<Record<string, any>> {
  for (let i = 0; i < 50; i++) {
    const cap = bridge();
    if (cap) return cap.Plugins;
    await new Promise(resolve => setTimeout(resolve, 100));
  }
  throw new Error('The app is not ready yet. Please try again.');
}

/** Short progress messages ('' clears); errors are shown with the phone's own alert. */
type Notifier = (message: string) => void;

/** Call before the Angular app starts. */
export function startNativeApp(notify: Notifier): void {
  if (!isNativeApp()) return;
  const platform = /iPhone|iPad|iPod/.test(navigator.userAgent) ? 'ios' : 'android';
  document.documentElement.classList.add('native-app', `native-${platform}`);

  // Open on the sign-in page, not the marketing home page. A signed-in user is sent on to their own home by the login guard.
  if (location.pathname === '/' || location.pathname === '') history.replaceState(null, '', '/login');

  // Links the user taps.
  document.addEventListener('click', event => {
    const link = (event.target as Element | null)?.closest?.('a');
    if (!link || !isFileLink(link)) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    void saveAndShare(link, notify);
  }, true);

  // Links created by code and clicked at once (Teaching Studio's PowerPoint and PDF, QR code images...).
  const click = HTMLAnchorElement.prototype.click;
  HTMLAnchorElement.prototype.click = function (this: HTMLAnchorElement) {
    if (isFileLink(this)) { void saveAndShare(this, notify); return; }
    click.call(this);
  };

  window.print = () => {
    plugins()
      .then(p => p['AppPrint']?.print({ name: document.title || 'Document' }) ?? Promise.reject(new Error('Printing is not available in this version of the app.')))
      .catch((error: Error) => alert(error.message));
  };

  // Back: close an open dialog, else go back a page, else go to this login's home page, and leave the app from there.
  void plugins().then(p => p['App']?.addListener('backButton', () => {
    const close = Array.from(document.querySelectorAll<HTMLButtonElement>('.modal-backdrop .modal-header button[aria-label="Close"]')).pop();
    if (close) { close.click(); return; }
    const menu = document.querySelector<HTMLButtonElement>('.bell-panel [data-menu-close], .menu-open [data-menu-close], .nav-open [data-menu-close]');
    if (menu) { menu.click(); return; }
    const home = homeOf(location.pathname);
    if (location.pathname === home) { p['App'].exitApp(); return; }
    const before = location.href;
    history.back();
    // Nothing to go back to (the app was opened on this page): go home instead.
    setTimeout(() => { if (location.href === before) location.assign(home); }, 400);
  })).catch(() => undefined);
}

/** The first page of each kind of login; the back button leaves the app from here. */
function homeOf(path: string): string {
  const root = path.split('/')[1] ?? '';
  if (root === 'app') return '/app/dashboard';
  if (root === 'student' || root === 'teacher' || root === 'platform') return '/' + root;
  if (root === 'login') return path.replace(/\/+$/, '');
  return '/login';
}

function isFileLink(link: HTMLAnchorElement): boolean {
  if (!link.href) return false;
  if (link.hasAttribute('download')) return true;
  const url = new URL(link.href, location.href);
  if (url.protocol === 'blob:' || url.protocol === 'data:') return true;
  // Pages are routes; a link straight to the API is always a file (export, bill photo, receipt PDF).
  return url.origin === location.origin && url.pathname.startsWith('/api/');
}

async function saveAndShare(link: HTMLAnchorElement, notify: Notifier): Promise<void> {
  try {
    notify('Preparing the file…');
    const response = await fetch(link.href, { credentials: 'include' });
    if (!response.ok) throw new Error(response.status === 403 ? 'You do not have permission to open this file.' : 'The file could not be downloaded.');
    const blob = await response.blob();
    const name = safeName(link.getAttribute('download') || fileNameFrom(response) || lastSegment(link.href), blob.type);
    const p = await plugins();
    const written = await p['Filesystem'].writeFile({ path: name, data: await base64(blob), directory: 'CACHE' });
    notify('');
    await p['Share'].share({ title: name, url: written.uri, dialogTitle: 'Save or open ' + name });
  } catch (error) {
    // Closing the share sheet without choosing an app is not an error.
    const message = error instanceof Error ? error.message : String(error);
    notify('');
    if (!/cancel/i.test(message)) alert(message || 'The file could not be opened.');
  }
}

function fileNameFrom(response: Response): string {
  const header = response.headers.get('content-disposition') ?? '';
  const star = /filename\*=UTF-8''([^;]+)/i.exec(header);
  if (star) return decodeURIComponent(star[1]);
  return /filename="?([^";]+)"?/i.exec(header)?.[1] ?? '';
}

function lastSegment(href: string): string {
  try { return decodeURIComponent(new URL(href).pathname.split('/').filter(Boolean).pop() ?? ''); } catch { return ''; }
}

const EXTENSIONS: Record<string, string> = {
  'application/pdf': '.pdf', 'image/png': '.png', 'image/jpeg': '.jpg', 'image/webp': '.webp', 'text/csv': '.csv',
  'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet': '.xlsx',
  'application/vnd.openxmlformats-officedocument.presentationml.presentation': '.pptx',
};

function safeName(name: string, type: string): string {
  let clean = name.replace(/[\\/:*?"<>|]+/g, ' ').trim() || 'file';
  const extension = EXTENSIONS[type.split(';')[0]];
  if (extension && !/\.[a-z0-9]{2,5}$/i.test(clean)) clean += extension;
  return clean;
}

function base64(blob: Blob): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).split(',')[1] ?? '');
    reader.onerror = () => reject(new Error('The file could not be read.'));
    reader.readAsDataURL(blob);
  });
}

export interface PushHooks {
  /** The phone's push address, to send to the server for the signed-in login. */
  registered(token: string, platform: string): void;
  /** A notification arrived while the app was open. */
  received(title: string): void;
  /** The user tapped a notification. */
  opened(link: string | null, studentId: string | null): void;
}

let pushHooks: PushHooks | null = null;
let pushListening = false;
let pushToken = '';

/** The phone's push address once registered (removed from the login at sign-out). */
export function currentPushToken(): string {
  return pushToken;
}

/**
 * Asks permission to show notifications and registers this phone for them. Called after each sign-in. Does nothing in a
 * browser, in an app built before push existed, or in an Android build without its Firebase file (see mobile/README.md).
 */
export async function enablePush(hooks: PushHooks): Promise<void> {
  pushHooks = hooks;
  const p = await plugins();
  const push = p['PushNotifications'];
  if (!push) return;
  const ready = await p['AppPrint']?.pushReady?.().then((r: { ready: boolean }) => r.ready).catch(() => false);
  if (!ready) return;
  const platform = bridge()?.getPlatform?.() ?? 'android';
  if (!pushListening) {
    pushListening = true;
    await push.addListener('registration', (t: { value: string }) => { pushToken = t.value; pushHooks?.registered(t.value, platform); });
    await push.addListener('registrationError', (e: unknown) => console.warn('Push registration failed', e));
    await push.addListener('pushNotificationReceived', (n: { title?: string }) => pushHooks?.received(n.title ?? ''));
    await push.addListener('pushNotificationActionPerformed', (a: { notification?: { data?: Record<string, string> } }) => {
      const data = a.notification?.data ?? {};
      pushHooks?.opened(data['link'] ?? null, data['studentId'] ?? null);
    });
  }
  let permission = await push.checkPermissions();
  if (permission.receive === 'prompt' || permission.receive === 'prompt-with-rationale') permission = await push.requestPermissions();
  if (permission.receive === 'granted') await push.register();
}
