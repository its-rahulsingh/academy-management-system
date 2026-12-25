import { SlideDeck, TeachingSlide, academyLine, pointsSlide, slideLabel, templateOf, textOnAccent, textParts } from './teaching-model';

/** Slide size in inches (PowerPoint's 16:9 "widescreen"). */
const W = 13.333;
const H = 7.5;
const FONT = 'Arial';
/**
 * Arial has no glyphs for many science symbols (₀ ₁ ₂, the arrow in r⃗, ⇒, ∴, ⊥…), which PowerPoint shows as boxes.
 * Those characters are written in Cambria Math, which ships with Office on Windows and Mac and covers them all.
 */
const MATH_FONT = 'Cambria Math';
const MATH_CHAR = /[̀-ͯᴀ-ᶿ⁰-₟⃐-⃿℀-⅏⅐-↏←-⇿∀-⋿⌀-⏿■-◿⟀-⟯⟰-⟿⦀-⧿⨀-⫿]/u;
/** Marks drawn over the letter before them (the arrow in r⃗, the hat in k̂): the letter goes in the same font. */
const COMBINING = /[̀-ͯ⃐-⃿]/u;
/** Margins and the content area, in inches. */
const X0 = 0.45;
const TOP = 0.95;
const BOTTOM = H - 0.55;

type Run = { text: string; options?: Record<string, unknown> };

/**
 * Paragraph settings. pptxgenjs starts a new paragraph at every run that has a bullet, so these go on the first run of
 * a line only; otherwise "(t₂ − t₁)" would be split into a bullet per symbol.
 */
const PARAGRAPH_KEYS = ['bullet', 'align', 'indentLevel', 'paraSpaceBefore', 'paraSpaceAfter', 'lineSpacing', 'lineSpacingMultiple'];

/** Splits one line into runs so science symbols use {@link MATH_FONT}; paragraph options go on the first run only. */
export function mathRuns(text: string, options: Record<string, unknown> = {}): Run[] {
  const character = Object.fromEntries(Object.entries(options).filter(([k]) => !PARAGRAPH_KEYS.includes(k)));
  const runs: Run[] = [];
  for (const part of textParts(text)) {
    const chars = Array.from(part.text);
    const math = chars.map(ch => MATH_CHAR.test(ch));
    chars.forEach((ch, i) => { if (COMBINING.test(ch) && i > 0) math[i - 1] = true; });
    let start = 0;
    for (let i = 1; i <= chars.length; i++) {
      if (i === chars.length || math[i] !== math[start]) {
        const base = runs.length ? character : options;
        runs.push({
          text: chars.slice(start, i).join(''),
          options: { ...base, ...(math[start] ? { fontFace: MATH_FONT } : {}), ...(part.sub ? { subscript: true } : {}) },
        });
        start = i;
      }
    }
  }
  return runs.length ? runs : [{ text: '', options }];
}

/**
 * pptxgenjs writes paragraph settings again before every later run of a paragraph, which is not valid PowerPoint XML
 * (a paragraph may have one, first). Keeps the first and drops the rest, in every slide.
 */
export function oneParagraphSetting(xml: string): string {
  return xml.replace(/<a:p>([\s\S]*?)<\/a:p>/g, (_, body: string) => {
    const lead = /^<a:pPr\b[^>]*?(?:\/>|>[\s\S]*?<\/a:pPr>)/.exec(body)?.[0] ?? '';
    const rest = body.slice(lead.length).replace(/<a:pPr\b[^>]*?(?:\/>|>[\s\S]*?<\/a:pPr>)/g, '');
    return `<a:p>${lead}${rest}</a:p>`;
  });
}

/** Saves the deck, with each slide's paragraphs cleaned by {@link oneParagraphSetting}. */
async function download(pptx: { write(o: { outputType: 'arraybuffer' }): Promise<unknown> }, fileName: string): Promise<void> {
  const { default: JSZip } = await import('jszip');
  const zip = await JSZip.loadAsync(await pptx.write({ outputType: 'arraybuffer' }) as ArrayBuffer);
  for (const name of Object.keys(zip.files).filter(n => /^ppt\/slides\/slide\d+\.xml$/.test(n))) {
    zip.file(name, oneParagraphSetting(await zip.file(name)!.async('string')));
  }
  const blob = await zip.generateAsync({ type: 'blob', mimeType: 'application/vnd.openxmlformats-officedocument.presentationml.presentation', compression: 'DEFLATE' });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = fileName;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 10_000);
}

/** Lines of text as paragraphs, each with its own options (a bullet, say), with symbols in the math font. */
function paragraphs(lines: { text: string; options?: Record<string, unknown> }[]): Run[] {
  const out: Run[] = [];
  lines.forEach((line, k) => {
    const runs = mathRuns(line.text, line.options);
    if (k < lines.length - 1) runs[runs.length - 1].options = { ...runs[runs.length - 1].options, breakLine: true };
    out.push(...runs);
  });
  return out;
}

async function asDataUrl(url: string | null): Promise<string | null> {
  if (!url) return null;
  try {
    const blob = await (await fetch(url)).blob();
    return await new Promise<string>((resolve, reject) => {
      const reader = new FileReader();
      reader.onload = () => resolve(String(reader.result));
      reader.onerror = reject;
      reader.readAsDataURL(blob);
    });
  } catch {
    return null;
  }
}

/** A picture's width and height, to fit it in a box without stretching. */
function imageSize(data: string): Promise<{ w: number; h: number } | null> {
  return new Promise(resolve => {
    const img = new Image();
    img.onload = () => resolve({ w: img.naturalWidth, h: img.naturalHeight });
    img.onerror = () => resolve(null);
    img.src = data;
  });
}

/** How tall the question area is, by how much board space the solution needs. */
function questionHeight(slide: TeachingSlide): number {
  if (slide.type === 'mcq') return 2.0;
  if (slide.image) return 1.6;
  return slide.space === 'large' ? 1.6 : slide.space === 'small' ? 3.6 : 2.5;
}

export interface PptxAcademy {
  name: string;
  logoUrl: string | null;
  /** Short address for the footer, such as "Dahisar East". */
  address?: string | null;
  phone?: string | null;
}

/**
 * Builds the PowerPoint in the browser and downloads it: a cover, then one slide per question in the deck's colour
 * template. Each slide has a top line (label, chapter and the academy's logo on the right) over a divider, the
 * content, and a footer with the academy's name, address and phone. Each slide's answer goes into the presenter
 * notes. An answer meant for the slide is printed on it; one shown after a click becomes a second copy of the slide
 * with the answer, so the next click in PowerPoint reveals it.
 */
export async function downloadPptx(deck: SlideDeck, academy: PptxAcademy): Promise<void> {
  const { default: PptxGenJS } = await import('pptxgenjs');
  const pptx = new PptxGenJS();
  pptx.layout = 'LAYOUT_WIDE';
  pptx.title = deck.title;
  pptx.company = academy.name;
  pptx.subject = deck.subject;

  const t = templateOf(deck.theme);
  const hex = (c: string) => c.replace('#', '');
  const [bg, fg, dim, line, card] = [t.bg, t.fg, t.dim, t.line, t.card].map(hex);
  const accent = hex(deck.accent || t.accent);
  const onAccent = hex(textOnAccent('#' + accent));
  const logo = await asDataUrl(academy.logoUrl);
  const footer = academyLine(academy);
  const contact = academyLine({ name: '', address: academy.address, phone: academy.phone });

  type Slide = ReturnType<typeof pptx.addSlide>;
  const text = (slide: Slide, value: string, options: Record<string, unknown>) =>
    slide.addText(mathRuns(value) as never, { fontFace: FONT, ...options });

  /** Top line: label pill and chapter on the left, the logo on the right, then a divider in the accent colour. */
  const header = (slide: Slide, label: string) => {
    slide.background = { color: bg };
    let x = X0;
    if (label) {
      const w = Math.min(3.6, 0.5 + label.length * 0.115);
      slide.addText(label, {
        x, y: 0.2, w, h: 0.42, fontFace: FONT, fontSize: 12, bold: true, color: onAccent, align: 'center', valign: 'middle',
        shape: pptx.ShapeType.roundRect, rectRadius: 0.1, fill: { color: accent }, charSpacing: 1,
      });
      x += w + 0.2;
    }
    const right = logo ? W - X0 - 0.75 : W - X0;
    text(slide, deck.title, { x, y: 0.18, w: right - x, h: 0.46, fontSize: 16, bold: true, color: fg, valign: 'middle', fit: 'shrink' });
    if (logo) slide.addImage({ data: logo, x: W - X0 - 0.56, y: 0.13, w: 0.56, h: 0.56, sizing: { type: 'contain', w: 0.56, h: 0.56 } });
    slide.addShape(pptx.ShapeType.line, { x: X0, y: 0.78, w: W - 2 * X0, h: 0, line: { color: accent, width: 2 } });
  };
  const foot = (slide: Slide, page: number) => {
    slide.addText(footer, { x: X0, y: H - 0.42, w: W - 2 * X0 - 1, h: 0.3, fontFace: FONT, fontSize: 10, color: dim });
    slide.addText(String(page), { x: W - X0 - 1, y: H - 0.42, w: 1, h: 0.3, fontFace: FONT, fontSize: 10, color: dim, align: 'right' });
  };
  const workArea = (slide: Slide, top: number) => {
    const h = BOTTOM - top;
    if (h < 0.6) return;
    slide.addShape(pptx.ShapeType.roundRect, {
      x: X0, y: top, w: W - 2 * X0, h, rectRadius: 0.08, fill: { color: card }, line: { color: line, width: 1, dashType: 'dash' },
    });
  };

  // Cover
  const cover = pptx.addSlide();
  cover.background = { color: bg };
  cover.addShape(pptx.ShapeType.rect, { x: 0, y: 0, w: 0.25, h: H, fill: { color: accent }, line: { color: accent } });
  if (logo) cover.addImage({ data: logo, x: 1, y: 1, w: 1.2, h: 1.2, sizing: { type: 'contain', w: 1.2, h: 1.2 } });
  cover.addText(academy.name, { x: 1, y: logo ? 2.35 : 1.2, w: 11, h: 0.5, fontFace: FONT, fontSize: 18, bold: true, color: dim });
  text(cover, deck.title, { x: 1, y: 3.0, w: 11.3, h: 1.6, fontSize: 44, bold: true, color: fg, valign: 'top', fit: 'shrink' });
  cover.addText([deck.subject, deck.className].filter(Boolean).join('  ·  '), { x: 1, y: 4.8, w: 11, h: 0.5, fontFace: FONT, fontSize: 20, color: accent, bold: true });
  if (contact) cover.addText(contact, { x: 1, y: H - 0.75, w: 11, h: 0.35, fontFace: FONT, fontSize: 12, color: dim });

  /** Puts a picture in a box, as large as fits without stretching. */
  const picture = async (slide: Slide, data: string, x: number, y: number, w: number, h: number) => {
    const size = await imageSize(data);
    if (!size || h < 0.4) return;
    const scale = Math.min(w / size.w, h / size.h);
    const iw = size.w * scale;
    const ih = size.h * scale;
    slide.addImage({ data, x: x + (w - iw) / 2, y: y + (h - ih) / 2, w: iw, h: ih });
  };

  /** The answer printed in a box where the board space would be. */
  const answerBox = (slide: Slide, value: string, x: number, y: number, w: number, h: number) => {
    if (h < 0.6) return;
    slide.addShape(pptx.ShapeType.roundRect, { x, y, w, h, rectRadius: 0.08, fill: { color: card }, line: { color: line, width: 1 } });
    slide.addShape(pptx.ShapeType.rect, { x, y: y + 0.12, w: 0.07, h: h - 0.24, fill: { color: accent }, line: { color: accent } });
    const lines = value.split('\n').map(l => l.trim()).filter(Boolean).map(l => {
      const point = /^[-•*▪●]\s*/.test(l);
      return { text: point ? l.replace(/^[-•*▪●]\s*/, '') : l, options: { bullet: point ? { indent: 16 } : false } };
    });
    slide.addText(paragraphs(lines) as never, { x: x + 0.25, y: y + 0.12, w: w - 0.4, h: h - 0.24, fontFace: FONT, fontSize: 20, color: fg, valign: 'top', fit: 'shrink', paraSpaceAfter: 6 });
  };

  let page = 1;
  for (const [i, s] of deck.slides.entries()) {
    const shows = s.answer.trim() && !['title', 'blank', 'points'].includes(s.type) ? (s.show ?? 'hidden') : 'hidden';
    await addSlide(i, s, ++page, shows === 'always');
    if (shows === 'click') await addSlide(i, s, ++page, true);
  }

  async function addSlide(i: number, s: TeachingSlide, page: number, withAnswer: boolean): Promise<void> {
    const slide = pptx.addSlide();
    if (s.answer.trim()) slide.addNotes(s.answer);

    if (s.type === 'title') {
      header(slide, '');
      text(slide, s.question, { x: 1, y: 2.4, w: W - 2, h: 2.2, fontSize: 40, bold: true, color: fg, align: 'center', valign: 'middle', fit: 'shrink' });
      slide.addText(deck.subject, { x: 1, y: 4.6, w: W - 2, h: 0.5, fontFace: FONT, fontSize: 16, color: accent, align: 'center', bold: true });
      foot(slide, page);
      return;
    }
    if (s.type === 'blank') {
      header(slide, slideLabel(deck, i));
      workArea(slide, TOP);
      foot(slide, page);
      return;
    }
    if (s.type === 'points') {
      header(slide, slideLabel(deck, i));
      const { heading, points } = pointsSlide(s);
      let top = TOP;
      if (heading) {
        text(slide, heading, { x: X0, y: top, w: W - 2 * X0, h: 0.6, fontSize: 24, bold: true, color: accent, valign: 'top', fit: 'shrink' });
        top += 0.7;
      }
      const w = s.image ? (W - 2 * X0) / 2 - 0.15 : W - 2 * X0;
      slide.addText(paragraphs(points.map(p => ({ text: p, options: { bullet: { indent: 18 } } }))) as never, {
        x: X0, y: top, w, h: BOTTOM - top, fontFace: FONT, fontSize: 24, color: fg, valign: 'top', fit: 'shrink', paraSpaceAfter: 10,
      });
      if (s.image) await picture(slide, s.image, X0 + w + 0.3, top, w, BOTTOM - top);
      foot(slide, page);
      return;
    }

    header(slide, slideLabel(deck, i));
    const qh = withAnswer ? Math.min(questionHeight(s), s.image ? 1.3 : 1.5) : questionHeight(s);
    text(slide, s.question, { x: X0, y: TOP, w: W - 2 * X0, h: qh, fontSize: 26, color: fg, valign: 'top', fit: 'shrink', paraSpaceAfter: 6 });
    let top = TOP + qh + 0.1;
    const options = s.options ?? [];
    if (options.length) {
      const colW = (W - 2 * X0 - 0.2) / 2;
      options.slice(0, 6).forEach((o, k) => {
        const col = k % 2;
        const row = Math.floor(k / 2);
        text(slide, `(${String.fromCharCode(97 + k)})  ${o}`, {
          x: X0 + col * (colW + 0.2), y: top + row * 0.62, w: colW, h: 0.52, fontSize: 18, color: fg,
          valign: 'middle', fit: 'shrink', fill: { color: card }, line: { color: line, width: 1 },
        });
      });
      top += Math.ceil(Math.min(options.length, 6) / 2) * 0.62 + 0.1;
    }
    if (s.image) {
      // The picture on the left, the answer or the board space on the right.
      const h = BOTTOM - top;
      const w = (W - 2 * X0) / 2 - 0.15;
      await picture(slide, s.image, X0, top, w, h);
      if (withAnswer) answerBox(slide, s.answer, X0 + w + 0.3, top, w, h);
      else if (h >= 0.6) {
        slide.addShape(pptx.ShapeType.roundRect, {
          x: X0 + w + 0.3, y: top, w, h, rectRadius: 0.08, fill: { color: card }, line: { color: line, width: 1, dashType: 'dash' },
        });
      }
    } else if (withAnswer) {
      answerBox(slide, s.answer, X0, top, W - 2 * X0, BOTTOM - top);
    } else {
      workArea(slide, top);
    }
    foot(slide, page);
  }

  const safe = deck.title.replace(/[\\/:*?"<>|]+/g, ' ').trim() || 'presentation';
  await download(pptx as never, `${safe}.pptx`);
}
