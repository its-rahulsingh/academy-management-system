import { Component, inject } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { BrandingService } from './core/branding';
import { ProgressComponent } from './core/loading';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, ProgressComponent],
  template: `<app-progress /><router-outlet />`,
})
export class App {
  // Created here so the tab icon and title follow whoever is signed in, on every page.
  private readonly branding = inject(BrandingService);
}
