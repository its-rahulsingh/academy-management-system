import { EnvironmentInjector, createComponent } from '@angular/core';
import { InkMap, paintStroke } from './teaching-ink';
import { SlideDeck, answerShown, slideLabel } from './teaching-model';
import { TeachingSlideComponent } from './teaching-slide';

/** Page image size in pixels (16:9, sharp enough to print on A4 landscape). */
const PX_W = 1600;
const PX_H = 900;
/** PDF page size in points: PowerPoint's 13.333 × 7.5 inch widescreen. */
const PT_W = 960;
const PT_H = 540;
const JPEG_QUALITY = 0.86;

export interface PdfOptions {
  academy: { name: string; logoUrl: string | null };
  /** Needed to draw the slides with the same component the screen uses. */
  injector: EnvironmentInjector;
  fileName: string;
  /** A class's writing to draw on the slides (presenter slide number: 0 is the cover). */
  ink?: InkMap | null;
  /**
   * Include the answers: show-on-click answers are printed on their slides (unless a class wrote on that slide,
   * so the writing stays where it was), and the rest are listed on pages at the end.
   */
  answers?: boolean;
  onProgress?: (done: number, total: number) => void;
}

/**
 * Builds a PDF of the deck in the browser and downloads it. Each page is the slide exactly as it looks on screen
 * (the real slide component is laid out off-screen and painted from its measured layout), so a class's writing
 * lands on the same spot as on the board. Pages are JPEG pictures; no PDF library is needed.
 */
export async function downloadPdf(deck: SlideDeck, options: PdfOptions): Promise<void> {
  await document.fonts?.ready;
  const host = document.createElement('div');
  host.setAttribute('aria-hidden', 'true');
  host.style.cssText = `position:fixed;left:-${PX_W * 4}px;top:0;width:${PX_W}px;pointer-events:none;`;
  const mount = document.createElement('div');
  host.appendChild(mount);
  document.body.appendChild(host);
  const ref = createComponent(TeachingSlideComponent, { environmentInjector: options.injector, hostElement: mount });
  ref.setInput('deck', deck);
  ref.setInput('academyName', options.academy.name);
  ref.setInput('logoUrl', options.academy.logoUrl);
  ref.setInput('flat', true);

  const pages: Uint8Array[] = [];
  const total = deck.slides.length + 1;
  /** Slides whose answer is already printed on them. */
  const onSlide = new Set<number>();
  try {
    for (let i = -1; i < deck.slides.length; i++) {
      const s = deck.slides[i];
      const revealed = !!options.answers && !options.ink?.[String(i + 1)]?.length;
      if (s && answerShown(s, revealed)) onSlide.add(i);
      ref.setInput('index', i);
      ref.setInput('revealed', revealed);
      ref.changeDetectorRef.detectChanges();
      await imagesReady(mount);
      const slide = mount.querySelector<HTMLElement>('.ts-slide');
      if (!slide) continue;
      const canvas = paintElement(slide);
      const strokes = options.ink?.[String(i + 1)];
      if (strokes?.length) {
        const layer = makeCanvas();
        const ctx = layer.getContext('2d')!;
        for (const s of strokes) paintStroke(ctx, s, PX_W, PX_H);
        canvas.getContext('2d')!.drawImage(layer, 0, 0);
      }
      pages.push(await jpeg(canvas));
      options.onProgress?.(i + 2, total);
      // Let the page breathe between slides on long decks.
      await new Promise(r => setTimeout(r));
    }
    if (options.answers) for (const page of answerPages(deck, options.academy.name, onSlide)) pages.push(await jpeg(page));
  } finally {
    ref.destroy();
    host.remove();
  }
  save(buildPdf(pages, deck.title, options.academy.name), options.fileName);
}

/** A file name without characters Windows or phones refuse. */
export function pdfName(...parts: string[]): string {
  return parts.filter(Boolean).join(' - ').replace(/[\\/:*?"<>|]+/g, ' ').replace(/\s+/g, ' ').trim().slice(0, 120) + '.pdf';
}

function makeCanvas(): HTMLCanvasElement {
  const canvas = document.createElement('canvas');
  canvas.width = PX_W;
  canvas.height = PX_H;
  return canvas;
}

async function imagesReady(root: HTMLElement): Promise<void> {
  await Promise.all(Array.from(root.querySelectorAll('img')).map(img => (img.complete ? Promise.resolve() : img.decode().catch(() => undefined))));
}

// ---- painting a laid-out slide onto a canvas ----

const transparent = (color: string) => !color || color === 'transparent' || /rgba\(.*,\s*0\)$/.test(color);

/**
 * Paints an element and its children from their computed styles: backgrounds, borders (solid or dashed),
 * rounded corners, pictures and text. Each word is drawn where the browser placed it, so line breaks match the screen.
 * This covers what slides use; it is not a general HTML renderer.
 */
function paintElement(root: HTMLElement): HTMLCanvasElement {
  const canvas = makeCanvas();
  const ctx = canvas.getContext('2d')!;
  const origin = root.getBoundingClientRect();
  const scale = PX_W / origin.width;
  ctx.scale(scale, scale);
  const box = (r: DOMRect) => ({ x: r.left - origin.left, y: r.top - origin.top, w: r.width, h: r.height });

  const walk = (el: Element, alpha: number) => {
    const cs = getComputedStyle(el);
    if (cs.display === 'none' || cs.visibility === 'hidden') return;
    const opacity = alpha * Number(cs.opacity || 1);
    const b = box(el.getBoundingClientRect());
    const radius = parseFloat(cs.borderTopLeftRadius) || 0;
    ctx.save();
    ctx.globalAlpha = opacity;

    if (!transparent(cs.backgroundColor)) {
      ctx.fillStyle = cs.backgroundColor;
      ctx.beginPath();
      ctx.roundRect(b.x, b.y, b.w, b.h, radius);
      ctx.fill();
    }
    paintBorders(ctx, cs, b, radius);
    if (el instanceof HTMLImageElement && el.naturalWidth) {
      const fit = Math.min(b.w / el.naturalWidth, b.h / el.naturalHeight);
      const w = el.naturalWidth * fit;
      const h = el.naturalHeight * fit;
      ctx.drawImage(el, b.x + (b.w - w) / 2, b.y + (b.h - h) / 2, w, h);
    }

    if (cs.overflow !== 'visible') {
      ctx.beginPath();
      ctx.roundRect(b.x, b.y, b.w, b.h, radius);
      ctx.clip();
    }
    ctx.globalAlpha = 1;
    for (const child of Array.from(el.childNodes)) {
      if (child.nodeType === Node.TEXT_NODE) paintText(ctx, child as Text, cs, opacity, origin);
      else if (child.nodeType === Node.ELEMENT_NODE) walk(child as Element, opacity);
    }
    ctx.restore();
  };
  walk(root, 1);
  return canvas;
}

function paintBorders(ctx: CanvasRenderingContext2D, cs: CSSStyleDeclaration, b: { x: number; y: number; w: number; h: number }, radius: number): void {
  const sides = (['Top', 'Right', 'Bottom', 'Left'] as const).map(side => ({
    side,
    width: parseFloat(cs.getPropertyValue(`border-${side.toLowerCase()}-width`)) || 0,
    style: cs.getPropertyValue(`border-${side.toLowerCase()}-style`),
    color: cs.getPropertyValue(`border-${side.toLowerCase()}-color`),
  }));
  const visible = sides.filter(s => s.width > 0 && s.style !== 'none' && !transparent(s.color));
  if (!visible.length) return;
  const same = visible.length === 4 && visible.every(s => s.width === visible[0].width && s.style === visible[0].style && s.color === visible[0].color);
  if (same) {
    const { width, style, color } = visible[0];
    ctx.save();
    ctx.strokeStyle = color;
    ctx.lineWidth = width;
    if (style === 'dashed') ctx.setLineDash([width * 4, width * 3]);
    if (style === 'dotted') ctx.setLineDash([width, width * 2]);
    ctx.beginPath();
    ctx.roundRect(b.x + width / 2, b.y + width / 2, b.w - width, b.h - width, Math.max(0, radius - width / 2));
    ctx.stroke();
    ctx.restore();
    return;
  }
  for (const s of visible) {
    ctx.fillStyle = s.color;
    if (s.side === 'Top') ctx.fillRect(b.x, b.y, b.w, s.width);
    if (s.side === 'Bottom') ctx.fillRect(b.x, b.y + b.h - s.width, b.w, s.width);
    if (s.side === 'Left') ctx.fillRect(b.x, b.y, s.width, b.h);
    if (s.side === 'Right') ctx.fillRect(b.x + b.w - s.width, b.y, s.width, b.h);
  }
}

function paintText(ctx: CanvasRenderingContext2D, node: Text, cs: CSSStyleDeclaration, alpha: number, origin: DOMRect): void {
  const text = node.data;
  if (!text.trim()) return;
  ctx.save();
  ctx.globalAlpha = alpha;
  ctx.font = `${cs.fontStyle} ${cs.fontWeight} ${cs.fontSize} ${cs.fontFamily}`;
  ctx.fillStyle = cs.color;
  ctx.textBaseline = 'alphabetic';
  if ('letterSpacing' in ctx) (ctx as { letterSpacing: string }).letterSpacing = cs.letterSpacing === 'normal' ? '0px' : cs.letterSpacing;
  const range = document.createRange();
  for (const m of text.matchAll(/\S+/g)) {
    range.setStart(node, m.index!);
    range.setEnd(node, m.index! + m[0].length);
    const rects = range.getClientRects();
    if (!rects.length) continue;
    const r = rects[0];
    const metrics = ctx.measureText(m[0]);
    const ascent = metrics.fontBoundingBoxAscent ?? metrics.actualBoundingBoxAscent;
    const descent = metrics.fontBoundingBoxDescent ?? metrics.actualBoundingBoxDescent;
    const y = r.top - origin.top + (r.height - (ascent + descent)) / 2 + ascent;
    ctx.fillText(m[0], r.left - origin.left, y);
  }
  range.detach();
  ctx.restore();
}

// ---- answers ----

/** White pages listing each question's answer, for decks whose answers may be shown. */
function answerPages(deck: SlideDeck, academy: string, onSlide: Set<number>): HTMLCanvasElement[] {
  const items = deck.slides
    .map((s, i) => ({ s, i }))
    .filter(({ s, i }) => s.answer?.trim() && s.type !== 'title' && s.type !== 'blank' && s.type !== 'points' && !onSlide.has(i))
    .map(({ s, i }) => ({ label: slideLabel(deck, i), question: s.question, answer: s.answer.trim() }));
  if (!items.length) return [];

  const family = getComputedStyle(document.documentElement).fontFamily || 'sans-serif';
  const margin = 80;
  const width = PX_W - margin * 2;
  const top = 150;
  const bottom = PX_H - 90;
  const pages: HTMLCanvasElement[] = [];
  let y = 0;

  const newPage = (): CanvasRenderingContext2D => {
    const canvas = makeCanvas();
    const ctx = canvas.getContext('2d')!;
    ctx.fillStyle = '#ffffff';
    ctx.fillRect(0, 0, PX_W, PX_H);
    ctx.fillStyle = deck.accent || '#f3c86b';
    ctx.fillRect(0, 0, PX_W, 8);
    ctx.fillStyle = '#17243a';
    ctx.font = `800 40px ${family}`;
    ctx.fillText(`Answers · ${deck.title}`.slice(0, 70), margin, 96);
    ctx.fillStyle = '#5b6478';
    ctx.font = `400 20px ${family}`;
    ctx.fillText([academy, deck.subject].filter(Boolean).join('  ·  '), margin, PX_H - 40);
    ctx.textAlign = 'right';
    ctx.fillText('Powered by Ojas', PX_W - margin, PX_H - 40);
    ctx.textAlign = 'left';
    pages.push(canvas);
    y = top;
    return ctx;
  };

  const lines = (c: CanvasRenderingContext2D, text: string): string[] => {
    const out: string[] = [];
    for (const para of text.split('\n')) {
      let line = '';
      for (const word of para.split(/\s+/).filter(Boolean)) {
        const next = line ? `${line} ${word}` : word;
        if (c.measureText(next).width > width && line) { out.push(line); line = word; } else line = next;
      }
      out.push(line);
    }
    return out;
  };

  let ctx = newPage();
  for (const item of items) {
    ctx.font = `700 24px ${family}`;
    const q = lines(ctx, `${item.label}  ${item.question}`).slice(0, 3);
    ctx.font = `400 24px ${family}`;
    const a = lines(ctx, item.answer);
    if (y + (q.length + Math.min(a.length, 2)) * 34 > bottom) ctx = newPage();
    ctx.fillStyle = '#17243a';
    ctx.font = `700 24px ${family}`;
    for (const line of q) { ctx.fillText(line, margin, y); y += 34; }
    ctx.fillStyle = '#2f3a52';
    ctx.font = `400 24px ${family}`;
    for (const line of a) {
      if (y > bottom) { ctx = newPage(); ctx.fillStyle = '#2f3a52'; ctx.font = `400 24px ${family}`; }
      ctx.fillText(line, margin + 24, y);
      y += 34;
    }
    y += 22;
  }
  return pages;
}

// ---- the PDF file ----

async function jpeg(canvas: HTMLCanvasElement): Promise<Uint8Array> {
  const blob = await new Promise<Blob | null>(resolve => canvas.toBlob(resolve, 'image/jpeg', JPEG_QUALITY));
  if (!blob) throw new Error('The page could not be drawn.');
  return new Uint8Array(await blob.arrayBuffer());
}

/** A PDF string that keeps any script (Hindi, ₹): UTF-16 with a byte-order mark, as hex. */
function pdfText(text: string): string {
  let hex = 'FEFF';
  for (let i = 0; i < text.length; i++) hex += text.charCodeAt(i).toString(16).padStart(4, '0');
  return `<${hex}>`;
}

/** One page per picture, each filling a 16:9 page. */
function buildPdf(images: Uint8Array[], title: string, author: string): Blob {
  const parts: Uint8Array[] = [];
  const offsets: number[] = [];
  let length = 0;
  const push = (part: string | Uint8Array) => {
    const bytes = typeof part === 'string' ? Uint8Array.from(part, ch => ch.charCodeAt(0) & 0xff) : part;
    parts.push(bytes);
    length += bytes.length;
  };
  const object = (n: number, ...body: (string | Uint8Array)[]) => {
    offsets[n] = length;
    push(`${n} 0 obj\n`);
    body.forEach(push);
    push('\nendobj\n');
  };

  // 1 catalog, 2 page tree, 3 info; then page, contents and picture for each page.
  const first = 4;
  const pageIds = images.map((_, i) => first + i * 3);
  push('%PDF-1.4\n%âãÏÓ\n');
  object(1, '<< /Type /Catalog /Pages 2 0 R >>');
  object(2, `<< /Type /Pages /Count ${images.length} /Kids [${pageIds.map(id => `${id} 0 R`).join(' ')}] >>`);
  object(3, `<< /Title ${pdfText(title)} /Author ${pdfText(author)} /Producer (Ojas) /Creator (Ojas Teaching Studio) >>`);
  images.forEach((data, i) => {
    const page = pageIds[i];
    const content = `q ${PT_W} 0 0 ${PT_H} 0 0 cm /P0 Do Q`;
    object(page, `<< /Type /Page /Parent 2 0 R /MediaBox [0 0 ${PT_W} ${PT_H}] /Resources << /XObject << /P0 ${page + 2} 0 R >> >> /Contents ${page + 1} 0 R >>`);
    object(page + 1, `<< /Length ${content.length} >>\nstream\n${content}\nendstream`);
    object(page + 2,
      `<< /Type /XObject /Subtype /Image /Width ${PX_W} /Height ${PX_H} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length ${data.length} >>\nstream\n`,
      data, '\nendstream');
  });
  const count = first + images.length * 3;
  const xref = length;
  let table = `xref\n0 ${count}\n0000000000 65535 f \n`;
  for (let n = 1; n < count; n++) table += `${String(offsets[n]).padStart(10, '0')} 00000 n \n`;
  push(table);
  push(`trailer\n<< /Size ${count} /Root 1 0 R /Info 3 0 R >>\nstartxref\n${xref}\n%%EOF\n`);
  return new Blob(parts as BlobPart[], { type: 'application/pdf' });
}

function save(blob: Blob, fileName: string): void {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = fileName;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 30_000);
}
