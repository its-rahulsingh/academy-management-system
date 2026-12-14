import { MAX_IMAGE_CHARS, SlideFigure, TeachingSlide, canvasToSlideImage } from './teaching-model';

/**
 * Diagrams cut out of the teacher's uploaded notes. For PDFs and photos the AI says where each slide's figure is
 * (page and box as fractions of the page); the browser draws that page and cuts the box out as the slide's picture.
 * pdf.js is loaded only when a PDF has figures, so the studio stays light.
 */

/** Slides waiting for a figure to be cut out. */
export function hasFigures(slides: TeachingSlide[]): boolean {
  return slides.some(s => !!s.figure && !s.image);
}

export function hasDrawings(slides: TeachingSlide[]): boolean {
  return slides.some(s => !!s.drawing && !s.image);
}

/**
 * Turns the diagrams the AI drew (SVG) into slide pictures. The SVG is drawn as an image, where scripts and outside
 * files never run or load, then painted on white and saved like any picture. Drawings that cannot be drawn are dropped.
 */
export async function drawFigures(slides: TeachingSlide[]): Promise<{ slides: TeachingSlide[]; added: number; failed: number }> {
  let added = 0, failed = 0;
  const out: TeachingSlide[] = [];
  for (const s of slides) {
    if (!s.drawing || s.image) { out.push(s); continue; }
    try {
      out.push({ ...s, image: await svgPicture(s.drawing), drawing: null });
      added++;
    } catch {
      out.push({ ...s, drawing: null });
      failed++;
    }
  }
  return { slides: out, added, failed };
}

/** Draws an SVG at up to 1600 px wide on white and returns it as a slide picture. */
export async function svgPicture(svg: string): Promise<string> {
  const img = await new Promise<HTMLImageElement>((resolve, reject) => {
    const i = new Image();
    i.onload = () => resolve(i);
    i.onerror = () => reject(new Error('The drawing could not be read.'));
    i.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg);
  });
  const box = /viewBox\s*=\s*["']\s*[-\d.]+[\s,]+[-\d.]+[\s,]+([\d.]+)[\s,]+([\d.]+)/i.exec(svg);
  const w = Number(box?.[1]) || img.naturalWidth || 800;
  const h = Number(box?.[2]) || img.naturalHeight || 500;
  const scale = 1600 / Math.max(w, h);
  const canvas = document.createElement('canvas');
  canvas.width = Math.round(w * scale);
  canvas.height = Math.round(h * scale);
  const ctx = canvas.getContext('2d')!;
  ctx.fillStyle = '#fff';
  ctx.fillRect(0, 0, canvas.width, canvas.height);
  ctx.drawImage(img, 0, 0, canvas.width, canvas.height);
  return canvasToSlideImage(canvas, true);
}

/** Cuts every slide's figure out of the uploaded file. Slides whose figure cannot be cut keep their text only. */
export async function cutFigures(slides: TeachingSlide[], dataUrl: string, fileName: string): Promise<{ slides: TeachingSlide[]; added: number }> {
  const name = fileName.toLowerCase();
  const isPdf = name.endsWith('.pdf') || dataUrl.startsWith('data:application/pdf');
  const isPhoto = /\.(png|jpe?g|webp)$/.test(name) || dataUrl.startsWith('data:image/');
  if (!isPdf && !isPhoto) return { slides, added: 0 };

  const source = isPdf ? await openPdf(dataUrl) : await openPhoto(dataUrl);
  const pages = new Map<number, Promise<HTMLCanvasElement | null>>();
  const page = (n: number) => {
    if (!pages.has(n)) pages.set(n, source.page(n).catch(() => null));
    return pages.get(n)!;
  };
  try {
    let added = 0;
    const out: TeachingSlide[] = [];
    for (const s of slides) {
      if (!s.figure || s.image) { out.push(s); continue; }
      const canvas = await page(s.figure.page);
      const image = canvas ? crop(canvas, s.figure) : null;
      if (image) added++;
      out.push({ ...s, image: image ?? s.image ?? null, figure: null });
    }
    return { slides: out, added };
  } finally {
    source.close();
  }
}

interface Source {
  page(n: number): Promise<HTMLCanvasElement | null>;
  close(): void;
}

/** Long side of a drawn page, in pixels: sharp enough to cut a small figure out of it. */
const PAGE_PIXELS = 2200;

/** A PDF opened with pdf.js (loaded on first use). */
export interface OpenPdf {
  pages: number;
  /** Draws page n (1 = first) with its long side about <c>longSide</c> pixels; also returns its size in points. */
  draw(n: number, longSide: number): Promise<{ canvas: HTMLCanvasElement; width: number; height: number }>;
  close(): void;
}

export async function loadPdf(data: Uint8Array): Promise<OpenPdf> {
  const pdfjs = await import('pdfjs-dist');
  // The worker is copied to /pdfjs/ by the build (angular.json assets).
  pdfjs.GlobalWorkerOptions.workerSrc ||= new URL('pdfjs/pdf.worker.min.mjs', document.baseURI).href;
  const doc = await pdfjs.getDocument({ data }).promise;
  return {
    pages: doc.numPages,
    async draw(n, longSide) {
      const p = await doc.getPage(n);
      const base = p.getViewport({ scale: 1 });
      const viewport = p.getViewport({ scale: Math.min(4, longSide / Math.max(base.width, base.height)) });
      const canvas = document.createElement('canvas');
      canvas.width = Math.max(1, Math.round(viewport.width));
      canvas.height = Math.max(1, Math.round(viewport.height));
      await p.render({ canvas, viewport, background: '#ffffff' }).promise;
      p.cleanup();
      return { canvas, width: base.width, height: base.height };
    },
    close: () => void doc.destroy(),
  };
}

async function openPdf(dataUrl: string): Promise<Source> {
  const pdf = await loadPdf(bytes(dataUrl));
  return {
    async page(n) {
      if (n < 1 || n > pdf.pages) return null;
      return (await pdf.draw(n, PAGE_PIXELS)).canvas;
    },
    close: () => pdf.close(),
  };
}

async function openPhoto(dataUrl: string): Promise<Source> {
  const img = await new Promise<HTMLImageElement>((resolve, reject) => {
    const i = new Image();
    i.onload = () => resolve(i);
    i.onerror = () => reject(new Error('The photo could not be read.'));
    i.src = dataUrl;
  });
  return {
    async page(n) {
      if (n !== 1) return null;
      const canvas = document.createElement('canvas');
      canvas.width = img.naturalWidth;
      canvas.height = img.naturalHeight;
      const ctx = canvas.getContext('2d')!;
      ctx.fillStyle = '#fff';
      ctx.fillRect(0, 0, canvas.width, canvas.height);
      ctx.drawImage(img, 0, 0);
      return canvas;
    },
    close: () => undefined,
  };
}

/** Cuts the figure's box (with a little margin) out of the page, as a JPEG under the slide picture limit. */
function crop(page: HTMLCanvasElement, f: SlideFigure): string | null {
  // A generous margin: the AI's boxes tend to clip labels and arrows at the edges.
  const pad = 0.04;
  const left = Math.max(0, f.left - pad), top = Math.max(0, f.top - pad);
  const right = Math.min(1, f.left + f.width + pad), bottom = Math.min(1, f.top + f.height + pad);
  // A box this small is almost certainly a mistake, not a figure.
  if (right - left < 0.05 || bottom - top < 0.03) return null;
  const sx = Math.round(left * page.width), sy = Math.round(top * page.height);
  const sw = Math.round((right - left) * page.width), sh = Math.round((bottom - top) * page.height);
  if (sw < 24 || sh < 24) return null;
  for (const max of [1600, 1280, 1024, 800]) {
    const scale = Math.min(1, max / Math.max(sw, sh));
    const canvas = document.createElement('canvas');
    canvas.width = Math.max(1, Math.round(sw * scale));
    canvas.height = Math.max(1, Math.round(sh * scale));
    const ctx = canvas.getContext('2d')!;
    ctx.fillStyle = '#fff';
    ctx.fillRect(0, 0, canvas.width, canvas.height);
    ctx.drawImage(page, sx, sy, sw, sh, 0, 0, canvas.width, canvas.height);
    const data = canvas.toDataURL('image/jpeg', 0.88);
    if (data.length <= MAX_IMAGE_CHARS) return data;
  }
  return null;
}

function bytes(dataUrl: string): Uint8Array {
  const raw = atob(dataUrl.slice(dataUrl.indexOf(',') + 1));
  const out = new Uint8Array(raw.length);
  for (let i = 0; i < raw.length; i++) out[i] = raw.charCodeAt(i);
  return out;
}
