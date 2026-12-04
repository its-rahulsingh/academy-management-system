import { Component, ElementRef, effect, input, viewChild } from '@angular/core';
import { SlideDeck } from './teaching-model';
import { TeachingSlideComponent } from './teaching-slide';

export type Tool = 'pen' | 'highlighter' | 'eraser' | 'off';

/** One line of ink. Points are fractions of the slide's width and height, so ink stays in place at any size. */
export interface Stroke {
  tool: Tool;
  color: string;
  /** Line width as a fraction of the slide's width. */
  size: number;
  points: number[];
}

/** A class's writing: presenter slide number (0 is the cover, k is the deck's slide k - 1) to its strokes. */
export type InkMap = Record<string, Stroke[]>;

export const DARK_INK = ['#ffffff', '#f3c86b', '#ff7a7a', '#79dfb8', '#7cc4ff'];
export const LIGHT_INK = ['#17243a', '#d93636', '#1e6fd9', '#1f9d63', '#e08a00'];
export const SIZES: Record<Tool, number> = { pen: 0.0028, highlighter: 0.016, eraser: 0.03, off: 0 };

/** Draws one stroke on a canvas of w × h (in the context's units). The eraser cuts through earlier ink on the same canvas. */
export function paintStroke(ctx: CanvasRenderingContext2D, s: Stroke, w: number, h: number): void {
  const p = s.points;
  if (p.length < 2) return;
  ctx.save();
  ctx.globalCompositeOperation = s.tool === 'eraser' ? 'destination-out' : 'source-over';
  ctx.globalAlpha = s.tool === 'highlighter' ? 0.35 : 1;
  ctx.strokeStyle = s.tool === 'eraser' ? '#000' : s.color;
  ctx.lineWidth = Math.max(1.5, s.size * w);
  ctx.lineCap = 'round';
  ctx.lineJoin = 'round';
  ctx.beginPath();
  ctx.moveTo(p[0] * w, p[1] * h);
  if (p.length === 2) {
    ctx.lineTo(p[0] * w + 0.1, p[1] * h + 0.1);
  } else {
    // Smooth the line through the midpoints of the sampled points.
    for (let i = 2; i < p.length - 2; i += 2) {
      const mx = ((p[i] + p[i + 2]) / 2) * w;
      const my = ((p[i + 1] + p[i + 3]) / 2) * h;
      ctx.quadraticCurveTo(p[i] * w, p[i + 1] * h, mx, my);
    }
    ctx.lineTo(p[p.length - 2] * w, p[p.length - 1] * h);
  }
  ctx.stroke();
  ctx.restore();
}

/** Sizes the canvas to its box on screen (sharp on high-density screens) and draws the strokes on it. */
export function drawInk(canvas: HTMLCanvasElement, strokes: readonly Stroke[]): void {
  const w = canvas.clientWidth;
  const h = canvas.clientHeight;
  const dpr = window.devicePixelRatio || 1;
  if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
    canvas.width = Math.round(w * dpr);
    canvas.height = Math.round(h * dpr);
  }
  const ctx = canvas.getContext('2d');
  if (!ctx) return;
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);
  for (const s of strokes) paintStroke(ctx, s, w, h);
}

/** Strokes ready to send: points rounded to 4 places (a tenth of a pixel on a 4K board) to keep the saved writing small. */
export function compactStrokes(strokes: readonly Stroke[]): Stroke[] {
  return strokes
    .filter(s => s.points.length >= 2)
    .map(s => ({ tool: s.tool, color: s.color, size: s.size, points: s.points.map(n => Math.round(n * 10000) / 10000) }));
}

/** How many slides of a class have writing on them. */
export function inkedSlides(ink: InkMap | null | undefined): number {
  return Object.values(ink ?? {}).filter(list => list?.length).length;
}

/**
 * A slide with a class's writing on top, drawn exactly where the teacher wrote it on the board.
 * The slide is drawn flat, as in the presentation, so the writing lines up at any width.
 */
@Component({
  selector: 'app-teaching-inked-slide',
  imports: [TeachingSlideComponent],
  template: `
    <div class="tis">
      <app-teaching-slide [deck]="deck()" [index]="index()" [academyName]="academyName()" [logoUrl]="logoUrl()" [flat]="true" />
      <canvas #ink aria-hidden="true"></canvas>
    </div>
  `,
  styles: [`
    :host { display: block; }
    .tis { position: relative; border-radius: 12px; overflow: hidden; }
    canvas { position: absolute; inset: 0; width: 100%; height: 100%; pointer-events: none; }
  `],
})
export class TeachingInkedSlideComponent {
  readonly deck = input.required<SlideDeck>();
  /** Which slide; -1 is the cover. */
  readonly index = input(0);
  readonly academyName = input('');
  readonly logoUrl = input<string | null>(null);
  readonly strokes = input<readonly Stroke[] | null | undefined>([]);

  private readonly canvas = viewChild.required<ElementRef<HTMLCanvasElement>>('ink');

  constructor() {
    effect(onCleanup => {
      const canvas = this.canvas().nativeElement;
      const strokes = this.strokes() ?? [];
      const draw = () => drawInk(canvas, strokes);
      draw();
      if (typeof ResizeObserver === 'undefined') return;
      const observer = new ResizeObserver(draw);
      observer.observe(canvas);
      onCleanup(() => observer.disconnect());
    });
  }
}
