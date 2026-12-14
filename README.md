# Ojas

Multi-tenant finance management for academies, sold on subscription.

- **You (platform owner)** create academies, choose their plan, and issue each one a Super Admin login.
- **Each academy** signs in with its own academy code, manages its own staff logins, and sees only its own data.
- **Free, Basic and Pro plans**: new academies start on the Free plan (25 students, 2 faculty, 1 login, 50 emailed receipts a month) with no trial and upgrade when they need more. The owner edits limits and creates plans on the Plans page. A paid plan that is not renewed falls back to Free instead of locking the academy out: a trial on the day after it ends, a paid plan when its grace period ends. The move happens on the academy's next request (the billing job is only a backup), so the academy never sees a locked screen; suspended academies and cancelled subscriptions stay locked, and so does everyone if no Free plan is active. Limits never delete anything. The website's price list, its "paid plans from" line and the price answers in its FAQ are read from these plans (`GET /api/public/plans`): a plan appears when it is active and marked *Show on the website's price list*, one can be marked *Most popular*, and a plan coded `<code>-yearly` shows as the yearly price of `<code>`.

Stack: Angular 21 · ASP.NET Core 10 · PostgreSQL · one Docker container (Render).

## Roles

| Role | Belongs to | Can do |
|---|---|---|
| Owner | Platform | Create/suspend academies, plans, subscriptions, invoices, each academy's logo and tagline. Has no access to academy data screens. |
| Super Admin | One academy | Everything in the academy, including the subscription, academic years, logo/tagline, the daily activity report and other Super Admins. |
| Admin | One academy | Everything except the subscription, academic years, logo/tagline and the daily activity report. Cannot manage Super Admins. |
| Accountant | One academy | Fees, refunds, discounts, expenses, payouts, faculty teaching time, reports. |
| Staff | One academy | Students, online admissions, fee collection, test marks, classes and student attendance. Sees no expenses, payouts or totals. |
| Faculty | One faculty member | Their own portal only: clocks in and out of classes, takes the roll for their own lectures, sees their own sessions and pay. Created from the Faculty screen. |
| Student | One student | Their own portal only: fees, receipts, subjects and test results. Created from the student record. |

Faculty and student logins do not count towards the plan's user limit. Every new login is emailed its sign-in details and
starting password, and must choose its own password before it can do anything else. Passwords need at least 5 characters; ten
wrong attempts lock an account for 15 minutes.

Endpoints require a *permission*; roles map to permissions in `server/Academy.Api/Infrastructure/Auth/Permissions.cs`.

## What an academy gets

Students and courses · fee payments with numbered, printable receipts · discounts, surcharges and refunds ·
faculty and payouts · expenses · tests and report cards · dashboard · reports with CSV export ·
email fee reminders · user management · activity log · online admission form with QR code · own logo and tagline ·
faculty portal with QR / location clock-in · student portal · day/week/month reports and a daily activity report in Excel.

Money entries are never edited or deleted. A mistake is **voided** with a reason and re-entered, so totals always reconcile.

### Academy logo and tagline

The Super Admin (**Academy profile**) or the owner (academy page in the console) uploads a logo and sets a tagline.
The logo appears beside the academy name for every user, on the browser tab, on the sign-in page once the academy code
is typed, on the admission form and on every Teaching Studio slide (screen, PowerPoint and PDF). Every plan, including
Free, shows the academy's own logo. **"Powered by Ojas"** appears in the app and portal footers, on the admission form,
receipts, report cards, emails and slides. Images are resized in the browser and stored in the database (Render's disk is not
persistent); only PNG, JPEG and WebP are accepted, checked from the file's own bytes.

### Buttons for the academy's own website

**Academy profile → Buttons for your website** gives each academy two plain links, each with a copy button, ready
button code (`<a … target="_blank" class="btn">`, so it takes the website's own button style) and a QR code:

- **Login**: `/login/<code>` opens the sign-in page with the academy code filled in and locked, the academy's logo and
  name shown. An unknown code says the link is not valid. `/login` stays
  the general page. Signing out, or a session ending, brings academy users back to their academy's link.
- **Apply now**: `/apply/<code>`, the admission form.

The code in these links is a public name, not a key: changing it only shows another academy's public login page.
Every decision is made by the server: sign-in checks the email and password against that academy (rate-limited, with
lockout), and the admission form only accepts applications while admissions are on, rate-limits each visitor, refuses
duplicates, caps waiting applications at 1,000, drops bot submissions through a hidden field, and nothing becomes a
student until the academy approves it. Academy codes cannot be changed after creation, so printed links keep working.

### Online admissions

**Admissions** shows the academy's public form link (`/apply/<academy code>`) and a QR code to print or download.
Anyone can apply without signing in; applications wait in a queue until staff **approve** them (choosing course, fee and
date — the student is created in the selected academic year) or **reject** them with a reason. The form can be closed at
any time. Spam protection: per-IP rate limit, a hidden honeypot field, duplicate check by phone and course, and a cap
of 1,000 pending applications per academy.

### Subject master

**Subjects** holds the subjects the academy teaches (name, optional short code, active/inactive). Courses list the
subjects they teach and faculty list the subjects they teach (both picked by tick boxes). A test is set in one of its
course's subjects, chosen from a dropdown, so report cards group results by real subjects. Rules: names are unique per
academy ignoring case; a subject that has tests in a course stays linked to that course; inactive subjects cannot be
newly linked but keep their history; renaming a subject renames it everywhere. Logged teaching time can record which of
the faculty member's subjects the class was in.

Upgrading from free-text subjects is automatic: the migration creates one subject per distinct typed name (ignoring
case and spaces; the most used spelling wins), puts tests with no subject under "General", points each test at its
subject and links each course to the subjects its tests were in.

### Faculty pay: package or hourly

Each faculty member is paid either a **package** (fixed amount, e.g. annual) or **hourly**. For hourly faculty, staff log
each class as whole **minutes** (e.g. 85 min); pay = minutes × hourly rate ÷ 60, rounded to the paisa. The rate is copied
onto each logged session, so changing it later never re-prices past classes. Owed = earned − paid for both kinds, and
payouts cannot exceed it. A logged session that has already been paid for cannot be voided until the payout is voided.

### Faculty portal: clock in and clock out

A faculty member given a **portal login** (Faculty screen → *Give portal login*) signs in with the academy code and lands
on their own portal (`/teacher`), built for a phone. They only tap **Clock in** when a class starts and **Clock out**
when it ends; the server's clock gives the minutes, and a live timer runs for them while the class is on.

- **QR code (the default).** An admin opens **Class check-in**, which shows a QR code that changes every 20 seconds
  (each code works for one minute and is signed with the academy's own secret, so a photo of it is useless later).
  The faculty member scans it with the portal's scanner, or with the phone's own camera app, which opens the portal.
  A class clocked in *and* out by QR is **approved at once**.
- **Location (when no admin is free).** The Super Admin sets the academy's location and an allowed distance on
  **Academy profile**. Faculty can then clock in or out by location within that distance; those classes wait in
  **Waiting for approval** on the Faculty screen, which shows how each end was proved (QR, or location and distance).
- Under a minute is treated as a mistaken tap and discarded.
- **Longest normal class** (Academy profile, default 3 hours): a longer class always goes for approval, even by QR, and
  the faculty member is emailed once to clock out. Admins see a "probably forgot to clock out" alert.
- **Late clock-out:** the faculty member can enter when the class really ended; an admin **stopping** a class can too.
  Either way it goes for approval, with the tap time and the entered time both shown.
- **Midnight:** a class still running is closed automatically ("needs an end time"), pays nothing until the faculty
  member or an admin enters when it ended, and no longer blocks the next clock-in.
- **Forgot to clock in:** the faculty member enters the date, start and end times and a reason (up to 31 days back).
  It is marked as a manual request and always needs approval; it cannot overlap another class.
- **Classes running now**, with live timers, is on the dashboard and the Class check-in page for Admins and Super Admins.
- Package faculty clock in and out too; their classes are recorded as attendance at no extra pay, approved
  automatically unless the academy turns that off. Their portal shows time taught, days present and package balance.
- **Faculty → Attendance** shows each faculty member's days present, classes and time for a month, with an Excel download.
- The portal also has the month's figures, sessions by month (All / Waiting / Approved / Paid), and **My payments**.
  Payouts are not tied to sessions, so a session shows as *Paid* once payouts cover it, oldest first.

### Classes and student attendance

Every class taught is a **lecture**: who taught it, the subject, the courses (batches) in the room, what was taught, the
presentation shown and who attended. It connects the faculty clock, Teaching Studio and student attendance.

- **Clocking in starts the lecture.** The clock-in dialog asks which courses are in the class (several can be picked for a
  combined batch; last time's choice is remembered). Clocking out ends it, and the topic typed at clock-out is the lecture's topic.
  A clock under a minute is discarded together with its lecture.
- **Taking the roll.** While clocked in the teacher's phone shows *Take attendance*. Everyone starts as present (students on
  approved leave as E, *on leave*), so the teacher taps only the absent (A) or late (L) students; the class list is the active students of the courses in that date's academic
  year. Lectures from the last 7 days without a roll are listed on the portal. A teacher can only open their own lectures, and
  only for 7 days; after that the office corrects them.
- **Presentation and slides covered.** A deck presented while the teacher is clocked in is linked to the lecture, with how far
  the class got (the furthest slide shown, e.g. *slides 1–14 of 20*) and any saved writing. Opening another deck replaces it.
- **Classes → Day view** (`/app/lectures`, Super Admin, Admin and Staff): the day's lectures as a timeline (time, teacher,
  subject, courses, topic, chapters, homework, presentation, present/late/absent with names, and *on time* or *N min late*
  against the timetable), timetabled classes not held, students absent that day and the lectures they missed, courses that had
  no lecture, and the number of rolls not taken. On a holiday nothing is expected. Any earlier day can be opened, and
  **⤓ Excel** downloads the lectures and the full attendance list.
- **Chapters and homework at clock-out.** The clock-out dialog lists the syllabus chapters of the lecture's courses (and subject)
  to tick, and has a homework box. The office can change both with *Edit* on the day view. Students see the last two weeks'
  homework of their course in their portal.
- **Recording from the office.** For a teacher without a portal login, or a class nobody clocked in for, the office records the
  lecture (date, times, teacher, subject, courses, topic) and takes the roll. These do not change teaching time or pay, which
  still come from clock-ins. Only office-recorded lectures can be deleted; a clock-in lecture is rejected on the Faculty screen.
- **Absent 3+ days in a row.** The day view lists students absent that day who were absent on each of their last three or more
  days with a roll (a day counts as absent only if they missed every lecture they were marked in), with their phone number.
- **Students and report cards.** The student portal shows the attendance %, per subject when there are several, and the
  latest lectures with present/late/absent and the topic. The report card has an attendance column and a per-subject table.
  Only lectures with a roll count.
- **Timetable** (Classes → Timetable): each course's weekly classes (day, time, subject, teacher), with clash checks for the
  course and the teacher, and *same time Monday to Saturday*. At clock-in the teacher's current timetable class (from 20 minutes
  before it) picks the courses and subject. A class counts as held when a lecture with its course started between half an hour
  before it and its end; a late start is more than 5 minutes after it.
- **Syllabus** (Classes → Syllabus): chapters per course and subject, added one per line, reordered and renamed. A chapter is
  done once a lecture covered it, or when ticked by hand. Students see the progress per subject.
- **Leave and holidays** (Classes → Leave & holidays): students ask for leave from their portal (up to 5 waiting); the office
  approves or rejects it, or records approved leave directly. Approved leave turns that student's absences on those days into
  *on leave* (E), which does not count either way; deleting it turns them back. Holidays are days with no classes expected
  (the day view, register and insights leave them out). Students see the coming holidays.
- **Register** (Classes → Register): a course's month as students × days, like the paper register: P, L, A, E (on leave),
  H (holiday), or e.g. *2/3* for a day with several lectures; attended/lectures and % per student. Excel and print.
- **Insights** (Classes → Insights, last 4 weeks to 6 months): attendance week by week, by course and by subject (lowest
  first), each teacher's lectures, time, timetabled classes held, late starts and rolls taken, and the students below 75%
  (with at least 4 lectures marked) with their phone numbers, to follow up.
- No emails are sent for absences.
- Clock-ins from before this feature were turned into lectures (without courses or a roll) so earlier days show their classes.

### Student portal

A student given a **portal login** (student record → *Give portal login*) signs in with the academy code and sees
(`/student`) their course and year, their subjects and who teaches them, latest test results and the full report card.
**Nothing about money**: the agreed fee and any discount stay with the office. Instead, whenever a payment or refund is
recorded (or voided), the student is **emailed a receipt** showing that payment, paid to date and balance due, sent as
the academy. Students without an email on record get no email; the office receipt can still be printed.

### Fees: settling the last instalment

**Settle balance** on a student's record records the final payment (if any) and writes off the rest, with a reason.
The student becomes **Settled**: nothing is due, reminders stop, and the student is not told the written-off amount.
Write-offs are reported separately from discounts (reports, Daily report, Excel) and can be voided if made by mistake.

### Promote to next year

**Students → Promote to next year**: pick the year (and course), tick the continuing students and set each one's new
course and fee. Each gets a new record in the next year, linked to last year's; the old record becomes inactive but keeps
its payments, and anything still unpaid there is shown on the new record and stays collectable. The student's portal
login moves to the new record and their report card covers both years. Others can be marked inactive in the same step.

### Reports and the daily activity report

**Reports** groups money in and out **day by day, week by week (Monday–Sunday) or month by month** within the chosen
dates, and every download is an Excel workbook (CSV is still available with `?format=csv`). The summary workbook follows
the grouping picked on screen.

**Daily report** (Super Admin) lists everything that happened in a date range — admissions, online applications, fee
payments, refunds, discounts and surcharges, expenses, faculty payouts, teaching time and tests — with who entered it,
plus totals by day, week or month. *Download Excel* gives the same grouping on one sheet and every entry, with filters,
on another. Voided money and rejected or withdrawn teaching time are listed but left out of totals. Times are Indian time.

### Expense proof

Each expense can carry up to five bills, invoices or payment screenshots (photos or PDFs, 5 MB each), attached when it
is recorded or later. Phone photos are shrunk in the browser before upload. Files are stored in the database
(`expense_proofs`), because the server's own disk does not survive a restart on Render; the type is checked from the
file's bytes, and only images and PDFs are accepted. The Expenses list shows 📎 with the number of files; the Excel
export has a *Proof attached* column. A voided expense keeps its proof and it can no longer change. The Super Admin can
set **Proof rule → required above ₹X**: larger expenses then cannot be saved without a bill, and their last bill cannot be
removed. Removing a bill shows as a flag on the activity dashboard.

### Activity log dashboard

**Activity log → Dashboard** (Super Admin and Admin) turns the log into numbers and charts for a chosen period: total
actions against the previous period, active users, money edits, deletions, after-hours actions and failed sign-ins;
activity over time (created / changed / deleted, day, week or month); a busiest-hours heatmap; what was worked on; and
activity by user. **Needs attention** flags actions worth a second look:

| Flag | When |
|---|---|
| 🔴 Red | A payment or refund cancelled or its amount changed · a student's agreed fee lowered · a discount or write-off at or above the large-amount alert (default ₹5,000, Super Admin can change it) |
| 🟠 Orange | An expense or faculty payment cancelled · a bill removed from an expense · a smaller discount given by someone other than the Super Admin · a smaller write-off · 5+ deletions or cancellations within 10 minutes · staff working between 10 PM and 6 AM · a sign-in from a network the account has not used before |
| 🟡 Yellow | 3+ wrong passwords for an account in a day (orange at 10+) · a faculty class's time edited · a typed-in or corrected class approved |

The Super Admin marks a flag **reviewed** to clear it (it can be reopened). Flags are worked out from the log each time;
only the reviewed marks are stored. Wrong-password attempts are now logged for this. **History** (on a student, a
faculty member, an expense, a flag or any row of the full log) shows that record's changes newest first, including its
payments and discounts, bills, or classes and payouts.

### Teaching Studio (notes to PowerPoint)

**Teaching studio** (Super Admin, Admin, and faculty in their portal) turns a chapter's notes into a classroom
presentation in the style used by coaching institutes: one question per slide, with space for the teacher to solve it.

1. Pick the course, subject and syllabus chapter (or type a title), then paste the notes or upload a Word file, text
   file, PDF or photo.
2. The slides are made: a section title for each heading, and one slide per question, with options for multiple choice
   and the answer or solution kept as the teacher's private answer.
3. The teacher reviews and edits each slide (type, question, options, private answer, writing space), adds blank board
   slides and **key points** slides (short bullet points, no work area), adds a **picture** to any slide (a diagram or
   figure, shrunk in the browser to fit), reorders or deletes, and sets the style: the label on question slides ("QUESTION", "SOLVE", "CONCEPT CHECK";
   chosen by subject), the colour and a blackboard or whiteboard look. The academy's logo and name are on every slide.
4. **Download PowerPoint** builds the .pptx in the browser: a title slide, then the slides with a work area; each answer
   goes into the **presenter notes**, so the class sees only the question.

**Converting.** With an Anthropic API key (`Anthropic__ApiKey`, or `ANTHROPIC_API_KEY`) the notes are converted by
Claude, which handles any notes, PDFs and photos of notes, writes formulas in Unicode (x², H₂SO₄) and keeps Hindi as
Hindi. The teacher picks the model: **Quick** (Claude Haiku 5.5), **Balanced** (Claude Sonnet 5.5) or **Best** (Claude
Opus 5.5); `Teaching__Models__quick|balanced|best` swaps the model behind a choice. Without a key, without credits, or
if the AI fails, built-in rules convert notes written the usual way (numbered lines, "Q1", "Example", options a–d,
"Ans:" / "Solution:"); PDFs and photos then need AI.

**Long notes go in parts.** One AI answer can hold about 16,000 tokens, roughly 40 to 60 slides. Longer notes are sent
in parts, up to three at once, and the slides are joined in order:
- Text is cut into parts of up to 15,000 characters, between paragraphs and preferably at a heading.
- A PDF is cut into ranges of 15 pages. The whole file goes with each part and is cached after the first part, so the
  later parts read it at a fraction of the price.
- Each part is told where it sits in the chapter and what the earlier parts covered. Only the first part makes the
  title slide, and only the last part makes the summary.
- A part whose answer still runs out of room is cut in half and tried again (at most twice).
- A part the AI cannot do is made by the built-in rules, or for PDF pages reported as missing, and the AI keeps the
  rest of the slides.
- The credits charged are what the successful parts used, priced request by request. The estimate before converting
  counts every part, and the studio says how many parts the notes need.
- Requests are streamed, so a long answer does not time out.

**Who may use the studio.** Each faculty record has a **Teaching studio** setting, and it is **No access** for every
teacher until an admin changes it (teachers who existed before this setting also start with no access):
- *No access*: the studio is hidden from their portal and its pages answer 403.
- *View only*: they open, present (with the pen and the phone remote) and download the slides shared with teachers of
  their subjects, and read the answers. They cannot make, change, copy or share slides.
- *Can create*: they also make slides with AI or the rules, change and share **their own** slides, and **make a copy**
  of anyone else's to adapt it. Someone else's slides open read-only for them.
- Super Admins and Admins can do everything with every deck. Classes taught (the writing) are seen by the teacher who
  taught them and by Super Admins and Admins.

**Course library.** Slides are arranged **course → subject → syllabus chapter**: the studio's **Course library** tab lists
each subject of the chosen course with its syllabus chapters (taught ones ticked) and the slides for each chapter, with
▶ to present and **＋ Make slides** to start a deck for that chapter. Slides linked to a chapter of the same name in
another course show under that chapter too. **All presentations** lists every deck the login can see. A deck's subject
and chapter can be changed in the editor; the courses it belongs to are set in **Who can see it**:
- **Only me** (draft): its maker and the admins;
- **Teachers**: also teachers with studio access who teach its subject (a teacher with no subjects set sees all shared
  slides) — their reference for what to teach;
- **Teachers and students**: also the students of its courses, as study material and revision notes.

**Slide formats by subject.** Each subject on the **Subjects** page has a slide format and optional instructions
(up to 600 characters, e.g. "End every chapter with 5 practice sums"). The AI follows both, and the built-in rules lean
on the format:
- *Numericals* (picked for Maths, Physics, Chemistry, Accounts, Statistics): formulas, worked examples, derivations and
  practice problems with room to solve;
- *Diagrams* (Biology, Geography, Science): diagrams to draw and label, key terms, short explanations, quick checks;
- *Theory* (English, History, languages and the rest): key points, definitions, examples and summaries; the rules turn
  plain paragraphs into key points slides.
New subjects get a format from their name unless one is picked; the upgrade did the same for existing subjects and
linked existing decks to the subject of the same name.

**AI credits.** AI use is paid for in credits: **1 credit is ₹1 of real AI cost**, worked out from the tokens Claude
reports for each conversion at Anthropic's price for the model and `Teaching__InrPerUsd` (default 88). So a cheaper
model uses fewer credits for the same chapter.

- *Plans* set **AI credits a month** (blank unlimited, 0 no AI), which **models** teachers may pick, and an optional
  **top-up pack** (credits and price). Monthly credits start again on the 1st (India time); bought credits roll over.
  An academy without a subscription falls back to `Teaching__MonthlyAiCredits` (default 1,000). The old "conversions a
  month" limits were converted at 22 credits a conversion (60 became 1,320).
- *Before converting* the studio shows about how many credits each model will use for the notes on screen.
- *While converting* the estimate is **held** under a row lock, so teachers converting at the same moment cannot spend
  the same credits. When Claude answers, the hold is closed and the academy is charged what was actually used; if the
  AI fails, the whole hold is given back and the built-in rules make the slides.
- *When credits run short* a conversion whose estimate does not fit is refused with choices: a cheaper model that fits,
  the built-in rules (free), or more credits (and a tip to split very large notes). A conversion that did fit its
  estimate is always allowed to finish; if it cost a little more than was left, the difference comes off next month.
- *Warnings and caps:* Super Admins are emailed once a month when less than a fifth of the month's credits is left, and
  the studio shows a banner. Super Admins and Admins set the model teachers start with and an optional monthly limit
  per teacher (**AI settings** in the studio).
- *Buying and giving:* the Billing page raises an invoice for a top-up pack (paid online or recorded by the owner, like
  any invoice); paying it adds the credits. The owner can also give credits from the academy's page, which shows the
  month's real AI cost in dollars by model and the recent ledger. Every hold, charge, refund, top-up and gift is a
  ledger line (`ai_credit_entries`) that is never edited.

**Presenting live.** **▶ Present** opens the deck full screen (`/present/{id}`) for the classroom screen or smart board:
- a pen in five colours, a highlighter, an eraser, undo and clear; with a stylus, touches of the palm are ignored;
- **the writing is saved as the class goes.** The first stroke starts a *class* (`teaching_sessions`, holding a copy of
  the slides as presented); each slide's writing is saved about 1.5 seconds after the pen lifts
  (`teaching_session_inks`, one row per slide, points as fractions of the slide), and once more on leaving or closing
  the tab. A reload or a crash continues the same class (`?session=` in the address). Writing on blank board slides is
  kept the same way;
- arrow keys, Page Up/Down (presentation clickers) and Space move the slides; B blanks the screen; F is full screen;
- **📱 Phone remote:** a QR code opens `/remote/{id}` on the teacher's phone (signed in as themselves). The phone shows
  the slide on the board, its **private answer** and the next slide, with big Back / Next buttons (or swipe), Blank board
  and Wipe ink. Board and phone stay in step through a server-sent event stream; the server keeps only the slide number,
  in memory, per teacher and deck.

**Sharing with students.** With **Teachers and students** chosen, students of the deck's courses find it under **Notes** in
their portal, grouped by subject and then by syllabus chapter: every slide, the answers if shared, and a download. They
always see the latest saved version; the teacher's source notes are never sent. Choosing **Only me** or **Teachers**
hides it from students again.

**Classes taught.** Under the editor, **Classes taught** lists each class with how many slides have writing. The teacher
can **View** it, **Continue** it on the board, download it as a **PDF**, or **Share with students** (off by default;
the deck must be published first). Students then pick the class above the slides on their Notes page and see the slides
exactly as taught, with the teacher's writing on them; answers follow the deck's "Students can see the answers" setting.
A class keeps its own copy of the slides, so editing the deck later never moves the writing.

**PDF download.** Teachers (deck, or a class with its writing) and students (slides, or a shared class) can download a
PDF. It is made in the browser: each slide is laid out off-screen by the same component the screen uses and painted to a
picture, the writing is drawn on top, and the pages are written into a PDF without any library. Answers are added as
pages at the end for the teacher, and for students when the teacher shares them.

### Owner analytics

**Platform → Analytics** (owner only) has five tabs. It shows counts, times and totals per academy, never an academy's
own records.

| Tab | What it shows |
|---|---|
| Business growth | Monthly recurring revenue, revenue earned per month (each invoice spread over the months it pays for) and collected, new / upgrade / downgrade / lost revenue, academies by state, trial conversion and days to pay, revenue by plan, renewals in the next 30 days, overdue invoices, academies at 80%+ of a plan limit, academies lost with the reason |
| Academy health | A 0–100 score per academy (days active in the last 14, fees recorded, students added, features used), 🟢 active / 🟡 slowing / 🔴 going quiet (10+ idle days), last activity overall and per role, the set-up checklist and where academies get stuck, platform totals |
| Feature usage | Each feature by use, academies using it (adoption), speed, phone share and main role, an 8-week trend, features nobody used, what each role does, faculty and student portal adoption, mobile vs desktop |
| Peak hours & speed | Heatmap by day and hour (Indian time, also per academy), busiest hour, the quietest three hours to deploy in, busiest minute, most people online in an hour, typical and slowest-5% response times, slowest features, errors by feature, each academy's share of load and late-night use, background work (emails, invoices, auto-closed classes), deployment advice |
| Capacity & cost | Database size against the plan limit, growth per month and when it will be full, bill files, the biggest tables, emails today against the daily limit, and per academy: storage, emails, load, share of hosting cost, revenue and margin |

**How usage is tracked.** A middleware times every `/api` request and counts it in memory by academy, feature (named
from the route), role, device and hour; once a minute the counts are added to `usage_hours`, the accounts seen to
`usage_user_hours` and the busiest minute to `usage_peak_hours`. Hours follow Indian time. Rows hold counts and timings
only, no user names or records. Session checks and sign-ins count towards load but not as features. The database size
is recorded once a day (`database_size_days`). Hosting cost, the database limit and the daily email limit are set
under **Hosting cost and limits** (defaults: 1 GB, 100 emails a day). Each academy's cost share is half by its requests
and half by its storage. Usage figures start from the day this is deployed; revenue and health use existing data, so
they cover the past too.

## Academic years

Each academy has its own year master (Super Admin → **Academic years**). A new academy starts with an April–March year;
the Super Admin can change the dates of the current or a future year and add the next one. Once a year's last day has
passed it is locked. A switch at the top of every screen selects the year; the current year is chosen by default.

| Follows the selected year | Not tied to a year |
|---|---|
| Students (by the year they were admitted) and their fee status | Courses (catalogue; counts shown are for the selected year) and subjects |
| Payments, refunds, expenses, faculty payouts and teaching time (by date) | Faculty records, packages and hourly rates, what faculty are owed, the faculty portal (by month) and its approval queue |
| | Online admission applications (approved ones join the selected year) |
| Tests and report cards | Users, activity log, subscription |
| Dashboard and reports | |

Dues from earlier years stay visible on the dashboard and can still be collected. New admissions are blocked in a year that has ended.

## Project layout

```
client/src/app/
  core/        session, API client, guards, shared state helpers, API types
  shared/      dialog, pager, pipes
  features/    public/ (landing, sign-in)  shell/  academy/  platform/ (owner console)
server/Academy.Api/
  Domain/          entities
  Data/            DbContext (tenant filter + write guard + audit), table mappings, migrations
  Infrastructure/  auth, tenancy, billing, email, web plumbing, Startup.cs
  Features/        one file of endpoints per module
server/Academy.Api.Tests/   integration and unit tests
```

## How tenant isolation works

One database, shared tables, a `tenant_id` on every academy-owned row. It is enforced centrally in
`AcademyDbContext`, not endpoint by endpoint:

1. **Reads**: a global query filter adds `tenant_id = <caller's academy>` to every query.
2. **Writes**: saving stamps new rows with the caller's academy and throws on any cross-academy write.
3. **Gate**: every academy endpoint sits behind `TenantAccessFilter` (signed in, has an academy, subscription in good standing; otherwise HTTP 402).

Owner-console code opts out explicitly with `IgnoreQueryFilters()` and names the academy it acts on.
`TenantIsolationTests` proves one academy cannot read or change another's records.

## Configuration

See `.env.example`. Required: `ConnectionStrings__AcademyDb`, `OWNER_EMAIL`, `OWNER_PASSWORD`
(the owner account is created once, at first start; remove `OWNER_PASSWORD` afterwards).

Optional, each works without the other:

- **Phone notifications (`Push__*`)** – notifications always show under the bell in the website and apps; with these
  set they also pop up on phones: `Push__FirebaseServiceAccount` for Android, `Push__ApnsKey`, `Push__ApnsKeyId`,
  `Push__ApnsTeamId` and `Push__ApnsBundleId` for iPhone. Step by step in [mobile/README.md](mobile/README.md#notifications).
- **Email (`Email__*`)** – password-reset links, welcome emails, fee reminders, invoices, clock-out reminders.
  Recommended: set `Email__ResendApiKey` (or `Email__BrevoApiKey`) and `Email__FromAddress` (an address on the domain
  you verified with that service); mail then goes through its API over HTTPS, which works on hosts that block mail ports. Each academy's mail shows the academy's
  name as sender and replies go to the academy's own address (Academy profile → Emails); the mail itself always leaves
  from the platform's verified address. SMTP (`Email__Host` and friends) still works instead. Until configured, messages are written to the
  server log and marked *failed – not configured*. Any SMTP service works, for example Brevo, Zoho ZeptoMail, Amazon SES,
  or a Google Workspace / Gmail account with an app password (fine for testing, low daily limits). Use a sender address on
  a domain you own and add the provider's SPF and DKIM records to that domain, or messages will land in spam. After
  setting the variables and restarting, use **Send test email** on the owner Overview page.
- **Razorpay (`Razorpay__*`)** – online payment of subscription invoices. Until configured, academies pay you directly and you click *Mark paid*.
  Set the webhook URL in Razorpay to `https://<your-site>/api/billing/webhooks/razorpay` (events `payment.captured`, `order.paid`).

## Mobile apps

Android and iOS apps for every login (owner, academy staff, faculty, students) live in `mobile/`: a native shell around this
website that adds downloads, printing, the back button, camera and location, and a 30-day sign-in. See
[mobile/README.md](mobile/README.md).

## Run locally

Needs .NET SDK 10, Node 20.19+/22.12+, PostgreSQL.

```bash
# API (applies migrations and creates the owner on first start)
export ConnectionStrings__AcademyDb='Host=localhost;Database=academyflow;Username=postgres;Password=...'
export OWNER_EMAIL='you@example.com' OWNER_PASSWORD='at-least-5-characters'
dotnet run --project server/Academy.Api --urls http://localhost:5180

# Frontend (proxies /api to :5180)
cd client && npm ci && npm start     # http://localhost:4200
```

Sign in as the owner with the **academy code left blank**. Create an academy; its staff sign in with that academy's code.

## Tests

```bash
export ACADEMY_TEST_POSTGRES='Host=localhost;Port=5432;Username=postgres;Password=...'
dotnet test server/Academy.Api.Tests
```

Each run creates and drops its own database on that server.

## Deploy (Render)

`Dockerfile` and `render.yaml` build one container serving the API and the Angular app. Set the variables from
`.env.example` in Render → Environment. Migrations run at startup; **back up the database before deploying an upgrade**.

**Staying signed in.** The keys that sign sign-in cookies are kept in the database (`sign_in_keys`), so a restart or
deploy no longer signs everyone out. A sign-in lasts 8 hours, renewed while the user is active, and ends when the
browser is closed.

**Background jobs** run eight times a day, at 9 and 11 in the morning and 1, 3, 5, 7, 9 and 11 at night, Indian time:
the billing cycle, forgotten clock-outs, and retries of emails that failed. Nothing waits on them: new emails go out
within seconds, an academy whose plan lapsed moves to Free on its next request, and clocking in closes the teacher's own
class left running from an earlier day. Between runs a quiet academy makes no database queries, so the database can sleep.

### Website on Cloudflare Pages (optional)

On Render's free plan the server sleeps after 15 minutes without visitors and takes up to a minute to wake. The website
itself (the landing page and the app's screens) can be served by Cloudflare Pages instead, so it opens at once; only the
data still comes from Render. A small function (`client/functions/api/[[path]].js`) passes every `/api` call on to
Render, so the website and the API keep one address and sign-in cookies work as before.

1. Cloudflare dashboard → Workers & Pages → Create → Pages → connect this GitHub repository.
2. Build settings: root directory `client`, build command `npm ci && npm run build:pages`, output directory
   `dist/academy-web/browser`. Environment variable `NODE_VERSION` = `22`.
3. Settings → Variables and Secrets, for Production:
   - `API_ORIGIN` = the Render address, e.g. `https://ojas-xxxx.onrender.com` (no trailing slash).
   - `PROXY_SHARED_KEY` = a long random secret (as a Secret).
4. In Render → Environment add `Proxy__SharedKey` with the same secret, and set `App__PublicBaseUrl` to the Pages
   address (or your own domain), so emailed links point at the fast website. Without the shared key every visitor looks
   like Cloudflare to the server, and sign-in rate limits would be shared by everyone.
5. Optional: Pages → Custom domains, to serve it on your own domain.

The Render address keeps working too. While the server wakes up, screens show their placeholders and a short
"Taking longer than usual…" note.

Upgrading a database from the earlier single-academy version: existing data is moved into one academy with code
`default`, and its Admin users become Super Admins. Sign in as owner and assign that academy a plan to give it access.

## Known limits

- Session and subscription checks are cached per server for 30 seconds, so a suspension or disabled user can take up to 30 seconds to apply on another server instance.
- Razorpay and SMTP code paths are covered by unit tests for signatures only; they have not been exercised against live accounts.
- Render's free plan sleeps when idle and is not suitable for paying customers. An uptime check calling `/api/health` keeps it awake; that check does not touch the database.
- GST on subscription invoices is not calculated.
