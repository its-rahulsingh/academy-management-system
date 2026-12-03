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

export interface TeachingStatus {
  aiEnabled: boolean;
  /** AI conversions a month on the academy's plan; null is unlimited. */
  aiLimit: number | null;
  aiUsed: number;
  maxFileMb: number;
  maxSlides: number;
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
}
