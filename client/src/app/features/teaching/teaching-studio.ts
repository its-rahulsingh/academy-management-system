import { Component, EnvironmentInjector, computed, inject, signal } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { ActivatedRoute, Router } from '@angular/router';
import { Api, Notify, errorMessage } from '../../core/api';
import { AuthService } from '../../core/auth.service';
import { UI } from '../../shared/ui';
import { HttpErrorResponse } from '@angular/common/http';
import { TeachingInkedSlideComponent } from './teaching-ink';
import { TeachingPictureComponent } from './teaching-picture';
import {
  ACCENTS, AiTierKey, DeckTheme, SLIDE_TEMPLATES, templateOf, CreditShortfall, DECK_STYLES, DeckStyle, DeckVisibility, SLIDE_FORMATS, SLIDE_SHOWS, SLIDE_TYPES, SUBJECTS, SlideFormat, SlideType,
  TeachingClass, TeachingDeck,
  TeachingDeckRow, TeachingLibrary, TeachingOptions, TeachingSessionRow, TeachingSlide, TeachingStatus, VISIBILITIES, aiParts, creditsLeft, questionNumber, slideImage,
} from './teaching-model';
import { downloadPdf, pdfName } from './teaching-pdf';
import { downloadPptx } from './teaching-pptx';
import { TeachingSlideComponent } from './teaching-slide';
import { cutFigures, drawFigures, hasDrawings, hasFigures } from './teaching-figures';
import { MAX_ORIGINAL_MB, MAX_PDF_PAGES, PreparedUpload, isPdf, isPhoto, prepareUpload } from './teaching-upload';

type View = 'list' | 'new' | 'edit' | 'class';

/**
 * Teaching Studio: turn chapter notes into classroom presentations. Paste or upload notes, get one question per
 * slide in the academy's style, review the slides and the private answers, then download a PowerPoint.
 * Used by staff (/app/teaching) and by faculty in their portal (/teacher/teaching).
 */
@Component({
  selector: 'app-teaching-studio',
  imports: [NgTemplateOutlet, TeachingInkedSlideComponent, UI, TeachingSlideComponent, TeachingPictureComponent],
  styleUrl: './teaching-studio.css',
  template: `
    <ng-template #chip let-d>
      <span class="ts-lib-deck" [style.--accent]="d.accent">
        <button type="button" class="ts-lib-open" (click)="open(d.id)">
          <b></b>
          <span>{{ d.title }}<small>{{ d.slideCount }} slides · {{ d.mine ? 'You' : d.owner }} · {{ visibilityLabel(d.visibility) }}</small></span>
        </button>
        <button type="button" class="ts-lib-play" (click)="presentDeck(d.id)" [attr.aria-label]="'Present ' + d.title" title="Present">▶</button>
      </span>
    </ng-template>

    @if (view() === 'list') {
      <div class="page-header">
        <div>
          <div class="page-kicker">TEACHING STUDIO</div>
          <h1>Presentations</h1>
          <p>Turn chapter notes into classroom slides: one question per slide, in your academy's style, with your answers kept private.</p>
        </div>
        @if (status()?.canCreate) { <button type="button" class="primary" (click)="startNew()">＋ New presentation</button> }
      </div>
      @if (status()?.access === 'None') {
        <div class="ts-empty">
          <strong>You do not have access to the teaching studio yet</strong>
          <p>An admin can give you access on your faculty record: view only, to present the academy's slides, or create, to make your own.</p>
        </div>
      }
      @if (status(); as st) {
        @if (st.canCreate) {
        <div class="ts-status" [class.on]="aiLeft()" [class.low]="creditsLow()">
          <span>
            @if (!st.aiEnabled) {
              AI conversion is not set up yet. Neatly numbered notes still convert with the built-in rules; PDFs and photos need AI.
            } @else if (st.credits.monthly === 0 && st.credits.topUp <= 0) {
              Your academy's plan does not include AI conversion. Neatly numbered notes convert with the built-in rules; upgrading the plan adds AI.
            } @else if (st.credits.monthly === null) {
              ✦ AI conversion is on: any notes, PDFs and photos of notes work. {{ st.credits.monthlyUsed }} AI credits used this month.
            } @else {
              ✦ <b>{{ max0(st.credits.available) }} AI credits left</b> this month
              ({{ st.credits.monthlyUsed }} of {{ st.credits.monthly }} used{{ st.credits.topUp > 0 ? ', plus ' + st.credits.topUp + ' extra' : '' }}{{ st.credits.debt > 0 ? ', ' + st.credits.debt + ' over' : '' }}).
              @if (st.credits.teacherCap !== null) { Your own limit: {{ st.credits.teacherUsed }} of {{ st.credits.teacherCap }}. }
              @if (!aiLeft()) { Until the 1st, slides are made with the built-in rules{{ st.canManage ? '' : ' — ask an admin to buy more credits' }}. }
              @else if (creditsLow()) { Running low{{ st.canManage ? ': buy more on the Subscription page' : ': ask an admin to buy more' }}. }
            }
          </span>
          @if (st.canManage && st.aiEnabled) {
            <button type="button" class="text-button" (click)="toggleSettings()">{{ settingsOpen() ? 'Close' : 'AI settings' }}</button>
          }
        </div>
        @if (settingsOpen()) {
          <section class="surface ts-settings">
            <h2>AI settings</h2>
            <p class="helper">1 credit is ₹1 of AI cost. A typical typed chapter of 20 questions uses about
              @for (t of st.tiers; track t.key; let last = $last) { {{ t.typical }} on {{ t.label }}{{ last ? '.' : ',' }} }
              PDFs and photos use more.</p>
            <div class="two-fields">
              <div>
                <label for="ts-default-tier">Model teachers start with</label>
                <select id="ts-default-tier" [(ngModel)]="settings.defaultTier">
                  @for (t of st.tiers; track t.key) { <option [value]="t.key" [disabled]="!t.allowed">{{ t.label }}{{ t.allowed ? '' : ' (not in plan)' }}</option> }
                </select>
              </div>
              <div>
                <label for="ts-cap">Monthly limit per teacher (credits)</label>
                <input id="ts-cap" type="number" min="0" [(ngModel)]="settings.teacherMonthlyCap" placeholder="No limit" />
              </div>
            </div>
            <div class="ts-actions"><button type="button" class="primary" [disabled]="busy()" (click)="saveSettings()">Save AI settings</button></div>
          </section>
        }
        }
      } @else {
      <app-skeleton kind="lines" [count]="3" />
    }
      @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }
      @if (status() && status()!.access !== 'None') {
      <div class="segmented ts-tabs" role="tablist">
        <button type="button" role="tab" [class.active]="tab() === 'library'" [attr.aria-selected]="tab() === 'library'" (click)="tab.set('library')">Course library</button>
        <button type="button" role="tab" [class.active]="tab() === 'all'" [attr.aria-selected]="tab() === 'all'" (click)="tab.set('all')">All presentations</button>
      </div>
      @if (tab() === 'library') {
        @if (library(); as lib) {
          @if (!lib.courses.length) {
            <div class="ts-empty"><strong>No courses yet</strong><p>The library is arranged course by course, subject by subject and chapter by chapter. Add courses and their syllabus first.</p></div>
          } @else {
            <div class="ts-lib-bar">
              <label for="ts-lib-course">Course</label>
              <select id="ts-lib-course" [ngModel]="lib.courseId" (ngModelChange)="loadLibrary($event)">
                @for (c of lib.courses; track c.id) { <option [value]="c.id">{{ c.name }}</option> }
              </select>
              <span class="muted small">Slides for each syllabus chapter. ▶ presents them; open one to read the answers or download it.</span>
            </div>
            @for (s of lib.subjects; track s.id) {
              <section class="surface ts-lib-subject">
                <div class="ts-lib-head"><h2>{{ s.name }}</h2><span class="tier-chip">{{ formatLabel(s.format) }}</span></div>
                @for (c of s.chapters; track c.id; let n = $index) {
                  <div class="ts-lib-chapter">
                    <div class="ts-lib-chapter-name">
                      <span class="ts-lib-num" [class.done]="c.done" [attr.title]="c.done ? 'Taught' : null">{{ c.done ? '✓' : n + 1 }}</span>
                      <strong>{{ c.title }}</strong>
                    </div>
                    <div class="ts-lib-decks">
                      @for (d of c.decks; track d.id) { <ng-container *ngTemplateOutlet="chip; context: { $implicit: d }" /> }
                      @if (status()?.canCreate) {
                        <button type="button" class="text-button" (click)="startNew({ courseId: lib.courseId ?? '', subjectId: s.id, chapterId: c.id, title: c.title })">＋ Make slides</button>
                      } @else if (!c.decks.length) { <span class="muted small">No slides yet</span> }
                    </div>
                  </div>
                } @empty {
                  <p class="muted small">No syllabus chapters for {{ s.name }} in this course yet. Add them on the Syllabus page.</p>
                }
                @if (s.other.length) {
                  <div class="ts-lib-chapter">
                    <div class="ts-lib-chapter-name"><span class="ts-lib-num">·</span><strong>Other {{ s.name }} slides</strong></div>
                    <div class="ts-lib-decks">@for (d of s.other; track d.id) { <ng-container *ngTemplateOutlet="chip; context: { $implicit: d }" /> }</div>
                  </div>
                }
              </section>
            } @empty {
              <div class="ts-empty"><strong>No subjects in this course</strong><p>Link subjects to the course on the Subjects page.</p></div>
            }
            @if (lib.general.length) {
              <section class="surface ts-lib-subject">
                <div class="ts-lib-head"><h2>Not linked to a subject</h2></div>
                <div class="ts-lib-decks">@for (d of lib.general; track d.id) { <ng-container *ngTemplateOutlet="chip; context: { $implicit: d }" /> }</div>
              </section>
            }
          }
        } @else {
          <p class="muted">Loading the library…</p>
        }
      } @else {
      <div class="ts-grid">
        @for (d of decks(); track d.id) {
          <article class="ts-card" [style.--accent]="d.accent">
            <button type="button" class="ts-card-main" (click)="open(d.id)">
              <span class="ts-swatch" [style.background]="bgOf(d.theme)" [class.light]="lightOf(d.theme)"><b>{{ d.pattern }}</b></span>
              <strong>{{ d.title }}</strong>
              <small>{{ d.subject }}{{ d.chapter && d.chapter !== d.title ? ' · ' + d.chapter : '' }}{{ d.className ? ' · ' + d.className : '' }} · {{ d.slideCount }} slides</small>
              <small class="muted">{{ d.owner ? d.owner + ' · ' : '' }}{{ d.updatedAtUtc | day }} · {{ d.convertedBy === 'AI' ? 'AI' : 'Rules' }}</small>
              @if (d.visibility === 'Students') { <small class="ts-shared">Teachers and students · {{ d.publishedCourses }} {{ d.publishedCourses === 1 ? 'course' : 'courses' }}</small> }
              @else if (d.visibility === 'Teachers') { <small class="ts-shared teachers">Shared with teachers</small> }
              @else { <small class="ts-shared draft">Draft · only {{ d.mine ? 'you' : d.owner }}</small> }
            </button>
            <div class="ts-card-actions">
              <button type="button" class="table-action" (click)="presentDeck(d.id)">▶ Present</button>
              @if (status()?.canCreate) { <button type="button" class="table-action" (click)="duplicate(d.id)">Make a copy</button> }
              @if (d.canEdit) {
                @if (confirmDelete() === d.id) {
                  <button type="button" class="table-action danger-text" (click)="remove(d.id)">Confirm delete</button>
                  <button type="button" class="table-action" (click)="confirmDelete.set('')">Keep</button>
                } @else {
                  <button type="button" class="table-action danger-text" (click)="confirmDelete.set(d.id)">Delete</button>
                }
              }
            </div>
          </article>
        } @empty {
          @if (status()?.canCreate) {
            <div class="ts-empty">
              <strong>No presentations yet</strong>
              <p>Start with a chapter's notes: paste them, or upload a Word file, PDF or photo.</p>
              <button type="button" class="primary" (click)="startNew()">＋ New presentation</button>
            </div>
          } @else {
            <div class="ts-empty"><strong>No presentations shared with you yet</strong><p>Slides that admins and other teachers share with teachers of your subjects appear here.</p></div>
          }
        }
      </div>
      }
      }
    }

    @if (view() === 'new') {
      <div class="page-header">
        <div>
          <div class="page-kicker">TEACHING STUDIO</div>
          <h1>New presentation</h1>
          <p>Add the chapter's notes. Each question becomes a slide; answers go into the presenter notes.</p>
        </div>
        <button type="button" class="secondary" (click)="view.set('list')">← Presentations</button>
      </div>
      @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }
      <section class="surface ts-form">
        <div class="three-fields">
          <div>
            <label for="ts-course">Course</label>
            <select id="ts-course" [(ngModel)]="form.courseId" (ngModelChange)="formCourseChanged()">
              <option value="">Not for one course</option>
              @for (c of options()?.courses ?? []; track c.id) { <option [value]="c.id">{{ c.name }}</option> }
            </select>
          </div>
          <div>
            <label for="ts-subject">Subject *</label>
            @if (options()?.subjects?.length) {
              <select id="ts-subject" [(ngModel)]="form.subjectId" (ngModelChange)="formSubjectChanged()">
                <option value="">Pick a subject</option>
                @for (s of formSubjects(); track s.id) { <option [value]="s.id">{{ s.name }}</option> }
              </select>
            } @else {
              <input id="ts-subject" [(ngModel)]="form.subject" maxlength="80" list="ts-subjects" placeholder="e.g. Physics" />
              <datalist id="ts-subjects">@for (s of subjects; track s) { <option [value]="s"></option> }</datalist>
            }
          </div>
          <div>
            <label for="ts-chapter">Syllabus chapter</label>
            <select id="ts-chapter" [(ngModel)]="form.chapterId" (ngModelChange)="formChapterChanged()" [disabled]="!form.courseId || !form.subjectId">
              <option value="">{{ !form.courseId || !form.subjectId ? 'Pick the course and subject' : formChapters().length ? 'Not a syllabus chapter' : 'No chapters in the syllabus yet' }}</option>
              @for (c of formChapters(); track c.id) { <option [value]="c.id">{{ c.title }}</option> }
            </select>
          </div>
        </div>
        <div class="two-fields">
          <div><label for="ts-title">Chapter / title *</label><input id="ts-title" [(ngModel)]="form.title" maxlength="200" placeholder="e.g. Laws of Motion" /></div>
          <div><label for="ts-class">Class / batch</label><input id="ts-class" [(ngModel)]="form.className" maxlength="80" placeholder="e.g. Class 11" /></div>
        </div>
        @if (formFormat(); as f) {
          <p class="helper ts-format-note">✦ <b>{{ f.label }}</b> slides: {{ f.blurb }} Admins set each subject's format on the Subjects page.</p>
        }
        <fieldset class="ts-styles">
          <legend>What is this presentation for?</legend>
          @for (st of deckStyles; track st.value) {
            <label class="ts-style" [class.on]="form.style === st.value">
              <input type="radio" name="ts-style" [value]="st.value" [(ngModel)]="form.style" />
              <b>{{ st.label }}</b><small>{{ st.blurb }}</small>
            </label>
          }
        </fieldset>
        <label>Colour template</label>
        <div class="ts-templates" role="radiogroup" aria-label="Colour template">
          @for (t of templates; track t.value) {
            <button type="button" role="radio" class="ts-template" [attr.aria-checked]="form.theme === t.value" [class.on]="form.theme === t.value"
              [style.background]="t.bg" [style.color]="t.fg" (click)="form.theme = t.value; form.accent = t.value === 'Dark' ? '' : t.accent">
              <i [style.background]="t.accent"></i><span>{{ t.label }}</span>
            </button>
          }
        </div>
        <p class="helper">You can change the template and colour later in the editor.</p>
        <label for="ts-notes">Paste the notes</label>
        <textarea id="ts-notes" rows="12" [(ngModel)]="form.notes" (ngModelChange)="refreshEstimate()" placeholder="Q1. State Newton's first law.&#10;Ans: ...&#10;&#10;Q2. A force of 10 N acts on 2 kg. Find the acceleration."></textarea>
        <div class="ts-or">or</div>
        <label class="proof-drop">
          <input type="file" accept=".txt,.md,.docx,.pdf,.png,.jpg,.jpeg,.webp" (change)="pickFile($event)" />
          <span>{{ preparing() || (file() ? '📄 ' + file()!.name : '＋ Upload notes: Word, PDF, text or a photo') }}</span>
          <small>PDFs and photos up to {{ maxOriginalMb }} MB and {{ maxPdfPages }} pages (made smaller before sending); Word and text files up to {{ status()?.maxFileMb ?? 20 }} MB. PDFs and photos need AI conversion.</small>
        </label>
        @if (file(); as f) {
          @if (f.note) { <p class="helper">{{ f.note }}</p> }
          <button type="button" class="text-button" (click)="removeFile()">Remove file</button>
        }
        <label class="check gap-top">
          <input type="checkbox" [(ngModel)]="form.useAi" [disabled]="!aiLeft()" />
          Use AI to find the questions and write answers{{ aiLeft() ? '' : !status()?.aiEnabled ? ' (not set up yet)' : noAiInPlan() ? ' (not in your plan)' : ' (no AI credits left this month)' }}
        </label>
        @if (form.useAi && aiLeft() && status(); as st) {
          <label for="ts-instr" class="gap-top">Instructions for the AI <span class="muted">(optional)</span></label>
          <textarea id="ts-instr" rows="3" maxlength="1500" [(ngModel)]="form.instructions"
            placeholder="For example: JEE level. Add 10 MCQs at the end. Skip section 1.3. Explain in simple English."></textarea>
          <p class="helper">The AI follows these for this presentation, on top of the subject's format. They are kept with the slides and used again when you ask the AI to change them.</p>
          <fieldset class="ts-tiers">
            <legend>AI model</legend>
            @for (t of st.tiers; track t.key) {
              <label class="ts-tier" [class.active]="form.tier === t.key" [class.off]="!t.allowed">
                <input type="radio" name="ts-tier" [value]="t.key" [(ngModel)]="form.tier" [disabled]="!t.allowed" />
                <strong>{{ t.label }}</strong>
                <small>{{ t.blurb }}</small>
                <span class="ts-cost" [class.over]="t.allowed && tooDear(t.key)">
                  {{ !t.allowed ? 'Not in your plan' : estimate() ? 'About ' + estimate()![t.key] + ' credits' : 'About ' + t.typical + ' credits a chapter' }}
                </span>
              </label>
            }
          </fieldset>
          <fieldset class="ts-styles ts-draw">
            <legend>Draw diagrams with AI?</legend>
            <label class="ts-style" [class.on]="!form.draw">
              <input type="radio" name="ts-draw" [value]="false" [(ngModel)]="form.draw" (ngModelChange)="refreshEstimate()" />
              <b>No</b><small>Use only the diagrams in the uploaded notes.</small>
            </label>
            <label class="ts-style" [class.on]="form.draw">
              <input type="radio" name="ts-draw" [value]="true" [(ngModel)]="form.draw" (ngModelChange)="refreshEstimate()" />
              <b>Yes, draw them</b><small>The AI draws simple line diagrams where a slide needs one and the notes have none. Uses more credits; check each drawing.</small>
            </label>
          </fieldset>
          @if (left() !== null) {
            <p class="helper">{{ left() }} {{ left() === 1 ? 'credit' : 'credits' }} left{{ estimate() ? '. This uses about ' + estimate()![form.tier] + ' — you are charged what the AI actually uses' : '' }}.{{ tooDear(form.tier) ? ' Not enough for this model: pick a cheaper one, or turn AI off.' : '' }}</p>
          }
          @if (parts() > 1) {
            <p class="helper ts-parts">These notes are long, so the AI makes them in <b>{{ parts() }} parts</b>, a few at a time, and joins the slides in order. This can take a few minutes.</p>
          }
        }
        @if (shortfall(); as sf) {
          <div class="ts-shortfall" role="alert">
            <strong>{{ sf.error }}</strong>
            <div class="ts-shortfall-actions">
              @if (sf.cheaper) {
                <button type="button" class="primary" [disabled]="busy()" (click)="convertWith(sf.cheaper.key)">Use {{ sf.cheaper.label }} (about {{ sf.cheaper.credits }} credits)</button>
              }
              @if (canUseRules()) {
                <button type="button" class="secondary" [disabled]="busy()" (click)="convertWithRules()">Make them with the built-in rules (free)</button>
              }
            </div>
            <small>
              @if (sf.code === 'ai_teacher_cap') { An admin can raise your monthly limit in AI settings. }
              @else if (status()?.canManage) { {{ sf.canTopUp ? 'Buy more credits on the Subscription page, or wait for the 1st.' : 'Upgrade the plan for more credits, or wait for the 1st.' }} }
              @else { Ask an admin to {{ sf.canTopUp ? 'buy more credits' : 'upgrade the plan' }}, or wait for the 1st when the credits start again. }
              @if (sf.split) { These notes are large: converting the chapter in two parts makes each part cheaper to fit. }
            </small>
          </div>
        }
        <div class="ts-actions">
          <button type="button" class="primary" [disabled]="busy() || !!preparing()" (click)="convert()">{{ busy() ? (form.useAi && aiLeft() ? (parts() > 1 ? 'Converting with AI in ' + parts() + ' parts… a few minutes' : 'Converting with AI… up to a minute') : 'Converting…') : '✦ Make slides' }}</button>
        </div>
      </section>
    }

    @if (view() === 'edit' && deck(); as d) {
      <div class="ts-top">
        <button type="button" class="secondary" (click)="back()">← Presentations</button>
        <div class="ts-top-title">
          <strong>{{ d.title }}</strong>
          <small>{{ d.slides.length }} slides · {{ d.convertedBy === 'AI' ? 'made with AI' : 'made with the built-in rules' }}{{ dirty() ? ' · unsaved changes' : '' }}</small>
        </div>
        @if (d.canEdit) {
          <button type="button" class="secondary" [disabled]="busy() || !dirty()" (click)="save()">{{ busy() ? 'Saving…' : 'Save' }}</button>
        } @else if (status()?.canCreate) {
          <button type="button" class="secondary" [disabled]="busy()" (click)="duplicate(d.id, true)">Make a copy</button>
        }
        <button type="button" class="secondary" [disabled]="exporting()" (click)="download()">{{ exporting() ? 'Preparing…' : '⤓ PowerPoint' }}</button>
        <button type="button" class="secondary" [disabled]="!!pdfProgress()" (click)="pdfDeck()">{{ pdfProgress() || '⤓ PDF' }}</button>
        <button type="button" class="primary" [disabled]="busy()" (click)="present()">▶ Present</button>
      </div>
      @if (note()) { <div class="ts-status">{{ note() }}</div> }
      @if (review(); as rv) {
        <div class="ts-review" role="status">
          <span><b>✦ {{ reviewSummary() }}</b> Check the slides marked ✦, then keep the changes or undo them.{{ rv.credits ? ' Used ' + rv.credits + ' AI credits.' : '' }}</span>
          <span class="ts-review-actions">
            <button type="button" class="primary" [disabled]="busy()" (click)="keepChange()">Keep changes</button>
            <button type="button" class="secondary" [disabled]="busy()" (click)="undoChange()">Undo</button>
          </span>
        </div>
      } @else if (lastChange()) {
        <div class="ts-status on">The AI's changes are saved. <button type="button" class="text-button" [disabled]="busy()" (click)="undoLast()">Undo them</button></div>
      }
      @if (!d.canEdit) {
        <div class="ts-status">Made by {{ d.owner || 'another teacher' }}. You can present it, write on it while teaching and download it{{ status()?.canCreate ? '. To change it for your class, make a copy.' : '.' }}</div>
      }
      @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }

      <div class="ts-editor">
        <aside class="ts-rail" aria-label="Slides">
          @for (s of d.slides; track $index; let i = $index) {
            <button type="button" class="ts-thumb" [class.active]="i === selected()" [class.marked]="mark(i) !== ''" (click)="selected.set(i)">
              @if (mark(i)) { <span class="ts-mark">✦ {{ mark(i) }}</span> }
              <span class="ts-num">{{ s.type === 'title' ? '§' : s.type === 'blank' ? '□' : s.type === 'points' ? '•' : questionNumber(d.slides, i) }}</span>
              <span class="ts-thumb-text">{{ s.question || '(empty)' }}</span>
            </button>
          }
          @if (d.canEdit) {
            <div class="ts-rail-actions">
              <button type="button" class="text-button" (click)="addSlide('question')">＋ Question</button>
              <button type="button" class="text-button" (click)="addSlide('points')">＋ Key points</button>
              <button type="button" class="text-button" (click)="addSlide('blank')">＋ Blank board</button>
            </div>
          }
        </aside>

        <div class="ts-main">
          @if (current(); as s) {
            <app-teaching-slide [deck]="d" [index]="selected()" [academyName]="academyName()" [logoUrl]="logoUrl()" [revealed]="true" />

            @if (d.canEdit) {
            <section class="surface ts-fields">
              <div class="two-fields">
                <div>
                  <label for="ts-type">Slide type</label>
                  <select id="ts-type" [ngModel]="s.type" (ngModelChange)="update({ type: $event })">
                    @for (t of slideTypes; track t.value) { <option [value]="t.value">{{ t.label }}</option> }
                  </select>
                </div>
                <div>
                  <label for="ts-space">Writing space</label>
                  <select id="ts-space" [ngModel]="s.space" (ngModelChange)="update({ space: $event })">
                    <option value="small">Small</option><option value="medium">Medium</option><option value="large">Large</option>
                  </select>
                </div>
              </div>
              <label for="ts-q">{{ s.type === 'title' ? 'Section title' : s.type === 'blank' ? 'Board label (optional)' : s.type === 'points' ? 'Points (one per line)' : 'Question on the slide' }}</label>
              <textarea id="ts-q" [rows]="s.type === 'points' ? 7 : 4" [ngModel]="s.question" (ngModelChange)="update({ question: $event })"></textarea>
              @if (s.type !== 'title' && s.type !== 'blank') {
                <label>Picture <span class="muted">(a diagram or figure, optional)</span></label>
                <div class="ts-picture">
                  @if (s.image) { <img [src]="s.image" alt="Picture on this slide" /> }
                  <label class="ts-pick">
                    <input type="file" accept="image/png,image/jpeg,image/webp" (change)="pickImage($event)" />
                    {{ s.image ? 'Change picture' : '＋ Add a picture' }}
                  </label>
                  @if (s.image) {
                    <button type="button" class="table-action" (click)="editingPicture.set(true)">✎ Edit picture</button>
                    <button type="button" class="table-action danger-text" (click)="update({ image: null })">Remove picture</button>
                  }
                </div>
                @if (editingPicture() && s.image) {
                  <app-teaching-picture [image]="s.image" [original]="originalPicture(s.image)"
                    (saved)="savePicture(s.image, $event)" (closed)="editingPicture.set(false)" />
                }
              }
              @if (s.type === 'mcq') {
                <label>Options</label>
                @for (o of s.options ?? []; track $index; let k = $index) {
                  <div class="ts-option">
                    <span>({{ letter(k) }})</span>
                    <input [id]="'ts-opt-' + k" [ngModel]="o" (ngModelChange)="setOption(k, $event)" [attr.aria-label]="'Option ' + letter(k)" />
                    <button type="button" class="table-action danger-text" (click)="removeOption(k)">Remove</button>
                  </div>
                }
                @if ((s.options?.length ?? 0) < 6) { <button type="button" class="text-button" (click)="addOption()">＋ Option</button> }
              }
              @if (s.type !== 'title' && s.type !== 'blank') {
                <label for="ts-a">{{ s.type === 'points' ? 'Your notes' : 'Answer / explanation' }} <span class="muted">{{ answerNote(s) }}</span></label>
                <textarea id="ts-a" rows="4" [ngModel]="s.answer" (ngModelChange)="update({ answer: $event })"></textarea>
                @if (s.type !== 'points') {
                  <label for="ts-show">Where the answer shows</label>
                  <select id="ts-show" [ngModel]="s.show ?? 'hidden'" (ngModelChange)="update({ show: $event })">
                    @for (o of slideShows; track o.value) { <option [value]="o.value">{{ o.label }}: {{ o.blurb }}</option> }
                  </select>
                }
              }
              <div class="ts-slide-actions">
                <button type="button" class="secondary" [disabled]="selected() === 0" (click)="move(-1)">↑ Move up</button>
                <button type="button" class="secondary" [disabled]="selected() === d.slides.length - 1" (click)="move(1)">↓ Move down</button>
                <button type="button" class="secondary danger-text" [disabled]="d.slides.length === 1" (click)="deleteSlide()">Delete slide</button>
              </div>
              @if (status()?.aiEnabled) {
                <div class="ts-ask">
                  <label for="ts-ask">Ask AI to change this slide</label>
                  <div class="ts-chips">
                    @for (c of slideAsks; track c) { <button type="button" class="ts-chip" (click)="slideAsk.set(c)">{{ c }}</button> }
                  </div>
                  <textarea id="ts-ask" rows="2" maxlength="1000" [ngModel]="slideAsk()" (ngModelChange)="slideAsk.set($event)"
                    placeholder="For example: show the working step by step, or the answer should be 12 m"></textarea>
                  <div class="ts-ask-go">
                    <button type="button" class="secondary" [disabled]="!!changing() || !!review() || busy() || !slideAsk().trim() || !aiLeft()" (click)="askAi('slide')">
                      {{ changing() === 'slide' ? 'Changing this slide…' : '✦ Change this slide with AI' }}
                    </button>
                    <small class="muted">{{ aiLeft() ? 'About 1 credit. You see the change before it is kept.' : 'No AI credits left this month.' }}</small>
                  </div>
                </div>
              }
            </section>
            } @else if (s.answer.trim()) {
              <section class="surface ts-fields">
                <h3 class="ts-answer-title">{{ s.type === 'points' ? 'Notes for the teacher' : 'Answer / explanation' }}</h3>
                <p class="ts-answer">{{ s.answer }}</p>
              </section>
            }
          }
        </div>

        @if (!d.canEdit) {
          <aside class="surface ts-design" aria-label="About">
            <h3>About these slides</h3>
            <dl class="ts-about">
              <dt>Subject</dt><dd>{{ d.subject }}</dd>
              @if (d.chapter) { <dt>Chapter</dt><dd>{{ d.chapter }}</dd> }
              @if (d.className) { <dt>Class</dt><dd>{{ d.className }}</dd> }
              <dt>Made by</dt><dd>{{ d.owner }}</dd>
              <dt>Shared with</dt><dd>{{ visibilityLabel(d.visibility) }}</dd>
              <dt>Updated</dt><dd>{{ d.updatedAtUtc | day }}</dd>
            </dl>
          </aside>
        } @else {
        <aside class="surface ts-design" aria-label="Design">
          @if (status()?.aiEnabled) {
            <h3>Change with AI</h3>
            <div class="ts-chips">
              @for (c of deckAsks; track c) { <button type="button" class="ts-chip" (click)="deckAsk.set(c)">{{ c }}</button> }
            </div>
            <textarea aria-label="What the AI should change in the whole presentation" rows="3" maxlength="1000" [ngModel]="deckAsk()" (ngModelChange)="deckAsk.set($event)"
              placeholder="For example: add 5 MCQs at the end, make all answers shorter, translate to Hindi"></textarea>
            <button type="button" class="secondary ts-ask-deck" [disabled]="!!changing() || !!review() || busy() || !deckAsk().trim() || !aiLeft()" (click)="askAi('deck')">
              {{ changing() === 'deck' ? 'Changing the slides… up to a minute' : '✦ Change the whole presentation' }}
            </button>
            <p class="helper">You see every change before it is kept. {{ aiLeft() ? 'Uses AI credits by the size of the presentation.' : 'No AI credits left this month.' }}</p>
            <label for="ts-d-instr">Instructions for the AI</label>
            <textarea id="ts-d-instr" rows="3" maxlength="1500" [ngModel]="d.instructions ?? ''" (ngModelChange)="patch({ instructions: $event })"
              placeholder="For example: JEE level, simple English"></textarea>
            <p class="helper">Followed in every AI change to this presentation.</p>
            <h3 class="gap-top">Presentation</h3>
          } @else {
            <h3>Presentation</h3>
          }
          <label for="ts-d-title">Chapter / title</label><input id="ts-d-title" [ngModel]="d.title" (ngModelChange)="patch({ title: $event })" maxlength="200" />
          <label for="ts-d-subject">Subject</label>
          @if (options()?.subjects?.length) {
            <select id="ts-d-subject" [ngModel]="d.subjectId ?? ''" (ngModelChange)="setSubject($event)">
              <option value="">Not in the subject list</option>
              @for (s of options()!.subjects; track s.id) { <option [value]="s.id">{{ s.name }}</option> }
            </select>
            @if (!d.subjectId) { <input aria-label="Subject name" [ngModel]="d.subject" (ngModelChange)="patch({ subject: $event })" maxlength="80" /> }
          } @else {
            <input id="ts-d-subject" [ngModel]="d.subject" (ngModelChange)="patch({ subject: $event })" maxlength="80" />
          }
          @if (d.subjectId) {
            <label for="ts-d-course">Syllabus of</label>
            <select id="ts-d-course" [ngModel]="chapterCourse()" (ngModelChange)="setChapterCourse($event)">
              <option value="">Pick a course</option>
              @for (c of subjectCourses(d.subjectId); track c.id) { <option [value]="c.id">{{ c.name }}</option> }
            </select>
            <label for="ts-d-chapter">Syllabus chapter</label>
            <select id="ts-d-chapter" [ngModel]="d.chapterId ?? ''" (ngModelChange)="setChapter($event)">
              <option value="">Not a syllabus chapter</option>
              @if (d.chapterId && !hasChapter(d.chapterId)) { <option [value]="d.chapterId">{{ d.chapter }}</option> }
              @for (c of deckChapters(); track c.id) { <option [value]="c.id">{{ c.title }}</option> }
            </select>
            <p class="helper">{{ formatLabel(d.format) }} format, set for the subject on the Subjects page.</p>
          }
          <label for="ts-d-class">Class / batch</label><input id="ts-d-class" [ngModel]="d.className" (ngModelChange)="patch({ className: $event })" maxlength="80" />
          <h3 class="gap-top">Style</h3>
          <label for="ts-d-pattern">Label on question slides</label>
          <input id="ts-d-pattern" [ngModel]="d.pattern" (ngModelChange)="patch({ pattern: $event.toUpperCase() })" maxlength="40" />
          <label>Colour template</label>
          <div class="ts-templates" role="radiogroup" aria-label="Colour template">
            @for (t of templates; track t.value) {
              <button type="button" role="radio" class="ts-template" [attr.aria-checked]="d.theme === t.value" [class.on]="d.theme === t.value"
                [style.background]="t.bg" [style.color]="t.fg" (click)="patch({ theme: t.value, accent: t.accent })">
                <i [style.background]="t.accent"></i><span>{{ t.label }}</span>
              </button>
            }
          </div>
          <label>Highlight colour</label>
          <div class="ts-accents">
            @for (c of accents; track c) {
              <button type="button" [style.background]="c" [class.active]="d.accent === c" (click)="patch({ accent: c })" [attr.aria-label]="'Colour ' + c"></button>
            }
            <input type="color" [ngModel]="d.accent" (ngModelChange)="patch({ accent: $event })" aria-label="Custom colour" />
          </div>
          <p class="helper">The academy's logo sits at the top right of every slide; its name, address and phone are in the footer (set them under Branding). Answers are kept in the presenter notes, so the class sees only the question.</p>

          <h3 class="gap-top">Who can see it</h3>
          <div class="ts-vis-list" role="radiogroup" aria-label="Who can see it">
            @for (v of visibilities; track v.value) {
              <label class="ts-vis" [class.active]="shareVisibility() === v.value">
                <input type="radio" name="ts-vis" [value]="v.value" [checked]="shareVisibility() === v.value" (change)="shareVisibility.set(v.value)" />
                <strong>{{ v.label }}</strong>
                <small>{{ v.blurb }}</small>
              </label>
            }
          </div>
          @if (courses().length) {
            <label class="gap-top">Courses</label>
            <div class="ts-courses">
              @for (c of courses(); track c.id) {
                <label class="check"><input type="checkbox" [checked]="shareTo().includes(c.id)" (change)="toggleCourse(c.id)" /> {{ c.name }}</label>
              }
            </div>
            <p class="helper">The course library lists the slides under these courses.</p>
          } @else {
            <p class="helper">Add a course first: the library and students' notes are arranged by course.</p>
          }
          @if (shareVisibility() === 'Students') {
            <label class="check"><input type="checkbox" [ngModel]="shareAnswers()" (ngModelChange)="shareAnswers.set($event)" /> Students can see the answers</label>
          }
          <button type="button" class="secondary ts-publish" [disabled]="busy() || !sharingChanged()" (click)="publish()">Save sharing</button>
          <p class="helper">
            @if (d.publishedAtUtc) { Students of {{ d.courseIds.length }} {{ d.courseIds.length === 1 ? 'course' : 'courses' }} can read it since {{ d.publishedAtUtc | day }}; they always see your latest saved version. }
            @else if (d.visibility === 'Teachers') { Teachers of {{ d.subject }} can open and present it. Students cannot see it. }
            @else { Only you{{ d.mine ? '' : ', its maker,' }} and the academy's admins can see it. }
          </p>
        </aside>
        }
      </div>

      <section class="surface ts-classes" aria-labelledby="ts-classes-title">
        <h3 id="ts-classes-title">Classes taught</h3>
        <p class="helper">
          What you write while presenting is saved with each class. Share a class to let students see the slides with your writing{{ d.publishedAtUtc ? '.' : '' }}
          @if (!d.publishedAtUtc) { <strong>— publish the presentation to students first.</strong> }
        </p>
        @for (c of sessions(); track c.id) {
          <div class="ts-class">
            <div class="ts-class-name">
              <strong>{{ className(c) }}</strong>
              <small>{{ c.inkSlides }} {{ c.inkSlides === 1 ? 'slide' : 'slides' }} with writing · {{ c.updatedAtUtc | day }}</small>
            </div>
            <label class="check"><input type="checkbox" [checked]="c.shared" [disabled]="!d.publishedAtUtc || busy()" (change)="shareClass(c, !c.shared)" /> Share with students</label>
            <button type="button" class="table-action" (click)="openClass(c)">View</button>
            <button type="button" class="table-action" (click)="continueClass(c)">Continue</button>
            <button type="button" class="table-action" [disabled]="!!pdfProgress()" (click)="pdfClass(c)">⤓ PDF</button>
            @if (confirmClass() === c.id) {
              <button type="button" class="table-action danger-text" (click)="deleteClass(c)">Delete for good</button>
              <button type="button" class="table-action" (click)="confirmClass.set('')">Keep</button>
            } @else {
              <button type="button" class="table-action danger-text" (click)="confirmClass.set(c.id)">Delete</button>
            }
          </div>
        } @empty {
          <p class="muted small">No classes yet. Press ▶ Present and write on a slide: the class is saved as you go.</p>
        }
      </section>
    }

    @if (view() === 'class' && lesson(); as c) {
      <div class="ts-top">
        <button type="button" class="secondary" (click)="closeClass()">← {{ deck()?.title || 'Presentation' }}</button>
        <div class="ts-top-title">
          <strong>{{ className(c.session) }}</strong>
          <small>{{ c.deck.title }} · {{ c.session.inkSlides }} {{ c.session.inkSlides === 1 ? 'slide' : 'slides' }} with writing{{ c.session.shared ? ' · shared with students' : '' }}</small>
        </div>
        <button type="button" class="secondary" (click)="continueClass(c.session)">▶ Continue this class</button>
        <button type="button" class="primary" [disabled]="!!pdfProgress()" (click)="pdfClass(c.session)">{{ pdfProgress() || '⤓ PDF' }}</button>
      </div>
      @if (error()) { <div class="alert" role="alert">{{ error() }}</div> }
      <label class="check ts-only-ink"><input type="checkbox" [ngModel]="onlyInk()" (ngModelChange)="onlyInk.set($event)" /> Only slides with writing</label>
      <div class="ts-class-slides">
        @for (i of classSlides(); track i) {
          <app-teaching-inked-slide [deck]="c.deck" [index]="i - 1" [academyName]="academyName()" [logoUrl]="logoUrl()" [strokes]="c.ink[i]" />
        }
      </div>
    }
  `,
})
export class TeachingStudioComponent {
  private readonly api = inject(Api);
  private readonly auth = inject(AuthService);
  private readonly notify = inject(Notify);
  private readonly router = inject(Router);

  protected readonly subjects = SUBJECTS;
  protected readonly accents = ACCENTS;
  protected readonly slideTypes = SLIDE_TYPES;
  protected readonly questionNumber = questionNumber;
  protected readonly visibilities = VISIBILITIES;

  /** Library: by course and chapter; all: every presentation this login can see. */
  protected readonly tab = signal<'library' | 'all'>('library');
  protected readonly library = signal<TeachingLibrary | null>(null);
  protected readonly options = signal<TeachingOptions | null>(null);
  /** Chapters of the course and subject picked on the new-presentation form. */
  protected readonly formChapters = signal<{ id: string; title: string }[]>([]);
  /** The course whose syllabus the open deck's chapter is picked from, and that syllabus's chapters. */
  protected readonly chapterCourse = signal('');
  protected readonly deckChapters = signal<{ id: string; title: string }[]>([]);
  protected readonly shareVisibility = signal<DeckVisibility>('Draft');
  /** The sharing on screen differs from the saved one. */
  protected readonly sharingChanged = computed(() => {
    const d = this.deck();
    if (!d) return false;
    const a = [...d.courseIds].sort().join();
    const b = [...this.shareTo()].sort().join();
    return d.visibility !== this.shareVisibility() || a !== b || (this.shareVisibility() === 'Students' && d.shareAnswers !== this.shareAnswers());
  });
  private readonly deckParam: string | null;

  protected readonly view = signal<View>('list');
  protected readonly status = signal<TeachingStatus | null>(null);
  protected readonly decks = signal<TeachingDeckRow[]>([]);
  protected readonly deck = signal<TeachingDeck | null>(null);
  protected readonly selected = signal(0);
  protected readonly dirty = signal(false);
  protected readonly busy = signal(false);
  protected readonly exporting = signal(false);
  protected readonly error = signal('');
  protected readonly note = signal('');
  protected readonly confirmDelete = signal('');
  protected readonly file = signal<{ name: string; dataUrl: string; note?: string } | null>(null);
  /** What is happening to the picked file while it is made smaller; empty when idle. */
  protected readonly preparing = signal('');
  protected readonly maxOriginalMb = MAX_ORIGINAL_MB;
  protected readonly maxPdfPages = MAX_PDF_PAGES;
  private pickCount = 0;
  protected form: NewForm = blankForm();
  protected readonly deckStyles = DECK_STYLES;
  protected readonly templates = SLIDE_TEMPLATES;
  protected bgOf(theme: string): string { return templateOf(theme).bg; }
  protected lightOf(theme: string): boolean { return templateOf(theme).light; }
  protected readonly slideShows = SLIDE_SHOWS;
  protected settings: { defaultTier: AiTierKey; teacherMonthlyCap: number | null } = { defaultTier: 'balanced', teacherMonthlyCap: null };
  protected readonly settingsOpen = signal(false);
  /** Credits each model would use for the notes on screen. */
  protected readonly estimate = signal<Record<AiTierKey, number> | null>(null);
  /** How many parts the AI will make these notes in. */
  protected readonly parts = signal(1);
  protected readonly shortfall = signal<CreditShortfall | null>(null);
  /** What the uploaded file adds to the estimate. */
  private fileSize = { chars: 0, pdfPages: 0, photo: false };
  private estimateTimer: ReturnType<typeof setTimeout> | undefined;
  protected readonly courses = signal<{ id: string; name: string }[]>([]);
  protected readonly shareTo = signal<string[]>([]);
  protected readonly shareAnswers = signal(false);
  /** AI can be used for the next conversion: set up, in the plan, and not used up this month. */
  protected readonly aiLeft = computed(() => {
    const st = this.status();
    if (!st?.aiEnabled) return false;
    const left = creditsLeft(st.credits);
    return left === null || left > 0;
  });
  protected readonly noAiInPlan = computed(() => {
    const c = this.status()?.credits;
    return !!c && c.monthly === 0 && c.topUp <= 0;
  });
  protected readonly left = computed(() => {
    const c = this.status()?.credits;
    return c ? creditsLeft(c) : null;
  });
  /** Less than a fifth of the month's credits left. */
  protected readonly creditsLow = computed(() => {
    const c = this.status()?.credits;
    return !!c && c.monthly !== null && c.monthly > 0 && (c.available ?? 0) <= c.monthly * 0.2;
  });
  protected max0(n: number | null): number { return Math.max(0, n ?? 0); }

  protected readonly current = computed(() => this.deck()?.slides[this.selected()] ?? null);
  private readonly injector = inject(EnvironmentInjector);
  /** Classes taught from the open deck. */
  protected readonly sessions = signal<TeachingSessionRow[]>([]);
  protected readonly confirmClass = signal('');
  /** The class on screen in the class view. */
  protected readonly lesson = signal<TeachingClass | null>(null);
  protected readonly onlyInk = signal(false);
  /** Presenter slide numbers to show (0 is the cover). */
  protected readonly classSlides = computed(() => {
    const c = this.lesson();
    if (!c) return [];
    const all = Array.from({ length: c.deck.slides.length + 1 }, (_, i) => i);
    return this.onlyInk() ? all.filter(i => c.ink[i]?.length) : all;
  });
  /** "Making PDF… 3/20" while a PDF is being made. */
  protected readonly pdfProgress = signal('');
  protected readonly academyName = computed(() => this.auth.tenant()?.name ?? 'Academy');
  protected readonly logoUrl = computed(() => this.auth.tenant()?.logoUrl ?? null);

  constructor() {
    // Back from presenting: reopen the deck that was on screen.
    this.deckParam = inject(ActivatedRoute).snapshot.queryParamMap.get('deck');
    this.loadStatus(true);
  }

  private loadStatus(first = false): void {
    this.api.get<TeachingStatus>('teaching/status').subscribe({
      next: s => {
        this.status.set(s);
        this.settings = { defaultTier: s.defaultTier, teacherMonthlyCap: s.credits.teacherCap };
        // No access: the page says so and loads nothing else.
        if (first && s.access !== 'None') this.loadAll();
      },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  private loadAll(): void {
    this.loadList();
    this.loadLibrary();
    this.api.get<{ id: string; name: string }[]>('teaching/courses').subscribe({ next: c => this.courses.set(c), error: () => this.courses.set([]) });
    this.api.get<TeachingOptions>('teaching/options').subscribe({
      next: o => { this.options.set(o); if (this.deck()) this.pickChapterCourse(this.deck()!); },
      error: () => this.options.set({ courses: [], subjects: [] }),
    });
    if (this.deckParam) this.open(this.deckParam);
  }

  protected loadLibrary(courseId?: string | null): void {
    const id = courseId ?? this.library()?.courseId ?? '';
    this.api.get<TeachingLibrary>(`teaching/library${id ? '?courseId=' + id : ''}`).subscribe({
      next: l => this.library.set(l),
      error: e => this.error.set(errorMessage(e)),
    });
  }

  protected formatLabel(format: SlideFormat): string {
    return SLIDE_FORMATS.find(f => f.value === format)?.label ?? 'Theory';
  }

  protected visibilityLabel(v: DeckVisibility): string {
    return v === 'Students' ? 'Teachers and students' : v === 'Teachers' ? 'Teachers' : 'Draft';
  }

  // ---- linking a deck to a course, subject and chapter ----

  /** Subjects for the new-presentation form: the picked course's, or all. */
  protected formSubjects(): TeachingOptions['subjects'] {
    const o = this.options();
    if (!o) return [];
    const course = o.courses.find(c => c.id === this.form.courseId);
    return course?.subjectIds.length ? o.subjects.filter(s => course.subjectIds.includes(s.id)) : o.subjects;
  }

  protected formFormat(): (typeof SLIDE_FORMATS)[number] | null {
    const s = this.options()?.subjects.find(x => x.id === this.form.subjectId);
    return s ? SLIDE_FORMATS.find(f => f.value === s.slideFormat) ?? null : null;
  }

  protected formCourseChanged(): void {
    if (this.form.subjectId && !this.formSubjects().some(s => s.id === this.form.subjectId)) this.form.subjectId = '';
    this.form.chapterId = '';
    this.loadFormChapters();
  }

  protected formSubjectChanged(): void {
    this.form.style = this.options()?.subjects.find(x => x.id === this.form.subjectId)?.deckStyle ?? 'mixed';
    this.form.chapterId = '';
    this.loadFormChapters();
  }

  /** A chapter names the presentation unless the teacher typed their own name. */
  protected formChapterChanged(): void {
    const chapter = this.formChapters().find(c => c.id === this.form.chapterId);
    const previous = this.formChapters().some(c => c.title === this.form.title);
    if (chapter && (!this.form.title.trim() || previous)) this.form.title = chapter.title;
  }

  private loadFormChapters(after?: () => void): void {
    this.formChapters.set([]);
    if (!this.form.courseId || !this.form.subjectId) return;
    this.api.get<{ id: string; title: string }[]>(`teaching/chapters?courseId=${this.form.courseId}&subjectId=${this.form.subjectId}`)
      .subscribe({ next: c => { this.formChapters.set(c); after?.(); }, error: () => this.formChapters.set([]) });
  }

  /** Courses that teach a subject (all courses when none is linked to it). */
  protected subjectCourses(subjectId: string): { id: string; name: string }[] {
    const all = this.options()?.courses ?? [];
    const teaching = all.filter(c => c.subjectIds.includes(subjectId));
    return teaching.length ? teaching : all;
  }

  protected hasChapter(id: string): boolean {
    return this.deckChapters().some(c => c.id === id);
  }

  /** The course whose syllabus to show for the open deck: one of its own courses that teaches the subject. */
  private pickChapterCourse(d: TeachingDeck): void {
    const choices = d.subjectId ? this.subjectCourses(d.subjectId) : [];
    const course = choices.find(c => d.courseIds.includes(c.id)) ?? choices[0];
    this.setChapterCourse(course?.id ?? '');
  }

  protected setChapterCourse(courseId: string): void {
    this.chapterCourse.set(courseId);
    this.deckChapters.set([]);
    const subjectId = this.deck()?.subjectId;
    if (!courseId || !subjectId) return;
    this.api.get<{ id: string; title: string }[]>(`teaching/chapters?courseId=${courseId}&subjectId=${subjectId}`)
      .subscribe({ next: c => this.deckChapters.set(c), error: () => this.deckChapters.set([]) });
  }

  protected setSubject(id: string): void {
    const d = this.deck();
    const s = this.options()?.subjects.find(x => x.id === id);
    if (!d) return;
    this.patch({ subjectId: s?.id ?? null, subject: s?.name ?? d.subject, format: s?.slideFormat ?? d.format, chapterId: null, chapter: '' });
    this.pickChapterCourse(this.deck()!);
  }

  protected setChapter(id: string): void {
    const c = this.deckChapters().find(x => x.id === id);
    this.patch({ chapterId: c?.id ?? (id || null), chapter: c?.title ?? (id ? this.deck()?.chapter ?? '' : '') });
  }

  /** The picture editor is open for the selected slide. */
  protected readonly editingPicture = signal(false);
  /** Each edited picture's first version in this session, so the teacher can go back to it after saving edits. */
  private readonly firstPictures = new Map<string, string>();

  protected originalPicture(image: string): string | null {
    return this.firstPictures.get(image) ?? null;
  }

  protected savePicture(before: string, after: string): void {
    this.firstPictures.set(after, this.firstPictures.get(before) ?? before);
    this.update({ image: after });
    this.editingPicture.set(false);
  }

  protected async pickImage(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const chosen = input.files?.[0];
    input.value = '';
    if (!chosen) return;
    try {
      this.update({ image: await slideImage(chosen) });
      this.error.set('');
    } catch (e) {
      this.error.set(e instanceof Error ? e.message : 'The picture could not be added.');
    }
  }

  protected toggleSettings(): void {
    this.settingsOpen.update(o => !o);
  }

  protected saveSettings(): void {
    const cap = this.settings.teacherMonthlyCap;
    this.busy.set(true);
    this.api.put('teaching/ai-settings', {
      defaultTier: this.settings.defaultTier,
      teacherMonthlyCap: cap === null || (cap as unknown) === '' ? null : Number(cap),
    }).subscribe({
      next: () => { this.busy.set(false); this.settingsOpen.set(false); this.notify.success('AI settings saved'); this.loadStatus(); },
      error: e => { this.busy.set(false); this.error.set(errorMessage(e)); },
    });
  }

  /** This model needs more credits than are left, by the estimate. */
  protected tooDear(tier: AiTierKey): boolean {
    const est = this.estimate()?.[tier];
    const left = this.left();
    return est !== undefined && left !== null && est > left;
  }

  /** Re-prices the notes a moment after the teacher stops typing or picks a file. */
  protected refreshEstimate(): void {
    clearTimeout(this.estimateTimer);
    this.estimateTimer = setTimeout(() => {
      const chars = this.form.notes.trim().length + this.fileSize.chars;
      const st = this.status();
      this.parts.set(st ? aiParts(chars, this.fileSize.pdfPages, this.fileSize.photo, st.partChars, st.pagesPerPart) : 1);
      if (chars === 0 && this.fileSize.pdfPages === 0 && !this.fileSize.photo) return this.estimate.set(null);
      this.api.post<Record<AiTierKey, number>>('teaching/estimate', { chars, pdfPages: this.fileSize.pdfPages, photo: this.fileSize.photo, draw: this.form.draw && this.form.useAi })
        .subscribe({ next: e => this.estimate.set(e), error: () => this.estimate.set(null) });
    }, 400);
  }

  /** The best model the teacher may use that the credits left still cover. */
  private pickTier(): AiTierKey {
    const st = this.status();
    if (!st) return 'balanced';
    const allowed = st.tiers.filter(t => t.allowed).map(t => t.key);
    return allowed.includes(st.defaultTier) ? st.defaultTier : allowed[0] ?? 'balanced';
  }

  private loadList(): void {
    this.api.get<TeachingDeckRow[]>('teaching/decks').subscribe({ next: d => this.decks.set(d), error: e => this.error.set(errorMessage(e)) });
  }

  /** A new presentation, for a chapter when started from the library. */
  protected startNew(preset?: Partial<NewForm>): void {
    this.form = { ...blankForm(), useAi: this.aiLeft(), tier: this.pickTier(), ...preset };
    const subjectStyle = this.options()?.subjects.find(x => x.id === this.form.subjectId)?.deckStyle;
    if (subjectStyle && !preset?.style) this.form.style = subjectStyle;
    this.formChapters.set([]);
    this.loadFormChapters();
    this.pickCount++;
    this.preparing.set('');
    this.file.set(null);
    this.fileSize = { chars: 0, pdfPages: 0, photo: false };
    this.estimate.set(null);
    this.parts.set(1);
    this.shortfall.set(null);
    this.error.set('');
    this.view.set('new');
  }

  protected async pickFile(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const chosen = input.files?.[0];
    input.value = '';
    if (!chosen) return;
    const maxMb = this.status()?.maxFileMb ?? 20;
    const canShrink = isPdf(chosen.name) || isPhoto(chosen.name);
    if (chosen.size > (canShrink ? MAX_ORIGINAL_MB : maxMb) * 1024 * 1024) {
      return this.error.set(`${chosen.name} is larger than ${canShrink ? MAX_ORIGINAL_MB : maxMb} MB.`);
    }
    const pick = ++this.pickCount;
    this.error.set('');
    this.file.set(null);
    this.preparing.set(canShrink ? 'Reading the file…' : '');
    try {
      const ready = await prepareUpload(chosen, maxMb * 1024 * 1024, text => { if (pick === this.pickCount) this.preparing.set(text); });
      if (pick !== this.pickCount) return;
      this.file.set({ name: ready.name, dataUrl: ready.dataUrl, note: sizeNote(chosen.size, ready) });
      this.fileSize = measureFile(chosen, ready);
      this.shortfall.set(null);
      this.refreshEstimate();
    } catch (e) {
      if (pick === this.pickCount) this.error.set(e instanceof Error ? e.message : 'The file could not be read.');
    } finally {
      if (pick === this.pickCount) this.preparing.set('');
    }
  }

  protected removeFile(): void {
    this.pickCount++;
    this.preparing.set('');
    this.file.set(null);
    this.fileSize = { chars: 0, pdfPages: 0, photo: false };
    this.refreshEstimate();
  }

  /** The rules need text: a PDF or photo on its own can only be read by the AI. */
  protected canUseRules(): boolean {
    return this.form.notes.trim().length > 0 || this.fileSize.chars > 0;
  }

  protected convertWith(tier: AiTierKey): void {
    this.form.tier = tier;
    this.convert();
  }

  protected convertWithRules(): void {
    this.form.useAi = false;
    this.convert();
  }

  protected convert(): void {
    this.shortfall.set(null);
    if (!this.form.title.trim() && !this.form.chapterId) return this.error.set('Enter the chapter name.');
    if (!this.form.subject.trim() && !this.form.subjectId) return this.error.set('Pick the subject.');
    if (!this.form.notes.trim() && !this.file()) return this.error.set('Paste the notes or upload a file.');
    this.busy.set(true);
    this.error.set('');
    const body = {
      ...this.form, courseId: this.form.courseId || null, subjectId: this.form.subjectId || null, chapterId: this.form.chapterId || null,
      fileName: this.file()?.name, fileDataUrl: this.file()?.dataUrl, style: this.form.style, accent: this.form.accent || null,
      draw: this.form.draw && this.form.useAi,
    };
    const upload = this.file();
    this.api.post<{ deck: TeachingDeck; note: string | null; parts: number; credits: number | null }>('teaching/decks', body).subscribe({
      next: r => {
        this.busy.set(false);
        this.showDeck(r.deck);
        this.note.set([r.parts > 1 && r.credits ? `The AI made these slides in ${r.parts} parts.` : '', r.note,
          r.credits ? `This conversion used ${r.credits} AI credits.` : ''].filter(Boolean).join(' '));
        this.notify.success(`${r.deck.slides.length} slides ready — review them, then present or download`);
        this.refresh();
        this.loadStatus();
        if ((upload && hasFigures(r.deck.slides)) || hasDrawings(r.deck.slides)) void this.addFigures(r.deck, upload);
      },
      error: e => {
        this.busy.set(false);
        // Not enough credits: offer a cheaper model or the free rules instead of a bare error.
        if (e instanceof HttpErrorResponse && e.status === 409 && e.error?.code?.startsWith('ai_')) {
          this.shortfall.set(e.error as CreditShortfall);
          this.loadStatus();
        } else this.error.set(errorMessage(e));
      },
    });
  }

  /**
   * Cuts the diagrams the AI found out of the uploaded PDF or photo and puts them on their slides, then saves.
   * Slides whose figure cannot be cut keep their text; the teacher can add a picture by hand.
   */
  private async addFigures(deck: TeachingDeck, upload: { name: string; dataUrl: string } | null): Promise<void> {
    const working = 'Adding the diagrams…';
    const without = (n: string) => n.replace(working, '').trim();
    this.note.update(n => [n, working].filter(Boolean).join(' '));
    let slides = deck.slides;
    const done: string[] = [];
    // The AI's clean drawings come first; figures are cut from the file only for slides still without a picture.
    if (hasDrawings(slides)) {
      const drawn = await drawFigures(slides);
      slides = drawn.slides;
      if (drawn.added) done.push(`The AI drew ${drawn.added} diagram${drawn.added === 1 ? '' : 's'}: check each one, and use Edit picture or Change picture if one is wrong.`);
      if (drawn.failed) done.push(`${drawn.failed} drawing${drawn.failed === 1 ? '' : 's'} could not be used.`);
    }
    if (upload && hasFigures(slides)) {
      try {
        const cut = await cutFigures(slides, upload.dataUrl, upload.name);
        slides = cut.slides;
        if (cut.added) done.push(`Added ${cut.added} diagram${cut.added === 1 ? '' : 's'} from your file.`);
      } catch {
        done.push('The diagrams could not be cut from the file; add pictures to those slides by hand.');
      }
    }
    this.note.update(without);
    const message = () => this.note.update(n => [n, ...done].filter(Boolean).join(' '));
    if (slides === deck.slides || this.deck()?.id !== deck.id || this.dirty()) return message();
    this.deck.set({ ...deck, slides });
    this.save(message);
  }

  protected open(id: string): void {
    this.error.set('');
    this.api.get<TeachingDeck>(`teaching/decks/${id}`).subscribe({ next: d => { this.showDeck(d); this.note.set(''); }, error: e => this.error.set(errorMessage(e)) });
  }

  private showDeck(d: TeachingDeck): void {
    if (this.deck()?.id !== d.id) {
      this.sessions.set([]);
      this.review.set(null);
      this.lastChange.set(null);
    }
    this.loadSessions(d.id);
    this.deck.set(d);
    this.shareTo.set([...(d.courseIds ?? [])]);
    this.shareAnswers.set(d.shareAnswers);
    this.shareVisibility.set(d.visibility);
    this.pickChapterCourse(d);
    this.selected.set(0);
    this.dirty.set(false);
    this.view.set('edit');
  }

  protected back(): void {
    if (this.dirty() && !this.confirmLeave) {
      this.confirmLeave = true;
      this.error.set('You have unsaved changes. Save them, or press "← Presentations" again to leave without saving.');
      return;
    }
    this.confirmLeave = false;
    this.error.set('');
    this.view.set('list');
    this.refresh();
  }
  private confirmLeave = false;

  /** Reloads the list and the library after a change. */
  private refresh(): void {
    this.loadList();
    if (this.library()) this.loadLibrary();
  }

  // ---- AI changes ----
  protected readonly slideAsks = ['Make it simpler', 'Show the working step by step', 'Check and correct the answer', 'Add a similar question after it', 'Draw a diagram for it'];
  protected readonly deckAsks = ['Add 5 MCQs at the end', 'Make all answers shorter', 'Check every answer and fix mistakes', 'Change the numbers in every numerical'];
  protected readonly slideAsk = signal('');
  protected readonly deckAsk = signal('');
  protected readonly changing = signal<'' | 'slide' | 'deck'>('');
  /** An AI change on screen, not kept yet: the slides before it, and a mark per slide. */
  protected readonly review = signal<{ before: TeachingSlide[]; marks: string[]; removed: number; credits: number } | null>(null);
  /** The slides before the last AI change that was kept, to undo it. */
  protected readonly lastChange = signal<{ deckId: string; before: TeachingSlide[] } | null>(null);

  protected mark(i: number): string {
    const rv = this.review();
    const m = rv && rv.marks.length === this.deck()?.slides.length ? rv.marks[i] : 'same';
    return m === 'new' ? 'new' : m === 'changed' ? 'changed' : '';
  }

  protected readonly reviewSummary = computed(() => {
    const rv = this.review();
    if (!rv) return '';
    const changed = rv.marks.filter(m => m === 'changed').length;
    const added = rv.marks.filter(m => m === 'new').length;
    const parts = [
      changed ? `changed ${changed} slide${changed === 1 ? '' : 's'}` : '',
      added ? `added ${added}` : '',
      rv.removed ? `removed ${rv.removed}` : '',
    ].filter(Boolean);
    return parts.length ? `The AI ${parts.join(', ')}.` : 'The AI made no change.';
  });

  /** Asks the AI to change the open slide or the whole deck. Unsaved edits are saved first, since the AI works on the saved deck. */
  protected askAi(scope: 'slide' | 'deck'): void {
    const d = this.deck();
    const change = (scope === 'slide' ? this.slideAsk() : this.deckAsk()).trim();
    if (!d || !change || this.changing()) return;
    if (this.dirty()) return this.save(() => this.askAi(scope));
    this.changing.set(scope);
    this.error.set('');
    this.lastChange.set(null);
    const body = { change, slide: scope === 'slide' ? this.selected() : null, tier: this.pickTier() };
    this.api.post<{ slides: TeachingSlide[]; marks: string[]; removed: number; credits: number }>(`teaching/decks/${d.id}/ai-change`, body).subscribe({
      next: async r => {
        let slides = r.slides;
        let failed = 0;
        if (hasDrawings(slides)) {
          const drawn = await drawFigures(slides);
          slides = drawn.slides;
          failed = drawn.failed;
        }
        this.changing.set('');
        if (this.deck()?.id !== d.id) return;
        this.review.set({ before: d.slides, marks: r.marks, removed: r.removed, credits: r.credits });
        this.setSlides(slides);
        const first = r.marks.findIndex(m => m !== 'same');
        if (first >= 0) this.selected.set(first);
        if (scope === 'slide') this.slideAsk.set(''); else this.deckAsk.set('');
        if (failed) this.note.set(`${failed} drawing${failed === 1 ? '' : 's'} could not be used.`);
        this.loadStatus();
      },
      error: e => { this.changing.set(''); this.error.set(errorMessage(e)); this.loadStatus(); },
    });
  }

  protected keepChange(): void {
    const rv = this.review();
    const d = this.deck();
    if (!rv || !d) return;
    this.save(() => {
      this.review.set(null);
      this.lastChange.set({ deckId: d.id, before: rv.before });
    });
  }

  protected undoChange(): void {
    const rv = this.review();
    if (!rv) return;
    this.setSlides(rv.before);
    this.dirty.set(false);
    this.review.set(null);
    this.selected.set(Math.min(this.selected(), rv.before.length - 1));
  }

  /** Puts back the slides from before the last AI change that was kept, and saves them. */
  protected undoLast(): void {
    const last = this.lastChange();
    const d = this.deck();
    if (!last || !d || last.deckId !== d.id) return;
    this.setSlides(last.before);
    this.selected.set(Math.min(this.selected(), last.before.length - 1));
    this.save(() => this.lastChange.set(null));
  }

  // ---- editing ----
  protected patch(change: Partial<TeachingDeck>): void {
    const d = this.deck();
    if (!d) return;
    this.deck.set({ ...d, ...change });
    this.dirty.set(true);
    this.confirmLeave = false;
  }

  private setSlides(slides: TeachingSlide[]): void {
    this.patch({ slides });
  }

  protected answerNote(s: TeachingSlide): string {
    if (s.type === 'points') return '(private: presenter notes only)';
    if (s.show === 'always') return '(on the slide and in your notes)';
    if (s.show === 'click') return '(on the slide after a click, and in your notes)';
    return '(private: your notes and phone only)';
  }

  protected update(change: Partial<TeachingSlide>): void {
    const d = this.deck();
    if (!d) return;
    const i = this.selected();
    const next = { ...d.slides[i], ...change };
    if (change.type === 'mcq' && !next.options?.length) next.options = ['', '', '', ''];
    if (change.type && change.type !== 'mcq') next.options = null;
    if (change.type === 'title' || change.type === 'blank') next.image = null;
    this.setSlides(d.slides.map((s, k) => (k === i ? next : s)));
  }

  protected setOption(k: number, value: string): void {
    const options = [...(this.current()?.options ?? [])];
    options[k] = value;
    this.update({ options });
  }

  protected addOption(): void {
    this.update({ options: [...(this.current()?.options ?? []), ''] });
  }

  protected removeOption(k: number): void {
    this.update({ options: (this.current()?.options ?? []).filter((_, i) => i !== k) });
  }

  protected addSlide(type: SlideType): void {
    const d = this.deck();
    if (!d) return;
    const at = this.selected() + 1;
    const question = type === 'blank' ? '' : type === 'points' ? 'First point\nSecond point\nThird point' : 'New question';
    const slide: TeachingSlide = { type, question, answer: '', space: type === 'blank' ? 'large' : type === 'points' ? 'small' : 'medium' };
    this.setSlides([...d.slides.slice(0, at), slide, ...d.slides.slice(at)]);
    this.selected.set(at);
  }

  protected move(by: number): void {
    const d = this.deck();
    if (!d) return;
    const i = this.selected();
    const j = i + by;
    if (j < 0 || j >= d.slides.length) return;
    const slides = [...d.slides];
    [slides[i], slides[j]] = [slides[j], slides[i]];
    this.setSlides(slides);
    this.selected.set(j);
  }

  protected deleteSlide(): void {
    const d = this.deck();
    if (!d || d.slides.length < 2) return;
    const i = this.selected();
    this.setSlides(d.slides.filter((_, k) => k !== i));
    this.selected.set(Math.max(0, Math.min(i, d.slides.length - 2)));
  }

  protected save(after?: () => void): void {
    const d = this.deck();
    if (!d) return;
    this.busy.set(true);
    this.error.set('');
    const body = {
      title: d.title, subject: d.subject, className: d.className, pattern: d.pattern, accent: d.accent, theme: d.theme, slides: d.slides,
      subjectId: d.subjectId, chapterId: d.chapterId, instructions: d.instructions ?? '',
    };
    this.api.put<TeachingDeck>(`teaching/decks/${d.id}`, body).subscribe({
      next: saved => {
        this.busy.set(false);
        this.deck.set(saved);
        this.dirty.set(false);
        this.notify.success('Presentation saved');
        after?.();
      },
      error: e => { this.busy.set(false); this.error.set(errorMessage(e)); },
    });
  }

  protected async download(): Promise<void> {
    const d = this.deck();
    if (!d) return;
    this.exporting.set(true);
    try {
      await downloadPptx(d, { name: this.academyName(), logoUrl: this.logoUrl(), address: this.auth.tenant()?.address, phone: this.auth.tenant()?.phone });
    } catch {
      this.error.set('The PowerPoint could not be created. Please try again.');
    } finally {
      this.exporting.set(false);
    }
  }

  /** Presents the saved version, saving first if there are changes. */
  protected present(): void {
    const d = this.deck();
    if (!d) return;
    if (this.dirty()) this.save(() => this.presentDeck(d.id));
    else this.presentDeck(d.id);
  }

  protected presentDeck(id: string): void {
    void this.router.navigate(['/present', id]);
  }

  // ---- classes taught ----

  private loadSessions(deckId: string): void {
    this.api.get<TeachingSessionRow[]>(`teaching/decks/${deckId}/sessions`).subscribe({ next: s => this.sessions.set(s), error: () => this.sessions.set([]) });
  }

  protected className(c: { title: string; createdAtUtc: string }): string {
    const when = new Date(c.createdAtUtc).toLocaleString('en-IN', { day: 'numeric', month: 'short', year: 'numeric', hour: 'numeric', minute: '2-digit' });
    return c.title ? `${c.title} · ${when}` : `Class of ${when}`;
  }

  protected shareClass(c: TeachingSessionRow, shared: boolean): void {
    this.api.put<TeachingSessionRow>(`teaching/decks/${c.deckId}/sessions/${c.id}`, { title: c.title, shared }).subscribe({
      next: saved => {
        this.sessions.update(list => list.map(x => (x.id === saved.id ? saved : x)));
        this.notify.success(shared ? 'Students can now see this class with your writing' : 'Students can no longer see this class');
      },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  private fetchClass(c: TeachingSessionRow): Promise<TeachingClass> {
    return new Promise((resolve, reject) =>
      this.api.get<TeachingClass>(`teaching/decks/${c.deckId}/sessions/${c.id}`).subscribe({ next: resolve, error: reject }));
  }

  protected async openClass(c: TeachingSessionRow): Promise<void> {
    this.error.set('');
    try {
      this.lesson.set(await this.fetchClass(c));
      this.onlyInk.set(false);
      this.view.set('class');
    } catch (e) {
      this.error.set(errorMessage(e));
    }
  }

  protected closeClass(): void {
    this.lesson.set(null);
    this.error.set('');
    this.view.set('edit');
  }

  protected continueClass(c: TeachingSessionRow): void {
    void this.router.navigate(['/present', c.deckId], { queryParams: { session: c.id } });
  }

  protected deleteClass(c: TeachingSessionRow): void {
    this.confirmClass.set('');
    this.api.delete(`teaching/decks/${c.deckId}/sessions/${c.id}`).subscribe({
      next: () => { this.sessions.update(list => list.filter(x => x.id !== c.id)); this.notify.success('Class deleted'); },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  private async makePdf(run: (progress: (done: number, total: number) => void) => Promise<void>): Promise<void> {
    this.pdfProgress.set('Making PDF…');
    try {
      await run((done, total) => this.pdfProgress.set(`Making PDF… ${done}/${total}`));
    } catch {
      this.error.set('The PDF could not be made. Please try again.');
    } finally {
      this.pdfProgress.set('');
    }
  }

  /** The saved deck as a PDF, with the answers at the end (the teacher's copy). */
  protected pdfDeck(): Promise<void> {
    const d = this.deck();
    if (!d) return Promise.resolve();
    return this.makePdf(onProgress => downloadPdf(d, {
      academy: { name: this.academyName(), logoUrl: this.logoUrl() }, injector: this.injector,
      fileName: pdfName(d.title, d.subject), answers: true, onProgress,
    }));
  }

  /** A class as taught: the slides with the writing on them, and the answers at the end. */
  protected pdfClass(c: TeachingSessionRow): Promise<void> {
    return this.makePdf(async onProgress => {
      const lesson = this.lesson()?.session.id === c.id ? this.lesson()! : await this.fetchClass(c);
      await downloadPdf(lesson.deck, {
        academy: { name: this.academyName(), logoUrl: this.logoUrl() }, injector: this.injector,
        fileName: pdfName(lesson.deck.title, this.className(c)), ink: lesson.ink, answers: true, onProgress,
      });
    });
  }

  protected toggleCourse(id: string): void {
    this.shareTo.update(list => (list.includes(id) ? list.filter(x => x !== id) : [...list, id]));
  }

  /** Saves who can see the deck and its courses. Unsaved edits are saved first. */
  protected publish(): void {
    const d = this.deck();
    if (!d) return;
    const visibility = this.shareVisibility();
    if (visibility === 'Students' && !this.shareTo().length) return this.error.set('Tick the courses whose students should see the slides.');
    if (this.dirty()) return this.save(() => this.publish());
    this.busy.set(true);
    this.error.set('');
    this.api.put<TeachingDeck>(`teaching/decks/${d.id}/publish`, { courseIds: this.shareTo(), shareAnswers: this.shareAnswers(), visibility }).subscribe({
      next: saved => {
        this.busy.set(false);
        this.deck.set(saved);
        this.shareVisibility.set(saved.visibility);
        this.notify.success(visibility === 'Students' ? 'Shared with teachers and students' : visibility === 'Teachers' ? 'Shared with teachers' : 'Now a draft: only you and admins see it');
      },
      error: e => { this.busy.set(false); this.error.set(errorMessage(e)); },
    });
  }

  /** A private copy to change; opened straight away when made from a deck on screen. */
  protected duplicate(id: string, openIt = false): void {
    this.api.post<TeachingDeck>(`teaching/decks/${id}/duplicate`).subscribe({
      next: copy => {
        this.notify.success('Copy made: it is yours to change');
        this.refresh();
        if (openIt) this.showDeck(copy);
      },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  protected remove(id: string): void {
    this.confirmDelete.set('');
    this.api.delete(`teaching/decks/${id}`).subscribe({
      next: () => { this.notify.success('Presentation deleted'); this.refresh(); },
      error: e => this.error.set(errorMessage(e)),
    });
  }

  protected letter(k: number): string {
    return String.fromCharCode(97 + k);
  }
}

interface NewForm {
  title: string;
  subject: string;
  className: string;
  notes: string;
  useAi: boolean;
  tier: AiTierKey;
  courseId: string;
  subjectId: string;
  chapterId: string;
  style: DeckStyle;
  theme: DeckTheme;
  /** Ask the AI to draw diagrams the notes do not have. */
  draw: boolean;
  /** The template's highlight colour; empty uses the subject's colour. */
  accent: string;
  /** The teacher's own instructions for the AI. */
  instructions: string;
}

function blankForm(): NewForm {
  return { title: '', subject: '', className: '', notes: '', useAi: true, tier: 'balanced', courseId: '', subjectId: '', chapterId: '', style: 'mixed', theme: 'Dark', accent: '', draw: false, instructions: '' };
}

/**
 * What a file adds to the estimate: text files by their length, Word files roughly by size, PDFs by their page
 * objects, photos as one picture. The server counts again when it converts; this only prices the choice.
 */
function measureFile(file: File, ready: PreparedUpload): { chars: number; pdfPages: number; photo: boolean } {
  const name = file.name.toLowerCase();
  if (isPhoto(name)) return { chars: 0, pdfPages: 0, photo: true };
  if (isPdf(name)) return { chars: 0, pdfPages: Math.max(1, ready.pages), photo: false };
  if (name.endsWith('.docx')) return { chars: Math.round(file.size / 3), pdfPages: 0, photo: false };
  return { chars: file.size, pdfPages: 0, photo: false };
}

/** Tells the teacher a file was made smaller, and how much. */
function sizeNote(originalBytes: number, ready: PreparedUpload): string {
  if (!ready.shrunk) return '';
  const mb = (n: number) => (n >= 1024 * 1024 ? `${(n / 1024 / 1024).toFixed(1)} MB` : `${Math.max(1, Math.round(n / 1024))} KB`);
  const what = ready.pages ? `This ${ready.pages}-page PDF` : 'This photo';
  return `${what} was made smaller to upload: ${mb(originalBytes)} → ${mb(ready.size)}.`;
}
