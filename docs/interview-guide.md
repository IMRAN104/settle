# Interview guide

Questions an interviewer is likely to ask about this project, with short answers that match the code. Each answer names the file or test to point at. "Follow-up" lines are the next question to expect. See [architecture.md](architecture.md) for the mechanics, [decisions.md](decisions.md) for the reasoning and [limitations.md](limitations.md) for what is not covered.

## The pitch

**Describe the project in 30 seconds.**
Settle is a group expense book. You record who paid and who shared each expense, in equal parts, shares, exact amounts or percentages. It splits in whole poisha so every expense adds back to its total, keeps each correction as a new revision, and suggests transfers to settle up. It is a .NET 10 Blazor Interactive Server app on SQLite, with the money rules in a separate library that has no dependencies.

**Why this problem?**
Splitting Tk 100 three ways gives Tk 33.33 each and loses a poisha. I wanted a book that never loses it, and that can explain every balance. Those two requirements drove the design: integer money, and append-only history.

## Money and splitting

**Why not `decimal`?**
Integers in minor units make "the split sums to the total" an exact check, and SQLite stores them natively. `decimal` would still need an explicit rule for who gets the leftover poisha. Everything is `long` poisha, converted only in `Money.Parse` and `Money.Format`.

**How do you divide Tk 1000.00 between three people?**
Each person's floor is `total * weight / sum`, here 33333 poisha. That leaves 1 poisha. The person with the largest remainder gets it, and all three remainders are equal, so a tie-break decides. The seed data shows it: Rafi gets the extra poisha on Friday bazar (`Mirpur_bazar_gives_the_last_poisha_to_Rafi`).

- Follow-up: how is the tie broken? By the SHA-256 of the expense id and member id, then by member id. It depends only on those two values, so the result is stable across edits and the order people were entered.
- Follow-up: why a hash and not "first person"? A fixed rule would always favour one person. A random draw would not be reproducible on replay. `Equal_remainders_do_not_always_favour_the_same_person` checks the spread.
- Follow-up: is SHA-256 a security measure? No. It is just a fixed, well-spread ordering that is in the standard library.

**What stops overflow?**
Allocation products use `Int128`. A single expense is capped at `long.MaxValue / 2` so that moving a whole bill to a new payer, which changes one balance by twice the total, still fits. Balance updates use `checked`, and `OverflowException` becomes a friendly message on the form. `Moving_the_largest_bill_to_another_payer_stays_in_range` covers the edge.

**What input does `Money.Parse` accept?**
ASCII digits with an optional dot and one or two decimals, trimmed. It rejects signs, commas, empty fraction (`1.`), a missing integer part (`.5`), more than two decimals, zero, values over the range, and non-ASCII digits such as Bengali numerals. All of these are in `Accounts.cs` theory data.

- Follow-up: why reject Bengali digits? `char.IsAsciiDigit` is used on purpose to keep parsing unambiguous. It is a limitation for a Bangladeshi audience, not a feature.

**What do the split modes mean?**
Equal: everyone one share. Shares: whole-number weights. Exact: amounts that must sum to the total. Percent: values with two decimals, stored as hundredths of a percent, must sum to 100.00. Exact returns the entered amounts; the other modes use largest remainder.

## Ledger and history

**How do corrections work?**
An edit inserts a new row with `Revision + 1` containing the whole expense. On replay, the ledger computes each revision's net effect (payer plus total, sharers minus their share), subtracts the previous revision's effect and posts only non-zero differences as entries. Renaming an expense posts nothing (`Renaming_an_expense_posts_nothing`).

**Why append-only instead of updating the row?**
The goal is that a member can see where a balance came from. If rows were overwritten, the history that explains it would be gone. Balances are never stored, so they cannot drift from the expenses.

- Follow-up: what does that cost? No delete, and every read replays the full history of the group. The first is handled by correcting to a payer-only expense. The second is not handled.

**How do you know balances and the explanation agree?**
`Random_ledgers_and_plans_clear_to_zero` builds 200 random ledgers with all four modes and several corrections, then checks balances sum to zero, each member's balance equals the sum of their entries, and replaying only the final versions gives the same balances.

**What happens to old data when you add a validation rule?**
`Ledger.Replay` is lenient for stored history and strict for the incoming revision. The label length cap and the "equal portions need a value above zero" rule came later, and `Pre_upgrade_book_with_long_label_and_zero_equal_portion_can_be_opened_and_corrected` pins that old books still open.

## Settlement

**How does the planner work?**
It builds a greedy plan, pairing the largest debtor with the largest creditor. If 8 or fewer accounts are open, it runs a depth-first search from there: take the first open account, try each opposite-sign account as the partner, pay the smaller balance, and prune when `transfers so far + max(debtors, creditors)` cannot beat the best plan.

**Is it optimal?**
For 8 or fewer open accounts the search is intended to return the minimum, and `Small_plans_match_an_independent_zero_sum_partition_count` agrees with an independent calculation on 200 seeded random groups. I have not written a proof. Above 8 it is greedy and not guaranteed minimal. The page tells the user which case applies.

- Follow-up: why is the exact problem hard? Minimising transfers is equivalent to splitting the accounts into as many zero-sum groups as possible, which is NP-hard in general.
- Follow-up: where did 8 come from? It is a fixed constant I chose as safe for tiny searches. I have not benchmarked it, so do not read it as a measured threshold.
- Follow-up: can greedy really be worse? Yes. `Search_can_beat_the_largest_pair_first` has balances where greedy uses 4 transfers and the minimum is 3.

**Does the plan change the balances?**
No. The app never records payments. After real transfers happen, the balances shown stay the same.

## Persistence and concurrency

**Two people edit the same expense at once. What happens?**
`BookStore.Append` opens a transaction that takes SQLite's write lock immediately, loads the history, and requires the number of stored revisions of that expense to be `Revision - 1`. The first writer commits. The second waits for the lock, sees the new revision, and gets `EditConflictException` with "Someone changed this expense. Reopen it to see the latest version." `Concurrent_edits_of_one_expense_keep_exactly_one` runs 8 parallel saves and expects exactly one to succeed.

- Follow-up: why the immediate lock? With a deferred transaction the second writer would read first and then fail upgrading its lock. Taking the write lock first makes it wait instead.
- Follow-up: what is the unique index for? `(HouseId, ExpenseId, Revision)` is a backstop. A unique violation is translated to the same conflict error.
- Follow-up: what about a locked database? A busy error is logged and translated to `EditConflictException` with "The book is busy. Try saving again."
- Follow-up: does this work with multiple app instances? Two processes on one file would still be serialised by SQLite, but I have not tested it and do not run more than one.

**Why SQLite?**
One trusted household, zero setup, and the file is easy to back up. It limits the app to a single writer, and I would move to a server database before running several instances.

**How does the app start with an empty database?**
`Initialize` runs in an immediate transaction, calls `EnsureCreated`, and seeds Mirpur Mess only if there are no groups. A test starts several initialisers at once and expects one seed.

**Why no migrations?**
Nothing needed them yet, and `EnsureCreated` was simpler. It means a future model change needs a migration strategy first.

## UI

**Why Blazor Interactive Server?**
One project, no API layer, and the domain types are used directly. The trade-offs are server memory per open tab and the need for a live connection.

**What bugs did Blazor's lifecycle cause?**
The router reuses a page instance when only route values change, so an older read can finish after a newer one. Each page keeps a load generation counter and ignores stale results and faults. Forms also skip the redirect or the error text if the user navigated away during a save. Tests force these orderings with a gated database context (`PageLoadTests`, `UiFlowTests`).

**How are errors shown?**
Domain and store validation throw `ArgumentException` with a user-readable message, which forms display. Conflicts and busy errors use `EditConflictException`. Storage errors show "Could not save right now. Try again." Anything else reaches a route-keyed `ErrorBoundary` that shows a generic panel with a "Try again" button.

**How does the Bengali version work?**
Standard ASP.NET Core localization: two resx files, a cookie read by `UseRequestLocalization`, and a `/culture` endpoint that sets the cookie and redirects to a local URL. A Blazor circuit keeps its starting culture, so switching reloads the page. Domain messages stay English and are translated at the page by using the English text as the key. Amounts and dates are formatted from resource patterns, then ASCII digits are swapped for the culture's native digits. Inputs accept either digit set by converting to ASCII before parsing, so `Money.Parse` did not change.

## Testing

**What do the tests cover, and how big is the suite?**
See the test count in the [README](../README.md#tests-and-coverage). Domain tests include seeded random checks for every split mode, ledger replay and plan application. Store tests use a temporary SQLite file. Page tests render the real Razor components through a small custom renderer.

**What do the tests not prove?**
They do not drive a browser, a real SignalR circuit or the JavaScript, and they do not stress concurrency or load. The planner check is empirical, not a proof.

## Honest critique

**What would you change first?**
- A delete, or at least a clearer "void" action.
- Snapshots or caching if a group's history grew large.
- Member editing, which needs member ids that are not roster positions.
- Authentication, before any use beyond a trusted network.
- A browser-level test of the main flow.

**What are you least sure about?**
The planner's completeness proof, since I rely on the cross-check test, and the value of the exact-search limit, which is not benchmarked.

**What is in the repo that has not been run in your environment?**
The Docker build and Compose file, and the GitHub Actions workflow. See [limitations.md](limitations.md#not-verified-in-this-environment).
