import { SlideDeck, TeachingSlide, pointsOf, slideLabel } from './teaching-model';

/** Slide size in inches (PowerPoint's 16:9 "widescreen"). */
const W = 13.333;
const H = 7.5;
const FONT = 'Arial';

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

/**
 * Builds the PowerPoint in the browser and downloads it: a title slide, then one slide per question in the
 * academy's style (logo, name, subject label and colour, board theme) with a writing area for the teacher.
 * Each slide's answer goes into the presenter notes, which only the teacher sees while presenting. An answer meant
 * for the slide is printed on it; one shown after a click becomes a second copy of the slide with the answer, so the
 * next click in PowerPoint reveals it.
 */
export async function downloadPptx(deck: SlideDeck, academy: { name: string; logoUrl: string | null }): Promise<void> {
  const { default: PptxGenJS } = await import('pptxgenjs');
  const pptx = new PptxGenJS();
  pptx.layout = 'LAYOUT_WIDE';
  pptx.title = deck.title;
  pptx.company = academy.name;
  pptx.subject = deck.subject;

  const dark = deck.theme !== 'Light';
  const bg = dark ? '101B2C' : 'FFFFFF';
  const fg = dark ? 'FFFFFF' : '17243A';
  const dim = dark ? '9FB0C8' : '5B6478';
  const line = dark ? '33476A' : 'C9D2DE';
  const card = dark ? '17263D' : 'F3F6FA';
  const accent = (deck.accent || '#f3c86b').replace('#', '');
  const logo = await asDataUrl(academy.logoUrl);
  const footer = [academy.name, deck.subject, deck.title].filter(Boolean).join('  ·  ');

  const header = (slide: ReturnType<typeof pptx.addSlide>, label: string) => {
    slide.background = { color: bg };
    slide.addShape(pptx.ShapeType.rect, { x: 0, y: 0, w: W, h: 0.08, fill: { color: accent }, line: { color: accent } });
    let x = 0.5;
    if (logo) {
      slide.addImage({ data: logo, x, y: 0.28, w: 0.55, h: 0.55, sizing: { type: 'contain', w: 0.55, h: 0.55 } });
      x += 0.7;
    }
    slide.addText(academy.name, { x, y: 0.3, w: 6.5, h: 0.5, fontFace: FONT, fontSize: 15, bold: true, color: fg, valign: 'middle' });
    if (label) {
      slide.addText(label, {
        x: W - 3.9, y: 0.32, w: 3.4, h: 0.46, fontFace: FONT, fontSize: 13, bold: true, color: '101B2C', align: 'center', valign: 'middle',
        shape: pptx.ShapeType.roundRect, rectRadius: 0.12, fill: { color: accent }, charSpacing: 1,
      });
    }
  };
  const foot = (slide: ReturnType<typeof pptx.addSlide>, page: number) => {
    slide.addText(footer, { x: 0.5, y: H - 0.5, w: 8.6, h: 0.3, fontFace: FONT, fontSize: 10, color: dim });
    slide.addText('Powered by Ojas', { x: W - 4, y: H - 0.5, w: 2.4, h: 0.3, fontFace: FONT, fontSize: 9, color: dim, align: 'right' });
    slide.addText(String(page), { x: W - 1.5, y: H - 0.5, w: 1, h: 0.3, fontFace: FONT, fontSize: 10, color: dim, align: 'right' });
  };
  const workArea = (slide: ReturnType<typeof pptx.addSlide>, top: number) => {
    const h = H - 0.75 - top;
    if (h < 0.6) return;
    slide.addShape(pptx.ShapeType.roundRect, {
      x: 0.5, y: top, w: W - 1, h, rectRadius: 0.08, fill: { color: card }, line: { color: line, width: 1, dashType: 'dash' },
    });
  };

  // Title slide
  const cover = pptx.addSlide();
  cover.background = { color: bg };
  cover.addShape(pptx.ShapeType.rect, { x: 0, y: 0, w: 0.25, h: H, fill: { color: accent }, line: { color: accent } });
  if (logo) cover.addImage({ data: logo, x: 1, y: 1, w: 1.2, h: 1.2, sizing: { type: 'contain', w: 1.2, h: 1.2 } });
  cover.addText(academy.name, { x: 1, y: logo ? 2.35 : 1.2, w: 11, h: 0.5, fontFace: FONT, fontSize: 18, bold: true, color: dim });
  cover.addText(deck.title, { x: 1, y: 3.0, w: 11.3, h: 1.6, fontFace: FONT, fontSize: 44, bold: true, color: fg, valign: 'top', fit: 'shrink' });
  cover.addText([deck.subject, deck.className].filter(Boolean).join('  ·  '), { x: 1, y: 4.8, w: 11, h: 0.5, fontFace: FONT, fontSize: 20, color: accent, bold: true });
  cover.addText('Powered by Ojas', { x: 1, y: H - 0.7, w: 5, h: 0.3, fontFace: FONT, fontSize: 10, color: dim });

  /** Puts a picture in a box, as large as fits without stretching. */
  const picture = async (slide: ReturnType<typeof pptx.addSlide>, data: string, x: number, y: number, w: number, h: number) => {
    const size = await imageSize(data);
    if (!size || h < 0.4) return;
    const scale = Math.min(w / size.w, h / size.h);
    const iw = size.w * scale;
    const ih = size.h * scale;
    slide.addImage({ data, x: x + (w - iw) / 2, y: y + (h - ih) / 2, w: iw, h: ih });
  };

  /** The answer printed in a box where the board space would be. */
  const answerBox = (slide: ReturnType<typeof pptx.addSlide>, text: string, x: number, y: number, w: number, h: number) => {
    if (h < 0.6) return;
    slide.addShape(pptx.ShapeType.roundRect, { x, y, w, h, rectRadius: 0.08, fill: { color: card }, line: { color: line, width: 1 } });
    slide.addShape(pptx.ShapeType.rect, { x, y: y + 0.12, w: 0.07, h: h - 0.24, fill: { color: accent }, line: { color: accent } });
    const lines = text.split('\n').map(l => l.trim()).filter(Boolean);
    slide.addText(lines.map(l => {
      const point = /^[-•*▪●]\s*/.test(l);
      return { text: point ? l.replace(/^[-•*▪●]\s*/, '') : l, options: { bullet: point ? { indent: 16 } : false, breakLine: true } };
    }), { x: x + 0.25, y: y + 0.12, w: w - 0.4, h: h - 0.24, fontFace: FONT, fontSize: 20, color: fg, valign: 'top', fit: 'shrink', paraSpaceAfter: 6 });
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
      slide.background = { color: bg };
      slide.addShape(pptx.ShapeType.rect, { x: 0, y: 0, w: W, h: 0.08, fill: { color: accent }, line: { color: accent } });
      slide.addText(s.question, { x: 1, y: 2.4, w: W - 2, h: 2.2, fontFace: FONT, fontSize: 40, bold: true, color: fg, align: 'center', valign: 'middle', fit: 'shrink' });
      slide.addText(deck.subject, { x: 1, y: 4.6, w: W - 2, h: 0.5, fontFace: FONT, fontSize: 16, color: accent, align: 'center', bold: true });
      foot(slide, page);
      return;
    }
    if (s.type === 'blank') {
      header(slide, slideLabel(deck, i));
      workArea(slide, 1.15);
      foot(slide, page);
      return;
    }
    if (s.type === 'points') {
      header(slide, slideLabel(deck, i));
      const w = s.image ? (W - 1) / 2 - 0.15 : W - 1;
      slide.addText(pointsOf(s.question).map(t => ({ text: t, options: { bullet: { indent: 18 }, breakLine: true } })), {
        x: 0.5, y: 1.1, w, h: H - 1.95, fontFace: FONT, fontSize: 24, color: fg, valign: 'top', fit: 'shrink', paraSpaceAfter: 10,
      });
      if (s.image) await picture(slide, s.image, 0.5 + w + 0.3, 1.1, w, H - 1.95);
      foot(slide, page);
      return;
    }

    header(slide, slideLabel(deck, i));
    const qh = withAnswer ? Math.min(questionHeight(s), s.image ? 1.3 : 1.5) : questionHeight(s);
    slide.addText(s.question, { x: 0.5, y: 1.1, w: W - 1, h: qh, fontFace: FONT, fontSize: 26, color: fg, valign: 'top', fit: 'shrink', paraSpaceAfter: 6 });
    let top = 1.1 + qh + 0.1;
    const options = s.options ?? [];
    if (options.length) {
      const colW = (W - 1.2) / 2;
      options.slice(0, 6).forEach((o, k) => {
        const col = k % 2;
        const row = Math.floor(k / 2);
        slide.addText(`(${String.fromCharCode(97 + k)})  ${o}`, {
          x: 0.5 + col * (colW + 0.2), y: top + row * 0.62, w: colW, h: 0.52, fontFace: FONT, fontSize: 18, color: fg,
          valign: 'middle', fit: 'shrink', fill: { color: card }, line: { color: line, width: 1 },
        });
      });
      top += Math.ceil(Math.min(options.length, 6) / 2) * 0.62 + 0.1;
    }
    if (s.image) {
      // The picture on the left, the answer or the board space on the right.
      const h = H - 0.75 - top;
      const w = (W - 1) / 2 - 0.15;
      await picture(slide, s.image, 0.5, top, w, h);
      if (withAnswer) answerBox(slide, s.answer, 0.5 + w + 0.3, top, w, h);
      else if (h >= 0.6) {
        slide.addShape(pptx.ShapeType.roundRect, {
          x: 0.5 + w + 0.3, y: top, w, h, rectRadius: 0.08, fill: { color: card }, line: { color: line, width: 1, dashType: 'dash' },
        });
      }
    } else if (withAnswer) {
      answerBox(slide, s.answer, 0.5, top, W - 1, H - 0.75 - top);
    } else {
      workArea(slide, top);
    }
    foot(slide, page);
  }

  const safe = deck.title.replace(/[\\/:*?"<>|]+/g, ' ').trim() || 'presentation';
  await pptx.writeFile({ fileName: `${safe}.pptx` });
}
