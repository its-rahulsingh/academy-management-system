# Ojas mobile apps (Android and iOS)

One app for everybody. The app opens the Ojas website inside a native shell ([Capacitor 6](https://capacitorjs.com)),
so **every login and every feature of the website is in the app**, and each website release reaches the apps at once
without a store update:

| Login | Lands on | Everything they have on the web, for example |
|---|---|---|
| Platform owner | `/platform` | academies, plans, invoices, analytics |
| Super Admin, Admin, Accountant, Staff | `/app/dashboard` | students, admissions, fees and receipts, faculty and payouts, expenses, tests, lectures and attendance, reports, Teaching Studio |
| Faculty | `/teacher` | QR or location clock-in, roll call for their lectures, sessions and pay, Teaching Studio |
| Student | `/student` | subjects, test results, report card, attendance, notes, leave |

What the shell adds to the website (code: `client/src/app/core/native-app.ts`, the same file as in the School Edition, and the native files listed below):

- **Opens on the sign-in page**, and **stays signed in for 30 days** of use (the server gives the app a 30-day sliding
  sign-in, browsers keep 8 hours: `SessionService.MobileAppSession`). Disabling a user or changing a password still signs
  the app out at once.
- **Downloads**: Excel exports, receipts, expense proofs, Teaching Studio PowerPoint and PDF go to the phone's share sheet
  (save to Files, open in Excel, send on WhatsApp).
- **Printing**: receipts, report cards and attendance registers open the phone's print dialog, which can also save as PDF.
- **Back button** (Android): closes an open dialog, then goes back, then to the login's home page, then leaves the app.
- **Camera** for the clock-in QR code and photos, **location** for location clock-in (asked when first used).
- An **offline page** with *Try again* when the website cannot be reached.
- Pages stay clear of the status bar, the notch and the keyboard; the bars take the brand colour.

The app recognises itself by `OjasMobile/1.0` in its user agent (`capacitor.config.js`).

## Folder

```
mobile/
  capacitor.config.js   app id, name, the website address (from OJAS_APP_URL)
  www/                  offline page and logo (the website itself is not bundled)
  android/              Android Studio project (Gradle)
  ios/                  Xcode project
```

Native code written for this app:
- `android/app/src/main/java/in/ojas/academy/MainActivity.java`: edge-to-edge insets, bar colours, saving the sign-in cookie.
- `android/app/src/main/java/in/ojas/academy/AppPrintPlugin.java`: printing.
- `ios/App/App/AppDelegate.swift` (`MainViewController`, `AppPrintPlugin`) and `Base.lproj/Main.storyboard`: printing on iOS.
- Permissions: `android/app/src/main/AndroidManifest.xml`, `ios/App/App/Info.plist`.

## Build

Needs Node 20+, and for Android JDK 17 and the Android SDK (Android Studio installs both). iOS needs a Mac with Xcode
and CocoaPods.

```bash
cd mobile
npm ci
OJAS_APP_URL=https://app.yourdomain.com npx cap sync    # the live website, https only for store builds
```

**Android test build** (installs on any phone with "install unknown apps" on):

```bash
cd android && ./gradlew assembleDebug        # app/build/outputs/apk/debug/app-debug.apk
```

To try it against a local copy: run the API and `npm start` in `client` (port 4200), then
`OJAS_APP_URL=http://localhost:4200 npx cap sync android`, build, and `adb reverse tcp:4200 tcp:4200` so the
emulator's `localhost` reaches this computer. (`http://10.0.2.2:4200` also works, but the camera only works on `localhost` or https.)

**Android store build**: create the upload key once and keep it safe (losing it means asking Google to reset it):

```bash
keytool -genkeypair -v -keystore android/upload.jks -alias upload -keyalg RSA -keysize 2048 -validity 10000
```

and put its details in `android/keystore.properties` (both files are git-ignored; never commit them):

```
storeFile=upload.jks
storePassword=...
keyAlias=upload
keyPassword=...
```

Then `cd android && ./gradlew bundleRelease` gives `app/build/outputs/bundle/release/app-release.aab` to upload to
Google Play. A release build refuses to build unless the website address is `https://`.

**iOS** (on a Mac): `OJAS_APP_URL=https://... npx cap sync ios` (runs `pod install`), `npx cap open ios`, choose
the team under *Signing & Capabilities*, then *Product → Archive* and upload to App Store Connect.

Version numbers: Android `versionCode` / `versionName` in `android/app/build.gradle`; iOS *Version* and *Build* in Xcode.
Raise them for every store upload. A store update is only needed when the native shell changes; website changes reach
the apps immediately.

## Notifications

Every login has a bell (top bar, or beside the name in the office side menu) listing its notifications: fee receipts and reminders, faculty payouts, marks, absence from a lecture, leave requests and decisions, and notices from the office.
The office sends notices from **Administration → Notices** (to everyone, all students, one class, the teachers or the
office), and **Send a test to me** there checks the whole chain. The bell works on the website and in the apps with
nothing to set up.

To also make notifications **pop up on phones**, set up the two delivery services once. Until then the apps run normally,
skip asking for notification permission, and everything still appears under the bell.

**Android (Firebase Cloud Messaging, free):**

1. In the [Firebase console](https://console.firebase.google.com) create a project (Google Analytics not needed), then
   *Add app → Android* with package name `in.ojas.academy`. Download `google-services.json` and put it at
   `mobile/android/app/google-services.json`. It identifies the app, not a secret, and can be committed.
2. Rebuild the app (`npm run android`, or the release build). The build picks the file up by itself.
3. Firebase console → Project settings → *Service accounts* → **Generate new private key**. This JSON file **is a
   secret**: never commit it. On the server set `Push__FirebaseServiceAccount` to its contents (or the contents
   base64-encoded) and restart.

**iPhone (Apple Push Notification service):**

1. Apple Developer → *Certificates, IDs & Profiles → Keys* → create a key with **Apple Push Notifications service**.
   Download the `.p8` file once (a secret) and note its *Key ID* and your *Team ID*.
2. In Xcode: target *App* → *Signing & Capabilities* → **+ Capability → Push Notifications**.
3. On the server set `Push__ApnsKey` (the `.p8` contents, or base64), `Push__ApnsKeyId`, `Push__ApnsTeamId` and
   `Push__ApnsBundleId` = `in.ojas.academy`. For an app run from Xcode also set `Push__ApnsSandbox` = `true`;
   TestFlight and App Store builds use the default (`false`).

After either one: sign in to the app on a phone, allow notifications when asked, and use **Send a test to me**.
Signing out stops the phone receiving that login's notifications; a phone gets only the notifications of the login
signed in on it.

## Launch checklist (the team does these; they need the company's accounts)

1. **Decide the app id before the first upload**: it is `in.ojas.academy` now and can never change after publishing.
   It is set in `capacitor.config.js`, `android/app/build.gradle` (`namespace`, `applicationId`), the Java package folder
   and the Xcode bundle identifier.
2. **Accounts**: Google Play Console (one-time fee) and Apple Developer Program (yearly fee), in the company's name.
3. **Store listing**: name, short and full description, screenshots (phone and tablet), feature graphic (Play), icon
   (Play needs 512×512; render `client/public/ojas-logo.svg`), category *Education*, contact email.
4. **Privacy**: a privacy policy URL on the website; Play *Data safety* and Apple *App Privacy* forms: the app handles
   names, contact details, student records, payments made at the academy (no card data), photos the user chooses, and
   location only at clock-in. No tracking or advertising.
5. **Review access**: give Google and Apple a demo academy login (a separate demo tenant, not real data) in the review
   notes, and explain that one app serves office staff, faculty and students of each subscribing academy.
6. **Apple guideline 4.2** (apps that are "just a website"): the review notes should mention the native parts: printing,
   the share sheet for files, camera QR clock-in, location clock-in, push notifications, offline handling.
7. Android target: API 36 (Android 16), as Google Play requires for new apps from August 2026.

## Not in the apps yet

- **Pop-up notifications need the setup above** (Firebase for Android, an APNs key for iPhone); without it they appear
  only under the bell. Delivery to a real phone was not tested here (it needs those accounts); the server's Firebase and
  Apple senders are tested against stand-ins of both services.
- **Working offline**: the apps need the internet, like the website.
- **iOS was not built or run here** (no Mac): the Xcode project, plugin and permissions are in place but need a first
  build on a Mac. Android was built and tested on an Android 16 emulator: every login (on a private test copy, not your running
  servers), downloads, printing, back button, camera, and staying signed in after a restart.
