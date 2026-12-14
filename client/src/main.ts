import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { inject, provideAppInitializer } from '@angular/core';
import { bootstrapApplication } from '@angular/platform-browser';
import { provideRouter, withComponentInputBinding, withInMemoryScrolling } from '@angular/router';
import { App } from './app/app';
import { routes } from './app/app.routes';
import { academicYearInterceptor } from './app/core/academic-year.service';
import { Notify, sessionInterceptor } from './app/core/api';
import { loadingInterceptor } from './app/core/loading';
import { AuthService } from './app/core/auth.service';
import { startNativeApp } from './app/core/native-app';

// Inside the Android/iOS app only: file downloads, printing and the back button (see native-app.ts).
let notify = (message: string) => { if (message) console.info(message); };
startNativeApp(message => notify(message));

bootstrapApplication(App, {
  providers: [
    provideHttpClient(withInterceptors([loadingInterceptor, academicYearInterceptor, sessionInterceptor])),
    provideRouter(routes, withComponentInputBinding(), withInMemoryScrolling({ anchorScrolling: 'enabled', scrollPositionRestoration: 'top' })),
    // Ask who is signed in, without holding the first screen: public pages show at once, guards of signed-in pages wait.
    provideAppInitializer(() => { void inject(AuthService).ready(); }),
  ],
}).then(app => {
  const notifier = app.injector.get(Notify);
  notify = message => message ? notifier.success(message) : notifier.clear();
}).catch(error => console.error(error));
