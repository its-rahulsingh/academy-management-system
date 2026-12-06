import { Component, computed, inject, input, model, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, FormState, Notify, errorMessage } from '../../core/api';
import { AuthService } from '../../core/auth.service';
import { Permission, Subject, SubjectRef } from '../../core/models';
import { UI } from '../../shared/ui';
import { DECK_STYLES, SLIDE_FORMATS } from '../teaching/teaching-model';

function blankSubject() {
  return { id: '', name: '', code: '', active: true, slideFormat: '' as string, slideGuide: '', deckStyle: 'mixed' as string };
}

/**
 * Tick boxes for choosing subjects from the master. Offers active subjects, plus any inactive ones already
 * chosen (so editing a course never silently drops them).
 */
@Component({
  selector: 'app-subject-picker',
  imports: [RouterLink],
  template: `
    @if (options().length) {
      <div class="subject-picker" role="group" [attr.aria-label]="label()">
        @for (s of options(); track s.id) {
          <label class="subject-chip" [class.selected]="isSelected(s.id)">
            <input type="checkbox" [checked]="isSelected(s.id)" (change)="toggle(s.id)" />
            {{ s.name }}@if (!s.active) { <small>(inactive)</small> }
          </label>
        }
      </div>
    } @else {
      <p class="helper">
        No subjects in the master yet.
        @if (canManage) { <a routerLink="/app/subjects">Add subjects →</a> }
      </p>
    }
  `,
})
export class SubjectPickerComponent {
  readonly subjects = input.required<SubjectRef[]>();
  readonly selected = model<string[]>([]);
  readonly label = input('Subjects');
  protected readonly canManage = inject(AuthService).can(Permission.CoursesWrite);

  protected readonly options = computed(() => this.subjects().filter(s => s.active || this.selected().includes(s.id)));

  protected isSelected(id: string): boolean {
    return this.selected().includes(id);
  }

  protected toggle(id: string): void {
    this.selected.update(ids => (ids.includes(id) ? ids.filter(x => x !== id) : [...ids, id]));
  }
}

/** The subject master: the subjects the academy teaches. */
@Component({
  selector: 'app-subjects',
  imports: [UI],
  template: `
    <div class="page-header">
      <div>
        <div class="page-kicker">ACADEMY WORKSPACE</div>
        <h1>Subjects</h1>
        <p>The subjects your academy teaches. Link them to courses and faculty; every test is set in one.</p>
      </div>
      @if (canEdit) {
        <button type="button" class="primary" (click)="open()">+ Add subject</button>
      }
    </div>

    @if (error()) {
      <div class="alert" role="alert">{{ error() }}</div>
    }

    <div class="surface table-scroll">
      <table>
        <thead><tr><th>SUBJECT</th><th>CODE</th><th>SLIDES</th><th>COURSES</th><th>FACULTY</th><th>TESTS</th><th>STATUS</th><th></th></tr></thead>
        <tbody>
          @for (s of subjects(); track s.id) {
            <tr [class.dimmed]="!s.active">
              <td><strong>{{ s.name }}</strong></td>
              <td>{{ s.code || '—' }}</td>
              <td>{{ formatLabel(s.slideFormat) }}@if (s.slideGuide) { <small>+ own instructions</small> }</td>
              <td>{{ s.courses }}</td>
              <td>{{ s.faculty }}</td>
              <td>{{ s.tests }}</td>
              <td><app-status [value]="s.active ? 'Active' : 'Inactive'" /></td>
              <td class="row-actions">
                @if (canEdit) {
                  <button type="button" class="table-action" (click)="open(s)">Edit →</button>
                }
              </td>
            </tr>
          } @empty {
            <tr><td colspan="8" class="empty"><app-empty>No subjects yet. Add the subjects you teach, then link them to your courses.</app-empty></td></tr>
          }
        </tbody>
      </table>
    </div>

    @if (form.open()) {
      <app-modal [title]="model.id ? 'Edit subject' : 'Add subject'" [busy]="form.busy()" [error]="form.error()" (closed)="form.close()" (saved)="save()">
        <div class="two-fields">
          <div><label for="name">Subject name *</label><input id="name" [(ngModel)]="model.name" maxlength="100" placeholder="e.g. Physics" /></div>
          <div><label for="code">Short code</label><input id="code" [(ngModel)]="model.code" maxlength="12" placeholder="e.g. PHY" /></div>
        </div>
        <fieldset class="choice-group">
          <legend>Slide format in the teaching studio</legend>
          @for (f of formats; track f.value) {
            <label class="choice"><input type="radio" name="slideFormat" [value]="f.value" [(ngModel)]="model.slideFormat" /> <span><strong>{{ f.label }}</strong><small>{{ f.blurb }}</small></span></label>
          }
          @if (!model.id) {
            <label class="choice"><input type="radio" name="slideFormat" value="" [(ngModel)]="model.slideFormat" /> <span><strong>Choose from the name</strong><small>Maths, Physics, Chemistry and Accounts get Numericals; Biology and Geography get Diagrams; others get Theory</small></span></label>
          }
        </fieldset>
        <fieldset class="choice-group">
          <legend>What the presentations are for, by default</legend>
          @for (st of deckStyles; track st.value) {
            <label class="choice"><input type="radio" name="deckStyle" [value]="st.value" [(ngModel)]="model.deckStyle" /> <span><strong>{{ st.label }}</strong><small>{{ st.blurb }}</small></span></label>
          }
        </fieldset>
        <p class="helper">Teachers can still pick another for each presentation.</p>
        <label for="guide">Instructions for this subject's slides <span class="muted">(optional)</span></label>
        <textarea id="guide" rows="3" [(ngModel)]="model.slideGuide" maxlength="600" placeholder="e.g. Write every formula on its own line. End each chapter with 5 practice sums."></textarea>
        <p class="helper">The AI follows these when it makes slides for this subject. {{ 600 - model.slideGuide.length }} characters left.</p>
        @if (model.id) {
          <label class="check"><input type="checkbox" [(ngModel)]="model.active" /> Active</label>
          <p class="helper">An inactive subject keeps its tests and links but cannot be added to more courses, faculty or new tests. Renaming changes the name everywhere, including past tests.</p>
        }
      </app-modal>
    }
  `,
})
export class SubjectsComponent {
  private readonly api = inject(Api);
  private readonly notify = inject(Notify);
  protected readonly canEdit = inject(AuthService).can(Permission.CoursesWrite);

  protected readonly subjects = signal<Subject[]>([]);
  protected readonly error = signal('');
  protected readonly form = new FormState();
  protected model = blankSubject();
  protected readonly formats = SLIDE_FORMATS;
  protected readonly deckStyles = DECK_STYLES;

  protected formatLabel(format: string): string {
    return SLIDE_FORMATS.find(f => f.value === format)?.label ?? 'Theory';
  }

  constructor() {
    this.load();
  }

  private load(): void {
    this.api.get<Subject[]>('subjects').subscribe({ next: s => this.subjects.set(s), error: e => this.error.set(errorMessage(e)) });
  }

  protected open(s?: Subject): void {
    this.model = s
      ? { id: s.id, name: s.name, code: s.code, active: s.active, slideFormat: s.slideFormat ?? 'theory', slideGuide: s.slideGuide ?? '', deckStyle: s.deckStyle ?? 'mixed' }
      : blankSubject();
    this.form.show();
  }

  protected save(): void {
    const { id, slideFormat, ...rest } = this.model;
    // No format picked for a new subject: the server chooses one from the name.
    const body = { ...rest, slideFormat: slideFormat || null };
    if (!body.name.trim()) return this.form.fail('Enter the subject name.');
    this.form.submit(id ? this.api.put(`subjects/${id}`, body) : this.api.post('subjects', body), () => {
      this.notify.success('Subject saved');
      this.load();
    });
  }
}
