/** Teaching Studio data, as the API returns it. */

export type SlideType = 'title' | 'points' | 'question' | 'mcq' | 'numerical' | 'derivation' | 'concept' | 'diagram' | 'blank';
export type SlideSpace = 'small' | 'medium' | 'large';
/** Where the answer appears: only for the teacher (board space on the slide), on the slide after a click, or always on it. */
export type SlideShow = 'hidden' | 'click' | 'always';

/** Where the AI found the slide's figure in the uploaded PDF or photo: page (1 = first) and box as fractions of the page. */
export interface SlideFigure {
  page: number;
  left: number;
  top: number;
  width: number;
  height: number;
}

export interface TeachingSlide {
  type: SlideType;
  question: string;
  options?: string[] | null;
  /** The answer or explanation. Always in the presenter notes; on the slide too when {@link show} says so. */
  answer: string;
  space: SlideSpace;
  /** A picture on the slide (a diagram, a figure), as a data: URL. */
  image?: string | null;
  show?: SlideShow;
  /** Set by the AI for uploaded PDFs and photos until the figure is cut out into {@link image}. */
  figure?: SlideFigure | null;
  /** A diagram the AI drew (SVG), waiting to become the slide's picture. */
  drawing?: string | null;
}

export type DeckStyle = 'teach' | 'practice' | 'mixed';

export const DECK_STYLES: { value: DeckStyle; label: string; blurb: string }[] = [
  { value: 'teach', label: 'Teach', blurb: 'Explanations and diagrams on the slides, like a school presentation, with quick checks.' },
  { value: 'mixed', label: 'Teach, then practise', blurb: 'Each topic explained on the slides, then its questions.' },
  { value: 'practice', label: 'Practice', blurb: 'Questions to solve on the board; answers stay with the teacher.' },
];

export const SLIDE_SHOWS: { value: SlideShow; label: string; blurb: string }[] = [
  { value: 'always', label: 'On the slide', blurb: 'The class reads it on the slide.' },
  { value: 'click', label: 'On the slide after a click', blurb: 'The question first; the next click shows the answer.' },
  { value: 'hidden', label: 'Only for me', blurb: 'In your notes and phone; the slide keeps space for the board.' },
];

/** Whether the answer is on the slide right now. */
export function answerShown(slide: TeachingSlide, revealed: boolean): boolean {
  if (!slide.answer?.trim() || slide.type === 'title' || slide.type === 'blank' || slide.type === 'points') return false;
  return slide.show === 'always' || (slide.show === 'click' && revealed);
}

export interface TeachingDeck {
  id: string;
  title: string;
  subject: string;
  className: string;
  pattern: string;
  accent: string;
  theme: DeckTheme;
  convertedBy: 'AI' | 'Rules' | '';
  notes: string;
  /** What the teacher asked the AI for this deck; used again for AI changes. */
  instructions?: string;
  updatedAtUtc: string;
  /** When it was last published to students; null while private. */
  publishedAtUtc: string | null;
  /** Students also see the answers. */
  shareAnswers: boolean;
  /** Courses whose students can read it. */
  courseIds: string[];
  slides: TeachingSlide[];
  subjectId: string | null;
  chapterId: string | null;
  /** The syllabus chapter's title; empty when not linked. */
  chapter: string;
  /** The subject's slide format: numericals, diagrams or theory. */
  format: SlideFormat;
  visibility: DeckVisibility;
  owner: string;
  mine: boolean;
  /** This login may change it (its maker, or an admin). Others can present it and make a copy. */
  canEdit: boolean;
}

export type SlideFormat = 'numericals' | 'diagrams' | 'theory';
export type DeckVisibility = 'Draft' | 'Teachers' | 'Students';
export type TeachingAccess = 'None' | 'View' | 'Create';

export const SLIDE_FORMATS: { value: SlideFormat; label: string; blurb: string }[] = [
  { value: 'numericals', label: 'Numericals', blurb: 'Formulas, worked examples, derivations and practice problems with room to solve.' },
  { value: 'diagrams', label: 'Diagrams', blurb: 'Labelled diagrams, key terms, short explanations and quick checks.' },
  { value: 'theory', label: 'Theory', blurb: 'Key points, definitions, examples and summaries.' },
];

export const VISIBILITIES: { value: DeckVisibility; label: string; blurb: string }[] = [
  { value: 'Draft', label: 'Only me', blurb: 'A draft. Admins can still see it.' },
  { value: 'Teachers', label: 'Teachers', blurb: 'Teachers of this subject can open and present it.' },
  { value: 'Students', label: 'Teachers and students', blurb: 'Also study material for the students of the courses below.' },
];

/** One deck in the course library. */
export interface LibraryDeck {
  id: string;
  title: string;
  subjectId: string | null;
  chapterId: string | null;
  chapterTitle: string;
  accent: string;
  theme: DeckTheme;
  visibility: DeckVisibility;
  updatedAtUtc: string;
  owner: string;
  mine: boolean;
  canEdit: boolean;
  slideCount: number;
}

/** A course's library: subjects, their syllabus chapters with decks, and decks not tied to a subject. */
export interface TeachingLibrary {
  courses: { id: string; name: string }[];
  courseId: string | null;
  subjects: {
    id: string;
    name: string;
    format: SlideFormat;
    chapters: { id: string; title: string; done: boolean; decks: LibraryDeck[] }[];
    other: LibraryDeck[];
  }[];
  general: LibraryDeck[];
}

/** Courses with their subjects, and subjects with their format: for linking a deck. */
export interface TeachingOptions {
  courses: { id: string; name: string; subjectIds: string[] }[];
  subjects: { id: string; name: string; slideFormat: SlideFormat; deckStyle?: DeckStyle }[];
}

/** What a slide needs to be drawn: the deck's look and its slides. */
export type SlideDeck = Pick<TeachingDeck, 'title' | 'subject' | 'className' | 'pattern' | 'accent' | 'theme' | 'slides'>;

export interface TeachingDeckRow {
  id: string;
  title: string;
  subject: string;
  className: string;
  pattern: string;
  accent: string;
  theme: DeckTheme;
  convertedBy: string;
  updatedAtUtc: string;
  owner: string;
  slideCount: number;
  /** How many courses it is published to (0: private). */
  publishedCourses: number;
  subjectId: string | null;
  chapterId: string | null;
  chapter: string;
  visibility: DeckVisibility;
  /** How many courses it belongs to. */
  courses: number;
  mine: boolean;
  canEdit: boolean;
}

export type AiTierKey = 'quick' | 'balanced' | 'best';

/** A choice of AI model. `typical` is the credits a 20-question typed chapter uses on it. */
export interface AiTier {
  key: AiTierKey;
  label: string;
  blurb: string;
  allowed: boolean;
  typical: number;
}

/** The academy's AI credits (1 credit = ₹1 of AI cost). `monthly` and `available` are null on an unlimited plan. */
export interface AiCredits {
  monthly: number | null;
  monthlyUsed: number;
  topUp: number;
  debt: number;
  held: number;
  available: number | null;
  teacherCap: number | null;
  teacherUsed: number;
  topUpCredits: number;
}

export interface TeachingStatus {
  /** This login's teaching studio right; Super Admins and Admins always have Create. */
  access: TeachingAccess;
  canCreate: boolean;
  aiEnabled: boolean;
  credits: AiCredits;
  defaultTier: AiTierKey;
  tiers: AiTier[];
  /** Super Admins and Admins: may change the default model and the per-teacher limit. */
  canManage: boolean;
  maxFileMb: number;
  maxSlides: number;
  /** Notes longer than this many characters go to the AI in parts. */
  partChars: number;
  /** PDFs longer than this many pages go to the AI in parts. */
  pagesPerPart: number;
}

/** How many requests the AI gets for some notes: one when they fit, else one per part of text and of PDF pages. */
export function aiParts(chars: number, pdfPages: number, photo: boolean, partChars: number, pagesPerPart: number): number {
  if (chars <= partChars && pdfPages <= pagesPerPart) return 1;
  return Math.ceil(chars / partChars) + Math.ceil(pdfPages / pagesPerPart) + (photo && pdfPages === 0 ? 1 : 0);
}

/** Credits left for this teacher: the academy's balance, or their own monthly limit if that is lower. */
export function creditsLeft(c: AiCredits): number | null {
  const own = c.teacherCap === null ? null : Math.max(0, c.teacherCap - c.teacherUsed);
  if (c.available === null) return own;
  return own === null ? c.available : Math.min(c.available, own);
}

/** The 409 a conversion gets when the credits left do not cover it, with what the teacher can do instead. */
export interface CreditShortfall {
  error: string;
  code: 'ai_credits_low' | 'ai_teacher_cap';
  estimate: number;
  available: number;
  cheaper: { key: AiTierKey; label: string; credits: number } | null;
  split: boolean;
  canTopUp: boolean;
}

export const SLIDE_TYPES: { value: SlideType; label: string }[] = [
  { value: 'question', label: 'Question' },
  { value: 'points', label: 'Key points' },
  { value: 'mcq', label: 'Multiple choice' },
  { value: 'numerical', label: 'Numerical' },
  { value: 'derivation', label: 'Derivation / proof' },
  { value: 'concept', label: 'Concept check' },
  { value: 'diagram', label: 'Diagram' },
  { value: 'title', label: 'Section title' },
  { value: 'blank', label: 'Blank board' },
];

export const SUBJECTS = ['Physics', 'Chemistry', 'Mathematics', 'Biology', 'Science', 'Accountancy', 'Economics', 'English', 'Hindi', 'Computer Science'];

export const ACCENTS = ['#f3c86b', '#79dfb8', '#c5a5ff', '#a1e38e', '#7cc4ff', '#ffb38a', '#ff8fa3', '#5a48d8'];

/** Slides that are not questions: they carry a name instead of a number. */
const UNNUMBERED: SlideType[] = ['title', 'blank', 'points', 'concept', 'diagram'];

/** The question number shown on a slide: titles, key points, concepts, diagrams and blank boards are not numbered. */
export function questionNumber(slides: TeachingSlide[], index: number): number {
  return slides.slice(0, index + 1).filter(s => !UNNUMBERED.includes(s.type)).length;
}

/** The label in a slide's corner: "Q 03", "KEY POINTS", or a blank board's name. */
/**
 * Splits text at subscripts written the way the AI and teachers type them: "F_y", "v_av", "r_{max}". Unicode has no
 * subscript y, z or f, so these are drawn as real subscripts (HTML <sub>, PowerPoint subscript runs) instead of
 * showing the underscore. Only a short subscript after a single letter (with or without an accent), a digit or a
 * bracket counts, so words joined by an underscore are left as they are.
 */
export function textParts(text: string): { text: string; sub: boolean }[] {
  const parts: { text: string; sub: boolean }[] = [];
  const pattern = /(?<=(?:^|[^\p{L}])\p{L}[\u0300-\u036f\u20d0-\u20ff]*|[\p{N})\]])_(?:\{([^{}\n]{1,12})\}|([\p{L}0-9]{1,4})(?![\p{L}0-9_]))/gu;
  let last = 0;
  for (const m of text.matchAll(pattern)) {
    if (m.index! > last) parts.push({ text: text.slice(last, m.index), sub: false });
    parts.push({ text: m[1] ?? m[2], sub: true });
    last = m.index! + m[0].length;
  }
  if (last < text.length || !parts.length) parts.push({ text: text.slice(last), sub: false });
  return parts;
}

export function slideLabel(deck: Pick<SlideDeck, 'pattern' | 'slides'>, index: number): string {
  const s = deck.slides[index];
  if (!s || s.type === 'title') return '';
  if (s.type === 'blank') return (s.question.trim() || 'BOARD').toUpperCase().slice(0, 30);
  if (s.type === 'points') return 'KEY POINTS';
  if (s.type === 'concept') return 'CONCEPT';
  if (s.type === 'diagram') return 'DIAGRAM';
  return `${deck.pattern} ${String(questionNumber(deck.slides, index)).padStart(2, '0')}`;
}

const BULLET = /^\s*(?:[-•*▪●]|\d{1,2}[.)])\s*/;

/** A key-points slide's points: one per line, without any bullet the teacher typed. */
export function pointsOf(text: string): string[] {
  return text.split('\n').map(l => l.replace(BULLET, '').trim()).filter(Boolean);
}

/**
 * What a key-points slide shows: an optional heading (a first line without a bullet, followed by bulleted lines)
 * and its points. A slide whose points were left in the answer, with only a heading on the slide, shows them too.
 */
export function pointsSlide(slide: Pick<TeachingSlide, 'question' | 'answer'>): { heading: string; points: string[] } {
  const lines = (slide.question ?? '').split('\n').map(l => l.trim()).filter(Boolean);
  const answer = (slide.answer ?? '').split('\n').map(l => l.trim()).filter(Boolean);
  if (lines.length <= 1 && answer.length >= 2) return { heading: lines[0] ?? '', points: pointsOf(answer.join('\n')) };
  if (lines.length >= 2 && !BULLET.test(lines[0]) && lines.slice(1).some(l => BULLET.test(l))) {
    return { heading: lines[0], points: pointsOf(lines.slice(1).join('\n')) };
  }
  return { heading: '', points: pointsOf(lines.join('\n')) };
}

/** A colour template for slides and downloads. Colours are hex without "#" for PowerPoint, with it for screens. */
export interface SlideTemplate {
  value: DeckTheme;
  label: string;
  /** A light background: ink and highlights are picked to show on it. */
  light: boolean;
  bg: string;
  fg: string;
  /** Secondary text: footer, captions. */
  dim: string;
  /** Lines and borders. */
  line: string;
  /** Boxes: options, answers, the work area. */
  card: string;
  /** The accent the template suggests; the teacher can pick another. */
  accent: string;
}

export type DeckTheme = 'Dark' | 'Light' | 'Green' | 'Navy' | 'Maroon' | 'Graphite' | 'Purple' | 'Teal' | 'Cream' | 'Sky' | 'Mint' | 'Rose';

export const SLIDE_TEMPLATES: SlideTemplate[] = [
  { value: 'Dark', label: 'Blackboard', light: false, bg: '#101b2c', fg: '#ffffff', dim: '#9fb0c8', line: '#33476a', card: '#17263d', accent: '#f3c86b' },
  { value: 'Green', label: 'Green board', light: false, bg: '#1d3a2c', fg: '#f5f2e8', dim: '#b8cbb9', line: '#3e6a54', card: '#25493a', accent: '#f6d365' },
  { value: 'Navy', label: 'Royal navy', light: false, bg: '#0e1d4a', fg: '#ffffff', dim: '#a9b7de', line: '#31478a', card: '#172a5f', accent: '#5ec8f2' },
  { value: 'Maroon', label: 'Maroon', light: false, bg: '#3a0d17', fg: '#fff6f1', dim: '#d9b5b5', line: '#6c2a37', card: '#4b1622', accent: '#f7c45a' },
  { value: 'Graphite', label: 'Graphite', light: false, bg: '#1d1f24', fg: '#f3f3f3', dim: '#a9acb5', line: '#44474f', card: '#2a2c33', accent: '#ff7a59' },
  { value: 'Purple', label: 'Purple night', light: false, bg: '#23124a', fg: '#ffffff', dim: '#c4b6e7', line: '#4b3486', card: '#311c61', accent: '#ffd166' },
  { value: 'Teal', label: 'Deep teal', light: false, bg: '#0a3a40', fg: '#effcfb', dim: '#a7d2cf', line: '#2a6a70', card: '#114a50', accent: '#ffb703' },
  { value: 'Light', label: 'Whiteboard', light: true, bg: '#ffffff', fg: '#17243a', dim: '#5b6478', line: '#c9d2de', card: '#f3f6fa', accent: '#5a48d8' },
  { value: 'Cream', label: 'Cream paper', light: true, bg: '#fbf6ea', fg: '#2b2417', dim: '#7a6c4f', line: '#d9c9a3', card: '#f2e9d4', accent: '#c0392b' },
  { value: 'Sky', label: 'Sky blue', light: true, bg: '#eef6ff', fg: '#0f2440', dim: '#4f6688', line: '#c4d8f0', card: '#ffffff', accent: '#1e6fd9' },
  { value: 'Mint', label: 'Mint', light: true, bg: '#eefaf4', fg: '#12352a', dim: '#4b6f60', line: '#bfe3d0', card: '#ffffff', accent: '#0f9d6e' },
  { value: 'Rose', label: 'Rose', light: true, bg: '#fff1f4', fg: '#3a1420', dim: '#7d4b58', line: '#f2c4cf', card: '#ffffff', accent: '#d6336c' },
];

export function templateOf(theme: string | null | undefined): SlideTemplate {
  return SLIDE_TEMPLATES.find(t => t.value === theme) ?? SLIDE_TEMPLATES[0];
}

/** Text that reads on the accent: dark on light accents, white on dark ones. */
export function textOnAccent(accent: string): string {
  const hex = (accent || '#f3c86b').replace('#', '');
  const [r, g, b] = [0, 2, 4].map(i => parseInt(hex.slice(i, i + 2), 16) || 0);
  return 0.299 * r + 0.587 * g + 0.114 * b > 150 ? '#101b2c' : '#ffffff';
}

/** The academy line in a slide's footer: name | short address | phone. */
export function academyLine(academy: { name: string; address?: string | null; phone?: string | null }): string {
  return [academy.name, academy.address, academy.phone].map(p => (p ?? '').trim()).filter(Boolean).join('  |  ');
}

/** Largest slide picture, as data: URL characters (the server's limit). */
export const MAX_IMAGE_CHARS = 900_000;

/** Shrinks a picture in the browser so it fits on a slide and under the size limit. */
export async function slideImage(file: File): Promise<string> {
  const url = URL.createObjectURL(file);
  try {
    const img = await new Promise<HTMLImageElement>((resolve, reject) => {
      const i = new Image();
      i.onload = () => resolve(i);
      i.onerror = () => reject(new Error('That file is not a picture we can read.'));
      i.src = url;
    });
    return canvasToSlideImage(img, file.type === 'image/png');
  } finally {
    URL.revokeObjectURL(url);
  }
}

/** A picture (image or canvas) as a data URL small enough for a slide, scaled down as needed. */
export function canvasToSlideImage(source: HTMLImageElement | HTMLCanvasElement, png: boolean): string {
  const w = source instanceof HTMLImageElement ? source.naturalWidth : source.width;
  const h = source instanceof HTMLImageElement ? source.naturalHeight : source.height;
  for (const max of [1600, 1280, 1024, 800, 640]) {
    const scale = Math.min(1, max / Math.max(w, h));
    const canvas = document.createElement('canvas');
    canvas.width = Math.max(1, Math.round(w * scale));
    canvas.height = Math.max(1, Math.round(h * scale));
    const ctx = canvas.getContext('2d')!;
    if (!png) { ctx.fillStyle = '#fff'; ctx.fillRect(0, 0, canvas.width, canvas.height); }
    ctx.drawImage(source, 0, 0, canvas.width, canvas.height);
    for (const type of png ? ['image/png', 'image/jpeg'] : ['image/jpeg']) {
      const data = canvas.toDataURL(type, 0.85);
      if (data.length <= MAX_IMAGE_CHARS) return data;
    }
  }
  throw new Error('That picture is too large. Try a smaller one.');
}

/** A live presentation: the slide on the board (0 is the cover), blanked or not, and who is connected. */
export interface LiveState {
  slide: number;
  blank: boolean;
  /** A show-on-click slide's answer is on the board. */
  revealed?: boolean;
  clearCount: number;
  boards: number;
  remotes: number;
}

/** A deck published to the student's course, as the student portal lists it. */
export interface StudentNoteRow {
  id: string;
  title: string;
  subject: string;
  className: string;
  accent: string;
  theme: DeckTheme;
  pattern: string;
  shareAnswers: boolean;
  publishedAtUtc: string;
  updatedAtUtc: string;
  teacher: string;
  slideCount: number;
  /** The syllabus chapter, and its place in the syllabus (null when not linked). */
  chapter: string;
  chapterPosition: number | null;
}

export interface StudentNote extends SlideDeck {
  id: string;
  shareAnswers: boolean;
  publishedAtUtc: string;
  updatedAtUtc: string;
  /** Classes the teacher shared, with what they wrote on the slides. */
  classes: StudentClassRow[];
}

/** A class taught from a deck, with the teacher's writing saved slide by slide. */
export interface TeachingSessionRow {
  id: string;
  deckId: string;
  /** Optional name; empty shows the date. */
  title: string;
  /** Students the deck is published to can see it. */
  shared: boolean;
  /** How many slides have writing on them. */
  inkSlides: number;
  createdAtUtc: string;
  updatedAtUtc: string;
}

/** A class as it was taught: the deck at the time (answers included for the teacher) and the writing per slide. */
export interface TeachingClass {
  session: TeachingSessionRow;
  deck: SlideDeck;
  /** Presenter slide number (0 is the cover) to strokes; see teaching-ink.ts. */
  ink: Record<string, import('./teaching-ink').Stroke[]>;
}

/** A class a teacher shared, as listed on the student's notes page. */
export interface StudentClassRow {
  id: string;
  title: string;
  createdAtUtc: string;
  inkSlides: number;
}

/** A shared class for the student: answers only when the teacher shares them. */
export interface StudentClass {
  session: StudentClassRow;
  deck: SlideDeck;
  shareAnswers: boolean;
  ink: Record<string, import('./teaching-ink').Stroke[]>;
}
