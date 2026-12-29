# Design decisions

Each entry says what was chosen, why, what was not chosen, and what it costs. Where a reason is my judgement rather than something measured, the text says so. The repository has no benchmarks, so no performance numbers appear here.

## 1. Money as signed 64-bit minor units

Chosen: every amount is a `long` count of poisha (hundredths of a taka). Text is parsed and formatted at the edges only (`Money.Parse`, `Money.Format`).

Why: splitting a bill is the core feature and the output must add back to the input exactly. Integers make "every poisha has a home" a property that can be checked with `==`. SQLite stores them as `INTEGER` with no conversion.

Rejected: `decimal` (still needs an explicit rounding rule for thirds, and SQLite has no decimal type so the stored form is a provider choice); `double` (cannot represent 0.10 exactly).

Cost: the range is bounded. One expense is capped at `long.MaxValue / 2` so that a correction moving a whole bill to a new payer (a change of twice the total in one balance) still fits. Cumulative balances use `checked` arithmetic and throw `OverflowException` past the range, which the Edit page reports as an out-of-range message. The cap is far beyond any household amount, so it is a safety limit, not a feature.

## 2. Largest remainder, with a hashed tie-break

Chosen: floor each share using `Int128` products, then give spare units to the largest remainders. Ties are broken by SHA-256 of `"{expenseId}/{member}"`, then member id.

Why: largest remainder is the standard fair way to apportion integers. The tie-break has to be deterministic, because the ledger recomputes allocations on every replay and a correction must not move pennies between people for no reason. It should also not favour one person every time.

Rejected: always the first listed member (systematic bias towards one person); always the payer (a bias towards one role instead of one person); a random draw at save time (would have to be stored, and a recompute would disagree); a random draw at replay time (not reproducible).

Cost: the winner of a tied poisha is not something a user can predict by reading the screen. SHA-256 is used for its uniform spread and being in the standard library, not for security. `Equal_remainders_do_not_always_favour_the_same_person` checks that two people do not always get the same outcome across 40 expense ids.

## 3. Append-only revisions that post differences

Chosen: an edit inserts a new full copy of the expense with `Revision + 1`. On replay, the ledger subtracts the previous revision's effect and adds the new one, and records an entry only for members whose balance changed.

Why: the product question is "where did my number come from". With this design the balance history for one member is literally the list of entries, and an old charge is never rewritten. A pure rename posts nothing, because no balance changed.

Rejected: updating the row in place (loses history, the balance explanation disappears); storing only deltas (harder to show the current version of an expense and to validate a correction); soft delete flags (adds state that every query must remember).

Cost: there is no delete. The README documents the workaround of correcting an expense to one the payer covers alone, which nets to zero. The history grows without bound and all of it is re-read on every page load (see decision 4).

## 4. Rebuild state by replaying the whole group history

Chosen: `BookStore.Read` loads every `Bills` row for a group and `Ledger.Replay` recomputes allocations, balances and entries. There are no stored balances or snapshots.

Why: one source of truth. Balances cannot drift from the expenses because they are never stored. The code path that explains a number is the same one that computes it. For a household-sized group this is simple and I have not found it to be a problem, though I have not measured it.

Rejected: storing running balances per member (two sources of truth, repair needed when they disagree); snapshots (more code and more states to test for little benefit at this size).

Cost: reading cost grows linearly with the number of stored revisions in a group. A group with a very long history would need snapshots or caching. See [limitations.md](limitations.md).

## 5. Optimistic concurrency by revision number, enforced inside an immediate transaction

Chosen: the writer sends the revision it intends to create. `BookStore.Append` begins a transaction with `deferred: false` (SQLite `BEGIN IMMEDIATE`), reads the history, requires the number of stored revisions for that expense to equal `Revision - 1`, dry-runs the ledger replay, inserts and commits. A unique index on `(HouseId, ExpenseId, Revision)` backs it up.

Why: two people correcting the same expense should not silently overwrite each other. Taking the write lock before reading means the second writer waits and then sees the first writer's row. With a deferred transaction, the second writer would read, then fail when upgrading to a write lock.

Rejected: last write wins (silent loss); a version column plus a conditional `UPDATE` (there are no updates in an append-only table); in-process locks (would not cover two processes on one file, and hide the real mechanism).

Cost: the loser sees "Someone changed this expense. Reopen it to see the latest version." and stays on the form. A retry from that form will conflict again, because it still carries the old revision number. They have to reopen the expense and re-enter their change. A busy database also surfaces as an `EditConflictException` with "The book is busy. Try saving again." SQLite allows one writer at a time, so write throughput is bounded by that (see limitations).

## 6. Exact settlement search for small groups, greedy otherwise

Chosen: always compute a greedy plan. If 8 or fewer accounts are open, search for a shorter plan with branch and bound, starting from the greedy plan.

Why: minimum-transfer settlement is NP-hard in general, but a household has few open accounts. Greedy alone is simple but not minimal (`Search_can_beat_the_largest_pair_first` has a case where greedy needs 4 transfers and the minimum is 3). The limit of 8 is a fixed constant in `Planner.ExactLimit`. I did not benchmark it; the number is a conservative choice, not a measured threshold.

Rejected: greedy only (not minimal on small groups); a general solver or ILP (a heavy dependency for a tiny problem); a subset dynamic programme over all accounts (a test uses one to cross-check plan lengths on groups of up to 8 accounts; its table has 2 to the power of n entries, so it was not a good fit for arbitrary group sizes).

Cost: above 8 open accounts the plan is a valid zero-clearing plan but may use more transfers than needed. The UI says so ("Largest balances matched first."). The plan is a suggestion; the app never records a payment.

## 7. Pure domain library

Chosen: `Settle.Domain` has no package references and does no I/O. `Ledger` takes its events as an `IEnumerable`.

Why: the money rules are the part that must be right, and they can be tested with plain in-memory objects. The seeded random tests run hundreds of ledgers quickly without a database.

Cost: the domain does not know about persistence concerns such as the unique index, so `BookStore` repeats the revision check before insert.

## 8. Strict for new input, lenient for stored history

Chosen: `Ledger.Replay` applies two rules only to the incoming revision (label at most 200 characters; `Equal` portions with a value above zero) and skips them for stored rows. The public constructor is strict.

Why: those rules were added after the first version. A rule introduced later should not make an existing book fail to open. The test `Pre_upgrade_book_with_long_label_and_zero_equal_portion_can_be_opened_and_corrected` writes such rows and checks the book still opens and can be corrected.

Cost: two code paths in `Allocator` and `Ledger` for one concept, and stored data can contain values that new input could not.

## 9. Member identity by roster position

Chosen: member ids are `1..N` positions in the `People` array. The roster is fixed at group creation.

Why: it keeps the ledger keyed by a small int, and expenses reference members without a members table.

Rejected: a `Members` table with its own ids.

Cost: no renaming, adding or removing members after creation, and no way to reorder. Changing the array would silently re-point existing expenses at different people. Names are split on commas, so a name cannot contain one, and duplicates are compared case-insensitively.

## 10. Blazor Interactive Server, one project, little JavaScript

Chosen: Razor components rendered over a SignalR circuit. Pages call `BookStore` directly.

Why: for a small app owned by one person it avoids a separate API, a DTO layer and a client build. Domain types are used directly in the pages.

Rejected: Web API plus a JavaScript SPA; MVC with full page posts.

Cost: each open page holds a circuit and server memory. The page needs a live connection. The app depends on the framework's Blazor script from `_framework/blazor.web.js`. The UI is not usable without JavaScript.

Two small scripts were added later, both without a build step or package: `wwwroot/site.js` for the theme, the phone project menu and the skip link, which it makes focus `<main>` in place because `<base href="/">` would otherwise send `#main` to `/#main` and leave the current page (the header is static markup, so it cannot use Blazor events before the circuit starts), and `wwwroot/picker.js`, a module the category picker imports for text selection, scrolling the active option into view and choosing whether the list opens above or below. If `picker.js` fails, the picker still works; only those layout touches are lost. Cancelling the default action of the picker's keys (so Enter on the open list chooses a row instead of submitting the form) is an inline `onkeydown` attribute on the picker's markup rather than part of `picker.js`, so it holds even when the module does not load.

## 11. SQLite file with `EnsureCreated`

Chosen: one SQLite file, created on startup if absent. Path from `ConnectionStrings__Settle`, default `Data Source=settle.db`. Docker keeps it in a named volume.

Why: zero setup for a household tool. The file is easy to copy as a backup.

Rejected: a server database (more to operate, not needed for one trusted household); EF migrations (more machinery than a two-table model seemed to need).

Cost: `EnsureCreated` does not alter an existing database. Only one app instance should write to the file. When custom categories added a `Categories` table, `Initialize` also runs `CREATE TABLE IF NOT EXISTS` and `CREATE UNIQUE INDEX IF NOT EXISTS` for it, so an older `settle.db` gains the table on the next start and keeps its bills. Any further schema change would need the same kind of step or real migrations.

## 12. Guarding Blazor pages against stale async work

Chosen: a load generation counter on `Group`, `Explain` and `Edit`; disposal flags; in-flight save flags; `ErrorBoundary` keyed by route.

Why: the Router reuses a component instance when only the route parameters change, so an older read can finish after a newer one. Without a guard, the screen could show group A's data under group B's URL, or navigate away after the user already left. The commits that added the generation guard and the route-keyed boundary also added tests that force the bad ordering (`PageLoadTests`, `RoutesTests`).

Cost: extra state in every page and more code than the happy path needs.

## 13. A small custom test renderer instead of a browser or bUnit

Chosen: `tests/Settle.Tests/TestHarness.cs` provides a `Renderer` subclass, a test `NavigationManager`, no-op JS interop, and helpers to find inputs and buttons and fire events. Tests use a real temporary SQLite file.

Why: it keeps the test project to xUnit, the test SDK and coverlet, and lets tests hold a database read open with a gate to force race orderings.

Cost: these tests do not run a browser, a real SignalR circuit or the JavaScript. Rendering behaviour that only appears there is untested. See [limitations.md](limitations.md).

## 14. Framework localization with resx, a cookie and English message keys

Chosen: `AddLocalization` with `SharedResource.resx` and `SharedResource.bn.resx`, request localization that reads only the culture cookie, and a GET `/culture` endpoint that sets it. Validation messages stay in English in the domain and are translated at the page by using the English text as the resource key.

Why: it is the standard ASP.NET Core mechanism and needs no package. A new language is one resx file and one entry in `Languages.Supported`. Keeping the domain in English means `Settle.Domain` has no web or resource dependency, and an untranslated message still reaches the user in English. The cookie makes English the default for everyone and the choice explicit. A Blazor circuit keeps the culture it started with, so the switch has to reload the page, and a form submit does that without JavaScript.

Rejected: error codes on the domain exceptions (more change to the domain for the same result); `Accept-Language` detection (a Bangladeshi visitor with an English browser would get a surprise, and the reverse); translating the seeded Mirpur data (it is user data and should look the same in both languages).

Cost: if someone rewords a domain message, its Bengali text stops matching and the message shows in English. `LocalizationTests` catches this for the messages it triggers. Messages that embed limits such as 200 characters repeat the number in the Bengali text.

For Bengali I wrote the words people use in a mess (খরচ, কে দিয়েছে, ভাগ, পাওনা-দেনা, মেম্বার, হিসাব মেটানো) instead of formal ones such as ব্যয় or পরিশোধ. A test keeps a few formal words out of the Bengali resources.

## 15. Categories stored as stable codes, custom names per group

Chosen: built-in categories are stored in the expense label as `category:<key>` (for example `category:gas`) and shown through `Category.<key>` resources. A custom category is stored as the name the user typed, and the group's custom names live in a `Categories` table keyed by group with a unique `(HouseId, Name)` index. Any other label is shown as it is.

Why: the code keeps an expense filed under the same category whichever language was on screen when it was recorded, and the name changes with the page. Keeping the code in the existing `Label` column means no change to `BillRow`, the ledger or the domain, and old free-text labels need no conversion. Custom names belong to a group because one mess's "Murgi" or "Cable bill" is noise in another's list. Names are compared after trimming and Unicode composition (NFC), case-insensitively, so a name typed twice on different keyboards is reused rather than duplicated. A custom name cannot start with `category:`.

Rejected: global custom names (one household's words leak into every group); a separate category column with a foreign key (a schema change to the bills table and a migration for every old row); free text with suggestions (the brief asked to stop typing mistakes).

Cost: built-ins cannot be renamed per group, and a custom name cannot be renamed or removed from the list yet. Because of that, and because there is no sign-in, each group is capped at 50 custom names so typos and junk cannot grow the list or the database without bound. Renaming a resource string changes how every past expense with that code is shown, which is the intent.

## 16. Theme in localStorage, set before first paint

Chosen: the OS preference (`prefers-color-scheme`) by default, a header toggle that writes `ie.theme` to `localStorage`, and `site.js` loaded synchronously in `<head>` before `book.css`, which sets `data-theme` on `<html>`. Colors come from the brand tokens in `book.css` for both themes.

Why: the same key and script are shared by the other projects in the brand, so the choice carries across them on one origin. Setting the attribute before the stylesheet loads avoids a flash of the wrong theme without a server round trip. A cookie would let the server render the attribute, but the server does not otherwise need the theme.

Cost: the theme is per browser, not per user. With JavaScript off the page stays in the light theme, though the app needs JavaScript for Blazor anyway.
