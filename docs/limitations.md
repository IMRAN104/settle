# Limitations

This page lists what Settle does not do, where it will stop scaling, and what I have not verified. It is meant to be read before deciding whether the project fits a use case.

## What it is

A small group expense book for a trusted household. It records who paid for what, splits each expense in whole poisha, keeps every correction as a new revision, and suggests transfers that bring all balances to zero.

## What it is not

- Not a payments app. The settlement plan is a suggestion. Nothing moves money and nothing records that a transfer happened. After people pay each other, the balances shown do not change.
- Not multi-currency. There is one unit, shown as Tk in English and টাকা in Bengali, with two decimal places. There is no FX and no currency field.
- Not multi-user in the sense of accounts. There is no login, no per-user permissions and no record of who made an edit.
- Not a public service. See the security section below.

## Missing features

- No delete. A mistaken expense can only be corrected. Correcting it to one the payer covers alone nets every balance back to zero, but the expense still appears in the list and in the history.
- Groups cannot be renamed or deleted.
- The roster is fixed when the group is created. Members cannot be added, renamed, removed or reordered. Ids are positions in the roster, so changing the stored array by hand would re-point existing expenses at other people.
- Member names cannot contain a comma, because the roster is typed as a comma-separated list. Duplicates are compared case-insensitively and rejected.
- An expense has no date field. The only time recorded is the server's UTC clock at save. The balance history shows it in UTC on a 24-hour clock in English, and in Dhaka time (UTC+6) on a 12-hour clock with the part of the day (সকাল, দুপুর, রাত and so on) in Bengali.
- No search, filtering, paging, export or import. The group page lists every expense.
- No receipts, notifications or mobile app.

## Fixed limits in code

| Limit | Value | Where |
| --- | --- | --- |
| Largest single expense | half of the 64-bit signed range in minor units | `Allocator.MaxTotal` |
| Expense label | 200 characters | `Ledger.MaxLabelLength` |
| Group name | 200 characters | `BookStore.MaxGroupNameLength` |
| Member name | 100 characters | `BookStore.MaxMemberNameLength` |
| Members per group | 100 | `BookStore.MaxMembers` |
| Members per group, minimum | 2 | `BookStore.Create` |
| Exact settlement search | 8 or fewer open accounts | `Planner.ExactLimit` |
| Percent total | 100.00 as 10,000 hundredths | `Allocator.PercentTotal` |

Cumulative balances are checked for overflow. If a new revision would push any balance outside the `long` range, the save fails with an out-of-range message and nothing is stored.

## Scaling

- Every read replays the whole group history. Cost grows with the number of stored revisions in that group. For a household this is small. I have not measured where it becomes noticeable, and there is no snapshot or cache to fall back on.
- SQLite allows one writer at a time. Concurrent saves queue on the write lock. If the wait runs out, the user sees "The book is busy. Try saving again."
- One process should own the database file. The app is not designed to run as several replicas against one file, and the Compose file starts a single container.
- Blazor Interactive Server holds one circuit per open browser tab, with state in server memory. I have not load tested it.
- The settlement plan is only minimal for 8 or fewer open accounts. Above that, it is the greedy plan and can use more transfers than necessary. The problem is NP-hard in general, so a fast exact answer for large groups is not expected.
- The group page recalculates the plan on every load, with no caching.

## Data and schema

- The database is created with `EnsureCreated`. There are no migrations. The `Categories` table is added to older files by an explicit `CREATE TABLE IF NOT EXISTS` at startup; any other model change would need its own step.
- Custom categories cannot be renamed or removed, and built-ins cannot be hidden per group. A group can save at most 50 custom names (`BookStore.MaxCustomCategories`); after that the picker shows a localized error and only existing names can be picked. With no sign-in, any visitor to a group URL can use up that allowance.
- Bills are never updated or deleted by the app. There is no backup feature. Backing up means copying the SQLite file (or the Docker volume) while the app is idle.
- If a stored row cannot be read (for example `Portions` is JSON `null`), the read throws `InvalidDataException`, and the page shows the generic error panel instead of a partial book.

## Security scope

The threat model is a household on a trusted network.

- No authentication or authorisation. Anyone who can reach the port can read and change every group.
- Docker Compose publishes the port on `127.0.0.1` only. Running the app any other way, or changing that mapping, is the operator's decision and carries that exposure.
- No HTTPS or HSTS configuration in the code. Put a reverse proxy in front for anything beyond localhost.
- No rate limiting, no request size policy beyond framework defaults, and no audit log.
- Anti-forgery middleware is enabled because the Blazor template needs it. Razor encodes text it renders by default, and user text is only displayed through Razor expressions. I have not run a security scan or a penetration test.
- All validation is server side (`Money`, `Allocator`, `Ledger`, `BookStore`), so a user cannot save an inconsistent expense by editing the page. The `maxlength` attributes in the forms are a convenience.
- The SQLite file is not encrypted.

## Testing gaps

- The page tests drive Razor components through a custom renderer with no-op JavaScript interop. No test runs a browser, a real SignalR circuit, CSS or the Blazor client script. I checked the language switch, a Bengali circuit and Bengali-digit entry once by hand in headless Chromium; that check is not part of the test suite. The picker's keyboard handling is tested through its C# event handlers, and `site.js` and the picker's inline key handler (read from the rendered form while `picker.js` fails to import) run under Node against a fake DOM (`ThemeScriptTests` and `PickerScriptTests`, which need `node` on `PATH`). `StylesheetTests` read a few rules from `book.css` as text. The rendered layout, contrast in both themes and `picker.js` (selection, scrolling, placement) were not checked by an automated test.
- Concurrency is tested with 8 parallel appends against a temporary SQLite file, and a forced busy condition. It is not a stress test and does not cover multiple processes.
- The planner search is cross-checked against an independent calculation for 200 seeded random groups of 2 to 8 accounts with small balances. There is no formal proof, and larger balances or sizes are not cross-checked.
- Random tests use fixed seeds, so they are repeatable but also explore only the same cases each run.

## Languages

- English and Bengali only. Bengali amounts use lakh grouping and Bengali digits; English amounts keep the earlier `0.00` form without grouping.
- English times on the balance history stay UTC, labelled as such; Bengali times are Asia/Dhaka. The zone is fixed per language, not per visitor. If the server has no tz database, Dhaka falls back to a fixed UTC+6 offset, which matches Bangladesh's current rules (no daylight saving).
- Month names come from the ICU data shipped with .NET (জানুয়ারী). Containers built with invariant globalization would lose them; the current Dockerfile does not set that mode.
- Translated validation messages are matched by their exact English text. A reworded message falls back to English until the Bengali resource is updated.
- Bengali text is checked by tests for coverage and script, and by me for wording. It has not been reviewed by a group of real mess users.

## Not verified in this environment

These are things I could not run when preparing the documentation:

- The Docker image build and `docker compose up`. There was no Docker daemon available here, so the Dockerfile and Compose file were read but not executed.
- The GitHub Actions workflow. The repository has no usable remote in this environment, so `.github/workflows/ci.yml` was not run. Its steps (restore, format check, build, test) were run by hand instead. The CI badge in the README points at a GitHub repository I could not check.
- Anything on Windows or macOS. Everything I ran was on Linux.
