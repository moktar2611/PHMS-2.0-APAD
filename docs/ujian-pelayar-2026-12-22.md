# Live browser test, 2026-12-22

Run against `main` at 785d99a (.NET 11, PostgreSQL 18, English staff pages) on a fresh dev stack with demo data and about
120 simulated vehicles, in Chromium: 87 pages per role (administrator, BPPP officer, operator, visitor), desktop and
390 px phone, then 70 tasks done by clicking and typing.

`scripts/ujian_e2e_penuh.py` passed before any change (536 checks). It opens pages without running their scripts and
submitted few forms, which is why it missed what is below.

| # | Finding | Fix |
|---|---------|-----|
| 1 | Creating or editing any user answered 500: the role list had six rows, the form five boxes | Driver role added to the form; roles paired with boxes safely |
| 2 | Saving a geofence zone answered 500 unless a mode and a day were ticked | Nothing ticked means all, as the page says |
| 3 | Every map except the live map stayed blank when its page was opened by clicking a link | Enhanced navigation off (`App.razor`): it does not run page scripts |
| 4 | When the code-list cache expired, a table asked the API once per row (about 97 calls at once), which used up PostgreSQL's 100 connections and failed unrelated pages | One call at a time fills the cache (`LabelKod.cs`); the API's main pool is 50 unless configured |
| 5 | The staff menu was hidden on phones, with no other way to most pages | Menu button |
| 6 | A page outside the user's role said "page not found" (404) | 403 with an explanation; links to administrator pages show only to administrators |
| 7 | About 25 pages were wider than a phone screen | Tables scroll inside their panel, fields shrink |
| 8 | Enter in System parameters or Permit categories saved the first row and dropped the edit | Enter saves the row being edited |
| 9 | A refused save still showed the previous "saved" message beside the error | Old message hidden on a form post |
| 10 | A new announcement took up to 2 minutes to show | Shown at once (on the server that saved it) |
| 11 | "Back" on the trip timeline did nothing (blocked by the CSP); the logo sent visitors to the staff sign-in; some fields had no label | Fixed |

New in CI: `scripts/pelayar/ujian_pelayar.mjs` (real browser) and form posts in `ujian_e2e_penuh.py`.

Not covered: the street background of the maps (tile server blocked in the sandbox), a real language model (the CI
stand-in answered), the Flutter apps (CI runs their tests), Safari and Firefox, and load beyond 120 vehicles.
