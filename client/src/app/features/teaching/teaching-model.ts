/** Teaching Studio data, as the API returns it. */

export type SlideType = 'title' | 'question' | 'mcq' | 'numerical' | 'derivation' | 'concept' | 'diagram' | 'blank';
export type SlideSpace = 'small' | 'medium' | 'large';

export interface TeachingSlide {
  type: SlideType;
  question: string;
  options?: string[] | null;
  /** Private to the teacher: goes into the PowerPoint's presenter notes, never onto the slide. */
  answer: string;
  space: SlideSpace;
}

export interface TeachingDeck {
  id: string;
  title: string;
  subject: string;
  className: string;
  pattern: string;
  accent: string;
  theme: 'Dark' | 'Light';
  convertedBy: 'AI' | 'Rules' | '';
  notes: string;
  updatedAtUtc: string;
  /** When it was last published to students; null while private. */
  publishedAtUtc: string | null;
  /** Students also see the answers. */
  shareAnswers: boolean;
  /** Courses whose students can read it. */
  courseIds: string[];
  slides: TeachingSlide[];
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
  theme: 'Dark' | 'Light';
  convertedBy: string;
  updatedAtUtc: string;
  owner: string;
  slideCount: number;
  /** How many courses it is published to (0: private). */
  publishedCourses: number;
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
  aiEnabled: boolean;
  credits: AiCredits;
  defaultTier: AiTierKey;
  tiers: AiTier[];
  /** Super Admins and Admins: may change the default model and the per-teacher limit. */
  canManage: boolean;
  maxFileMb: number;
  maxSlides: number;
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

/** The question number shown on a slide: titles and blank boards are not numbered. */
export function questionNumber(slides: TeachingSlide[], index: number): number {
  return slides.slice(0, index + 1).filter(s => s.type !== 'title' && s.type !== 'blank').length;
}

/** A live presentation: the slide on the board (0 is the cover), blanked or not, and who is connected. */
export interface LiveState {
  slide: number;
  blank: boolean;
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
  theme: 'Dark' | 'Light';
  pattern: string;
  shareAnswers: boolean;
  publishedAtUtc: string;
  updatedAtUtc: string;
  teacher: string;
  slideCount: number;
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
