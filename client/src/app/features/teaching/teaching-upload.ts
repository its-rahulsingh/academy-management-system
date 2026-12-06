import { loadPdf } from './teaching-figures';
import { buildPdf, PdfPicturePage } from './teaching-pdf-file';

/**
 * Notes files are made smaller in the browser before they are sent, so large scans and phone photos upload quickly
 * and fit what the AI accepts (one request carries at most 32 MB, and a photo at most 5 MB).
 *
 * - Photos are redrawn as a JPEG about 2000 pixels on the long side: still sharp enough to read handwriting and to
 *   cut diagrams out of.
 * - PDFs up to 10 MB are sent as they are (the AI also reads their text). Larger ones are rebuilt from pictures of
 *   their pages, like a clean scan, made smaller step by step until they fit.
 */

/** Largest file a teacher can pick: PDFs and photos are made smaller before sending. */
export const MAX_ORIGINAL_MB = 100;
/** Most PDF pages the AI reads in one go. */
export const MAX_PDF_PAGES = 100;

const MB = 1024 * 1024;
const KEEP_PDF_BYTES = 10 * MB;
const KEEP_PHOTO_BYTES = 1.5 * MB;
const PHOTO_SIDE = 2000;
/** Page picture sizes and JPEG qualities to try, best first, until the PDF fits. */
const PDF_STEPS = [
  { side: 1700, quality: 0.75 },
  { side: 1400, quality: 0.66 },
  { side: 1100, quality: 0.58 },
  { side: 900, quality: 0.5 },
];

export interface PreparedUpload {
  name: string;
  dataUrl: string;
  /** Bytes sent. */
  size: number;
  /** PDF pages (0 for other files). */
  pages: number;
  /** Made smaller than the original. */
  shrunk: boolean;
}

export function isPhoto(name: string): boolean {
  return /\.(png|jpe?g|webp)$/i.test(name);
}

export function isPdf(name: string): boolean {
  return /\.pdf$/i.test(name);
}

/** Reads the file, making photos and large PDFs smaller; fails with a message for the teacher. */
export async function prepareUpload(file: File, maxBytes: number, progress?: (text: string) => void): Promise<PreparedUpload> {
  if (isPhoto(file.name)) return preparePhoto(file);
  if (isPdf(file.name)) return preparePdf(file, maxBytes, progress);
  if (file.size > maxBytes) throw new Error(`${file.name} is larger than ${Math.round(maxBytes / MB)} MB.`);
  return { name: file.name, dataUrl: await dataUrlOf(file), size: file.size, pages: 0, shrunk: false };
}

async function preparePhoto(file: File): Promise<PreparedUpload> {
  const url = URL.createObjectURL(file);
  try {
    const img = await new Promise<HTMLImageElement>((resolve, reject) => {
      const i = new Image();
      i.onload = () => resolve(i);
      i.onerror = () => reject(new Error(`${file.name} is not a photo we can read. Use a JPEG, PNG or WebP picture.`));
      i.src = url;
    });
    const long = Math.max(img.naturalWidth, img.naturalHeight);
    if (file.size <= KEEP_PHOTO_BYTES && long <= PHOTO_SIDE) {
      return { name: file.name, dataUrl: await dataUrlOf(file), size: file.size, pages: 0, shrunk: false };
    }
    const scale = Math.min(1, PHOTO_SIDE / long);
    const canvas = document.createElement('canvas');
    canvas.width = Math.max(1, Math.round(img.naturalWidth * scale));
    canvas.height = Math.max(1, Math.round(img.naturalHeight * scale));
    const ctx = canvas.getContext('2d')!;
    ctx.fillStyle = '#fff';
    ctx.fillRect(0, 0, canvas.width, canvas.height);
    ctx.drawImage(img, 0, 0, canvas.width, canvas.height);
    const blob = await jpegOf(canvas, 0.85);
    return { name: file.name.replace(/\.[^.]+$/, '') + '.jpg', dataUrl: await dataUrlOf(blob), size: blob.size, pages: 0, shrunk: true };
  } finally {
    URL.revokeObjectURL(url);
  }
}

async function preparePdf(file: File, maxBytes: number, progress?: (text: string) => void): Promise<PreparedUpload> {
  progress?.('Opening the PDF…');
  const original = new Uint8Array(await file.arrayBuffer());
  // pdf.js takes over the bytes it is given, so it gets a copy.
  const pdf = await loadPdf(original.slice()).catch(() => {
    throw new Error(`${file.name} could not be opened. It may be damaged or protected with a password.`);
  });
  try {
    const pages = pdf.pages;
    if (pages > MAX_PDF_PAGES) {
      throw new Error(`This PDF has ${pages} pages. The AI reads up to ${MAX_PDF_PAGES} pages at a time: split the chapter into smaller PDFs.`);
    }
    if (file.size <= Math.min(KEEP_PDF_BYTES, maxBytes)) {
      return { name: file.name, dataUrl: await dataUrlOf(file), size: file.size, pages, shrunk: false };
    }

    // Leave room for the rest of the request.
    const target = maxBytes * 0.95;
    for (const step of PDF_STEPS) {
      const out: PdfPicturePage[] = [];
      let total = 0;
      let tooBig = false;
      for (let n = 1; n <= pages; n++) {
        progress?.(`Making the PDF smaller: page ${n} of ${pages}…`);
        const { canvas, width, height } = await pdf.draw(n, step.side);
        const blob = await jpegOf(canvas, step.quality);
        const data = new Uint8Array(await blob.arrayBuffer());
        out.push({ data, pxW: canvas.width, pxH: canvas.height, ptW: width, ptH: height });
        canvas.width = canvas.height = 0;
        total += data.length;
        // Give up on this size early when the pages so far already point past the limit.
        if (total > target || (n >= 4 && (total / n) * pages > target * 1.15)) { tooBig = true; break; }
      }
      if (tooBig) continue;
      const blob = buildPdf(out, file.name.replace(/\.pdf$/i, ''), '');
      return { name: file.name, dataUrl: await dataUrlOf(blob), size: blob.size, pages, shrunk: true };
    }
    throw new Error(`This PDF is too large even after making it smaller. Split it into smaller PDFs.`);
  } finally {
    pdf.close();
  }
}

function jpegOf(canvas: HTMLCanvasElement, quality: number): Promise<Blob> {
  return new Promise((resolve, reject) =>
    canvas.toBlob(b => (b ? resolve(b) : reject(new Error('The page could not be drawn.'))), 'image/jpeg', quality));
}

function dataUrlOf(blob: Blob): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result));
    reader.onerror = () => reject(new Error('The file could not be read.'));
    reader.readAsDataURL(blob);
  });
}
