// Copies the landing page's demo pages (marketing/web) into the Cloudflare Pages build at /media, where the
// server serves them when it hosts the website itself.
import { cpSync, existsSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const from = fileURLToPath(new URL('../../marketing/web/', import.meta.url));
const to = fileURLToPath(new URL('../dist/academy-web/browser/media/', import.meta.url));
if (!existsSync(from)) throw new Error(`Missing ${from}`);
cpSync(from, to, { recursive: true });
console.log(`Copied marketing pages to ${to}`);
