import { Component, ElementRef, OnInit, computed, input, output, signal, viewChild } from '@angular/core';
import { canvasToSlideImage } from './teaching-model';

type Box = { left: number; top: number; width: number; height: number };

/** Loads a picture (a data URL) into a canvas on a white background. */
export async function pictureCanvas(src: string): Promise<HTMLCanvasElement> {
  const img = await new Promise<HTMLImageElement>((resolve, reject) => {
    const i = new Image();
    i.onload = () => resolve(i);
    i.onerror = () => reject(new Error('The picture could not be opened.'));
    i.src = src;
  });
  const canvas = document.createElement('canvas');
  canvas.width = img.naturalWidth;
  canvas.height = img.naturalHeight;
  const ctx = canvas.getContext('2d')!;
  ctx.fillStyle = '#fff';
  ctx.fillRect(0, 0, canvas.width, canvas.height);
  ctx.drawImage(img, 0, 0);
  return canvas;
}

function blank(w: number, h: number): { canvas: HTMLCanvasElement; ctx: CanvasRenderingContext2D } {
  const canvas = document.createElement('canvas');
  canvas.width = Math.max(1, Math.round(w));
  canvas.height = Math.max(1, Math.round(h));
  const ctx = canvas.getContext('2d')!;
  ctx.fillStyle = '#fff';
  ctx.fillRect(0, 0, canvas.width, canvas.height);
  return { canvas, ctx };
}

export function cropCanvas(src: HTMLCanvasElement, b: Box): HTMLCanvasElement {
  const sx = Math.round(b.left * src.width), sy = Math.round(b.top * src.height);
  const sw = Math.max(1, Math.round(b.width * src.width)), sh = Math.max(1, Math.round(b.height * src.height));
  const { canvas, ctx } = blank(sw, sh);
  ctx.drawImage(src, sx, sy, sw, sh, 0, 0, sw, sh);
  return canvas;
}

export function rotateCanvas(src: HTMLCanvasElement, clockwise: boolean): HTMLCanvasElement {
  const { canvas, ctx } = blank(src.height, src.width);
  ctx.translate(canvas.width / 2, canvas.height / 2);
  ctx.rotate((clockwise ? 1 : -1) * Math.PI / 2);
  ctx.drawImage(src, -src.width / 2, -src.height / 2);
  return canvas;
}

export function flipCanvas(src: HTMLCanvasElement, horizontal: boolean): HTMLCanvasElement {
  const { canvas, ctx } = blank(src.width, src.height);
  if (horizontal) { ctx.translate(src.width, 0); ctx.scale(-1, 1); } else { ctx.translate(0, src.height); ctx.scale(1, -1); }
  ctx.drawImage(src, 0, 0);
  return canvas;
}

/**
 * Cleans a scanned or photographed page: greyish paper turns white, faint marks such as light watermarks and
 * show-through from the back of the page disappear, and the ink gets darker. Colours are kept.
 */
export function cleanCanvas(src: HTMLCanvasElement, strength = 0.5): HTMLCanvasElement {
  const { canvas, ctx } = blank(src.width, src.height);
  ctx.drawImage(src, 0, 0);
  const data = ctx.getImageData(0, 0, canvas.width, canvas.height);
  const px = data.data;
  // Paper is the brightest common tone; everything at or above "white" becomes pure white.
  const hist = new Array<number>(256).fill(0);
  for (let i = 0; i < px.length; i += 4) hist[Math.round(0.299 * px[i] + 0.587 * px[i + 1] + 0.114 * px[i + 2])]++;
  let paper = 255;
  for (let v = 255, seen = 0, total = px.length / 4; v > 0; v--) {
    seen += hist[v];
    if (seen > total * 0.25) { paper = v; break; }
  }
  const white = Math.max(120, paper - Math.round(60 * strength));
  const black = Math.round(70 * strength);
  const scale = 255 / Math.max(1, white - black);
  for (let i = 0; i < px.length; i += 4) {
    for (let c = 0; c < 3; c++) px[i + c] = Math.max(0, Math.min(255, (px[i + c] - black) * scale));
  }
  ctx.putImageData(data, 0, 0);
  return canvas;
}

/** Cuts away plain white (or near-white) margins round the picture. */
export function trimCanvas(src: HTMLCanvasElement): HTMLCanvasElement {
  const ctx = src.getContext('2d')!;
  const { data } = ctx.getImageData(0, 0, src.width, src.height);
  const ink = (x: number, y: number) => {
    const i = (y * src.width + x) * 4;
    return data[i] < 235 || data[i + 1] < 235 || data[i + 2] < 235;
  };
  let top = 0, bottom = src.height - 1, left = 0, right = src.width - 1;
  const rowHas = (y: number) => { for (let x = 0; x < src.width; x += 2) if (ink(x, y)) return true; return false; };
  const colHas = (x: number) => { for (let y = top; y <= bottom; y += 2) if (ink(x, y)) return true; return false; };
  while (top < bottom && !rowHas(top)) top++;
  while (bottom > top && !rowHas(bottom)) bottom--;
  while (left < right && !colHas(left)) left++;
  while (right > left && !colHas(right)) right--;
  const pad = Math.round(Math.max(src.width, src.height) * 0.02);
  top = Math.max(0, top - pad); left = Math.max(0, left - pad);
  bottom = Math.min(src.height - 1, bottom + pad); right = Math.min(src.width - 1, right + pad);
  if (right - left < 10 || bottom - top < 10) return src;
  return cropCanvas(src, { left: left / src.width, top: top / src.height, width: (right - left + 1) / src.width, height: (bottom - top + 1) / src.height });
}

/**
 * Edits a slide's picture: crop by dragging a box, rotate, flip, clean up a scan, trim white edges, undo, and go
 * back to the picture as it was when the editor opened (or to the original cut from the notes, when given).
 */
@Component({
  selector: 'app-teaching-picture',
  template: `
    <div class="modal-backdrop" (click)="closed.emit()">
      <div class="modal modal-wide tpe" role="dialog" aria-modal="true" aria-label="Edit picture" (click)="$event.stopPropagation()">
        <div class="modal-header">
          <h2>Edit picture</h2>
          <button type="button" (click)="closed.emit()" aria-label="Close">✕</button>
        </div>
        <div class="modal-body">
          <div class="tpe-tools">
            <button type="button" class="secondary" [class.active]="cropping()" (click)="toggleCrop()">✂ Crop</button>
            <button type="button" class="secondary" (click)="apply(rotate(false))" [disabled]="busy()">⟲ Rotate left</button>
            <button type="button" class="secondary" (click)="apply(rotate(true))" [disabled]="busy()">⟳ Rotate right</button>
            <button type="button" class="secondary" (click)="apply(flip(true))" [disabled]="busy()">⇋ Flip</button>
            <button type="button" class="secondary" (click)="apply(trim())" [disabled]="busy()">Trim white edges</button>
            <button type="button" class="secondary" (click)="apply(clean())" [disabled]="busy()" title="Whitens the paper and removes faint watermarks">Clean up scan</button>
          </div>
          @if (cropping()) {
            <p class="helper">Drag across the picture to choose what to keep, then press <b>Apply crop</b>.</p>
          }
          <div class="tpe-stage">
            @if (src()) {
              <div class="tpe-frame" [class.cropping]="cropping()" (pointerdown)="startBox($event)" (pointermove)="moveBox($event)" (pointerup)="endBox($event)">
                <img #picture [src]="src()" alt="Picture being edited" draggable="false" />
                @if (cropping() && box(); as b) {
                  <div class="tpe-box" [style.left.%]="b.left * 100" [style.top.%]="b.top * 100" [style.width.%]="b.width * 100" [style.height.%]="b.height * 100"></div>
                }
              </div>
            }
          </div>
          <p class="helper">{{ sizeLabel() }}</p>
          @if (error()) { <p class="error-text">{{ error() }}</p> }
        </div>
        <div class="modal-footer">
          <button type="button" class="secondary" (click)="undo()" [disabled]="busy() || !history().length">Undo</button>
          <button type="button" class="secondary" (click)="reset()" [disabled]="busy() || !changed()">Reset</button>
          @if (original() && original() !== image()) {
            <button type="button" class="secondary" (click)="restoreOriginal()" [disabled]="busy()">Original from notes</button>
          }
          <span class="tpe-gap"></span>
          @if (cropping()) {
            <button type="button" class="primary" (click)="applyCrop()" [disabled]="busy() || !box()">Apply crop</button>
          } @else {
            <button type="button" class="primary" (click)="save()" [disabled]="busy()">Use this picture</button>
          }
        </div>
      </div>
    </div>
  `,
  styles: `
    .tpe { max-width: 920px; }
    .tpe-tools { display: flex; flex-wrap: wrap; gap: 8px; margin: 10px 0; }
    .tpe-tools button.active { outline: 2px solid var(--primary, #5a48d8); }
    .tpe-stage { display: grid; place-items: center; background: repeating-conic-gradient(#eef0f5 0 25%, #fff 0 50%) 0 0 / 18px 18px; border-radius: 10px; padding: 12px; min-height: 240px; }
    .tpe-frame { position: relative; display: inline-block; line-height: 0; overflow: hidden; touch-action: none; user-select: none; }
    .tpe-frame.cropping { cursor: crosshair; }
    .tpe-frame img { max-width: 100%; max-height: 58vh; box-shadow: 0 1px 6px #0002; }
    .tpe-box { position: absolute; border: 2px dashed #5a48d8; box-shadow: 0 0 0 9999px #13162299; pointer-events: none; }
    .tpe-gap { flex: 1; }
  `,
})
export class TeachingPictureComponent implements OnInit {
  /** The picture on the slide now. */
  readonly image = input.required<string>();
  /** The picture as first cut from the notes, if known: the teacher can go back to it. */
  readonly original = input<string | null>(null);
  readonly saved = output<string>();
  readonly closed = output<void>();

  private readonly picture = viewChild<ElementRef<HTMLImageElement>>('picture');
  private canvas: HTMLCanvasElement | null = null;
  protected readonly src = signal('');
  protected readonly size = signal({ w: 0, h: 0 });
  protected readonly history = signal<HTMLCanvasElement[]>([]);
  protected readonly cropping = signal(false);
  protected readonly box = signal<Box | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly changed = computed(() => this.history().length > 0);
  protected readonly sizeLabel = computed(() => `${this.size().w} × ${this.size().h} pixels`);
  private dragFrom: { x: number; y: number } | null = null;

  async ngOnInit(): Promise<void> {
    await this.load(this.image(), false);
  }

  private async load(dataUrl: string, remember: boolean): Promise<void> {
    try {
      const next = await pictureCanvas(dataUrl);
      if (remember && this.canvas) this.history.update(h => [...h, this.canvas!]);
      this.show(next);
    } catch (e) {
      this.error.set((e as Error).message);
    }
  }

  private show(canvas: HTMLCanvasElement): void {
    this.canvas = canvas;
    this.size.set({ w: canvas.width, h: canvas.height });
    this.src.set(canvas.toDataURL('image/png'));
    this.box.set(null);
  }

  protected rotate(clockwise: boolean) { return (c: HTMLCanvasElement) => rotateCanvas(c, clockwise); }
  protected flip(horizontal: boolean) { return (c: HTMLCanvasElement) => flipCanvas(c, horizontal); }
  protected trim() { return (c: HTMLCanvasElement) => trimCanvas(c); }
  protected clean() { return (c: HTMLCanvasElement) => cleanCanvas(c, 0.5); }

  protected apply(change: (c: HTMLCanvasElement) => HTMLCanvasElement): void {
    if (!this.canvas) return;
    this.busy.set(true);
    // Let the button show it is busy before a large picture is processed.
    setTimeout(() => {
      try {
        const before = this.canvas!;
        const next = change(before);
        if (next !== before) {
          this.history.update(h => [...h, before]);
          this.show(next);
        }
      } finally {
        this.busy.set(false);
      }
    });
  }

  protected toggleCrop(): void {
    this.cropping.update(v => !v);
    this.box.set(null);
  }

  private point(event: PointerEvent): { x: number; y: number } | null {
    const img = this.picture()?.nativeElement;
    if (!img) return null;
    const r = img.getBoundingClientRect();
    return {
      x: Math.max(0, Math.min(1, (event.clientX - r.left) / r.width)),
      y: Math.max(0, Math.min(1, (event.clientY - r.top) / r.height)),
    };
  }

  protected startBox(event: PointerEvent): void {
    if (!this.cropping()) return;
    this.dragFrom = this.point(event);
    (event.currentTarget as HTMLElement).setPointerCapture(event.pointerId);
    this.box.set(null);
  }

  protected moveBox(event: PointerEvent): void {
    if (!this.dragFrom) return;
    const p = this.point(event);
    if (!p) return;
    const a = this.dragFrom;
    this.box.set({ left: Math.min(a.x, p.x), top: Math.min(a.y, p.y), width: Math.abs(p.x - a.x), height: Math.abs(p.y - a.y) });
  }

  protected endBox(event: PointerEvent): void {
    if (!this.dragFrom) return;
    this.moveBox(event);
    this.dragFrom = null;
    const b = this.box();
    if (b && (b.width < 0.02 || b.height < 0.02)) this.box.set(null);
  }

  protected applyCrop(): void {
    const b = this.box();
    if (!b) return;
    this.apply(c => cropCanvas(c, b));
    this.cropping.set(false);
  }

  protected undo(): void {
    const h = this.history();
    if (!h.length) return;
    this.history.set(h.slice(0, -1));
    this.show(h[h.length - 1]);
  }

  protected reset(): void {
    const h = this.history();
    if (!h.length) return;
    this.history.set([]);
    this.show(h[0]);
  }

  protected restoreOriginal(): void {
    const o = this.original();
    if (o) void this.load(o, true);
  }

  protected save(): void {
    if (!this.canvas) return;
    try {
      this.saved.emit(canvasToSlideImage(this.canvas, false));
    } catch (e) {
      this.error.set((e as Error).message);
    }
  }
}
