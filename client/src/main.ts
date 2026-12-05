import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { inject, provideAppInitializer } from '@angular/core';
import { bootstrapApplication } from '@angular/platform-browser';
import { provideRouter, withComponentInputBinding, withInMemoryScrolling } from '@angular/router';
import { App } from './app/app';
import { routes } from './app/app.routes';
import { academicYearInterceptor } from './app/core/academic-year.service';
import { sessionInterceptor } from './app/core/api';
import { loadingInterceptor } from './app/core/loading';
import { AuthService } from './app/core/auth.service';

bootstrapApplication(App, {
  providers: [
    provideHttpClient(withInterceptors([loadingInterceptor, academicYearInterceptor, sessionInterceptor])),
    provideRouter(routes, withComponentInputBinding(), withInMemoryScrolling({ anchorScrolling: 'enabled', scrollPositionRestoration: 'top' })),
    // Ask who is signed in, without holding the first screen: public pages show at once, guards of signed-in pages wait.
    provideAppInitializer(() => { void inject(AuthService).ready(); }),
  ],
}).catch(error => console.error(error));
