// Ojas (academy edition) Android and iOS apps. The app is a native shell that opens the Ojas website, so every login (owner,
// super admins, admins, accountants, staff, faculty, students) and every screen is the same as on the web. See README.md.
//
// Set the website's address before `npx cap sync`; it is written into the native projects:
//   OJAS_APP_URL=https://app.yourdomain.com npx cap sync
// A local test address (http://10.0.2.2:4200 from the Android emulator) is allowed for development builds only.
const fs = require('fs');
const path = require('path');

const url = (process.env.OJAS_APP_URL || '').replace(/\/+$/, '');
if (!/^https?:\/\/[^/]+$/.test(url)) {
  throw new Error('Set OJAS_APP_URL to the website address, e.g. https://app.yourdomain.com (no path).');
}

// The offline page (shown when the website cannot be reached) needs the address for its Try again button.
fs.writeFileSync(path.join(__dirname, 'www', 'app-url.js'), `window.APP_URL = ${JSON.stringify(url)};\n`);

module.exports = {
  appId: 'in.ojas.academy',
  appName: 'Ojas',
  webDir: 'www',
  // Lets the website recognise the app (client/src/app/core/native-app.ts).
  appendUserAgent: 'OjasMobile/1.0',
  backgroundColor: '#ffffff',
  server: {
    url,
    errorPath: 'offline.html',
    cleartext: url.startsWith('http:'),
  },
  android: {
    allowMixedContent: false,
  },
  ios: {
    // Keeps the pages clear of the notch and the home bar.
    contentInset: 'always',
  },
  plugins: {
    // A notification that arrives while the app is open still shows (iPhone); Android shows it inside the page.
    PushNotifications: { presentationOptions: ['badge', 'sound', 'alert'] },
  },
};
