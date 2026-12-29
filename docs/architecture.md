# Architecture

This page describes what the code in `src/` does today. File names are given so each claim can be checked.

## Projects

| Project | Depends on | Contents |
| --- | --- | --- |
| `src/Settle.Domain` | nothing | `Money`, `Allocator`, `Ledger`, `Planner`. Pure functions and one in-memory class. No I/O. |
| `src/Settle.Web` | `Settle.Domain`, EF Core SQLite | Blazor Interactive Server app. `BookStore` and the EF model in `Data/`, Razor pages in `Components/`, English and Bengali strings in `Resources/`, culture handling in `Localization/`. |
| `tests/Settle.Tests` | both projects, xUnit | Domain tests, SQLite integration tests, and page tests that drive the Razor components through a small custom renderer. |

`Directory.Build.props` sets `net10.0`, nullable reference types, implicit usings and `TreatWarningsAsErrors` for every project. The domain project has no package references.

## Components

```mermaid
flowchart TB
    subgraph Web[Settle.Web]
        Pages[Razor pages: Home, Group, Edit, Explain]
        Routes[Routes.razor with ErrorBoundary]
        Store[BookStore]
        Ef[HouseBook DbContext]
        Parse[PortionInput]
    end
    subgraph Domain[Settle.Domain]
        Money
        Allocator
        Ledger
        Planner
    end
    Db[(SQLite file)]
    Pages --> Store
    Pages --> Parse
    Parse --> Money
    Pages --> Planner
    Pages --> Ledger
    Store --> Ef --> Db
    Store --> Ledger
    Ledger --> Allocator
```

| Component | File | Responsibility |
| --- | --- | --- |
| `Money` | `Domain/Money.cs` | Parses text such as `12.5` into minor units (poisha) and formats minor units as `0.00`. Rejects signs, grouping commas, more than two decimals, zero, non-ASCII digits and values that overflow `long`. |
| `Allocator` | `Domain/Allocator.cs` | Splits one total across members for the four `SplitMode` values. Returns allocations that always sum to the total. |
| `Ledger` | `Domain/Ledger.cs` | Replays expense revisions in order, keeps the current version of each expense, member balances and a per-member list of entries. |
| `Planner` | `Domain/Planner.cs` | Turns balances into a list of transfers. Greedy for any size, exact search when 8 or fewer accounts are open. |
| `BookStore` | `Web/Data/BookStore.cs` | The only class that talks to the database. Initialise and seed, list groups, create a group, read a group, append a revision. |
| `HouseBook`, `House`, `BillRow` | `Web/Data/HouseBook.cs` | EF Core model. `BillRow` is one stored revision of one expense. |
| `PortionInput` | `Web/Data/PortionInput.cs` | Converts the text in a portion box to a weight for the chosen mode. |
| `Mirpur` | `Web/Data/Mirpur.cs` | The seeded demo group and its three opening expenses. |
| Pages | `Web/Components/Pages/*.razor` | `Home` (list and create), `Group` (expenses, balances, plan), `Edit` (add and correct), `Explain` (one member's entries). |
| `Routes` | `Web/Components/Routes.razor` | Router, not-found page and a route-keyed `ErrorBoundary`. |
| `Languages` | `Web/Localization/Languages.cs` | The supported cultures (`en`, `bn`), `AddSettleLocalization` and the cookie-only request localization options. |
| `CultureEndpoint` | `Web/Localization/CultureEndpoint.cs` | `GET /culture?culture=bn&returnUrl=...` sets the culture cookie and redirects to a local URL. |
| `Localized`, `Digits` | `Web/Localization/*.cs` | Display helpers for amounts, dates, counts, split modes and validation messages, and the digit conversion both ways. |
| `LanguageSwitcher` | `Web/Components/LanguageSwitcher.razor` | The English / বাংলা buttons in the header. |
| `CategoryCatalog`, `CategoryOptions` | `Web/Data/Category*.cs` | The built-in category keys and their stored `category:<key>` codes, name normalization, and the picker rows: building, searching in every language, highlighting and resolving a typed name to an existing row. |
| `CategoryPicker` | `Web/Components/CategoryPicker.razor`, `wwwroot/picker.js` | The editable combobox on the expense form, with the custom name field. |
| `BalanceFigure`, `LabelledCell` | `Web/Components/*.razor` | A signed balance with its status in words, and a table cell that repeats its column name for the phone layout. |
| Brand components | `Web/Components/Brand/*.razor`, `wwwroot/site.js` | The shared header (mark, project links, language switch, theme toggle), footer and head tags; the theme and phone menu script. |

## Data model

Two tables, created by `EnsureCreated` (there are no migrations).

| Table | Columns | Notes |
| --- | --- | --- |
| `Houses` | `Id`, `Name`, `People` | `People` is a string array stored as a JSON column. A member's id is the 1-based position in that array. |
| `Bills` | `Id`, `HouseId`, `ExpenseId`, `Revision`, `RecordedAt`, `Label`, `Payer`, `Minor`, `Mode`, `Portions` | One row per revision. `Portions` is the JSON of the `Portion[]` input, not the computed allocation. |

`Bills` has a foreign key to `Houses` and a unique index on `(HouseId, ExpenseId, Revision)`. Rows are never updated or deleted by the code. Replay order is `Bills.Id` ascending (insert order).

The stored `Portions` are the user's inputs (weights, percentages in hundredths, or exact minor units). Allocations are recomputed on every replay.

## Read path

1. A page calls `BookStore.Read(groupId)`.
2. The store loads the `House` row and every `Bills` row for that group, ordered by `Id`.
3. `Ledger.Replay(memberIds, history)` applies each revision in order.
4. The page receives a `GroupBook` (house plus ledger). `Group` also calls `Planner.Plan(ledger.Balances)`.

Nothing is cached. Every page load re-reads and replays the whole group history.

## Write path

```mermaid
sequenceDiagram
    participant Page as Edit page
    participant Store as BookStore.Append
    participant Db as SQLite
    Page->>Page: parse text, build Expense with revision n
    Page->>Store: Append(groupId, event)
    Store->>Db: BEGIN IMMEDIATE
    Store->>Db: load house and group history
    Store->>Store: revisions already stored for this expense must equal n - 1
    Store->>Store: Ledger.Replay(history, incoming) as a dry run
    Store->>Db: INSERT Bills row
    Store->>Db: COMMIT
    Store-->>Page: ok, page navigates to the group
```

`BeginTransaction(deferred: false)` makes SQLite take the write lock at the start. A second writer waits for the first to commit, then sees the new revision and fails the count check. The unique index is a second line of defence if the count check were ever bypassed.

The `Edit` page builds the revision number from what it read when it opened: `1` for a new expense, `last revision + 1` for a correction.

## Allocation algorithm

`Allocator.Split(id, total, mode, portions)` in `Allocator.cs`.

1. Validate: `0 < total <= MaxTotal` (half of `long.MaxValue`), at least one portion, a defined mode, no negative weights, no repeated members, and every weight above zero.
2. Weights: `1` for each person in `Equal`, otherwise the portion value.
3. `Exact`: weights must sum to the total and are returned as given. `Percent`: weights must sum to `PercentTotal` (10,000, meaning 100.00 percent).
4. Otherwise, for each person compute `product = total * weight` in `Int128`, `floor = product / sum` and `remainder = product % sum`.
5. Sort by remainder descending, then by the hex SHA-256 of `"{expenseId:N}/{member}"` (ordinal), then by member id.
6. The first `total - sum(floors)` people in that order get one extra minor unit.

Worked example from the seed data: Friday bazar is 100000 minor units shared by three people, so each floor is 33333 with remainder 1 (out of 3). One spare unit remains. The hash order gives it to Rafi (member 2), which `Mirpur_bazar_gives_the_last_poisha_to_Rafi` pins. Because the hash depends only on the expense id and member id, the same expense always gives the extra unit to the same person, in whatever order the portions arrive.

## Ledger replay

`Ledger.Apply` for one `LedgerEvent` (`Ledger.cs`):

1. The revision must equal the previously applied revision for that expense plus one, starting at 1. Otherwise `ArgumentException`.
2. Payer and every portion member must be in the member list and the label must not be blank.
3. Compute the allocation, then the net effect: each sharer gets `-allocation`, and the payer gets `+total` added.
4. For a revision after the first, subtract the net effect of the previous revision (using the previous allocation).
5. For every member whose difference is not zero, add it to the balance with `checked` arithmetic and append an `Entry`. Members whose difference is zero get no entry.

A positive balance means the member is owed money. Balances always sum to zero because every net effect sums to zero.

Two replay modes exist:

| Mode | Used for | Extra rules |
| --- | --- | --- |
| Strict (`new Ledger(...)`, and the incoming event in `Replay`) | New data | Label at most 200 characters, `Equal` portions must have a value above zero. |
| Lenient (`Ledger.Replay` for stored history) | Rows already in the database | Those two rules are skipped, so books written before the rules existed still open. All other checks still apply. |

## Settlement planner

`Planner.Plan(balances)` in `Planner.cs`.

1. Reject balances whose sum is not zero.
2. Keep only accounts with a non-zero balance, ordered by id.
3. Build a greedy plan: repeatedly pay from the largest debtor to the largest creditor for the smaller of the two amounts.
4. If 8 or fewer accounts are open (`Planner.ExactLimit`), run a depth-first search that starts from the greedy plan as the best known answer. At each step it takes the first open account and tries every open account of the opposite sign as its partner, paying the smaller of the two balances. It prunes a branch when `transfers so far + max(open debtors, open creditors)` is not below the best plan.
5. Return the best plan.

Each transfer clears at least one account, and every open account needs at least one transfer, which is why the pruning bound is valid. The result is only an exact minimum for 8 or fewer open accounts. For more, it is the greedy plan. `Planner.IsExact` reports which case applies, and the `Group` page shows "Fewest transfers for this group." or "Largest balances matched first." accordingly.

Evidence for the search: `Small_plans_match_an_independent_zero_sum_partition_count` compares plan length with `n - (largest number of zero-sum groups)` for 200 seeded random groups of 2 to 8 accounts. I have not written a formal proof that the search covers every optimal plan.

## Page behaviour

| Route | Page | States |
| --- | --- | --- |
| `/` | `Home` | Group list, create form. |
| `/groups/{id}` | `Group` | Loading, "Group unavailable", expenses, balances, plan. |
| `/groups/{id}/new`, `/groups/{id}/edit/{expenseId}` | `Edit` | Loading, "Expense unavailable", form. One component serves both routes. |
| `/groups/{id}/balances/{member}` | `Explain` | Loading, "Member unavailable", entries. |
| anything else | `Routes` | "Page missing". |

Guards that exist in the pages:

- Load generation counter. `Group`, `Explain` and `Edit` increment a counter in `OnParametersSetAsync` and drop the result of any read that finishes after a newer one started, or after disposal. A fault from a superseded read is ignored too.
- Save guards. `Edit` and `Home` ignore a second submit while one is in flight, disable the button, and skip the redirect and the error text if the user navigated away or the page was disposed.
- `ErrorBoundary` keyed by route and route values. Navigating to another page or group resets it. "Try again" calls `Recover`.

## Categories

`Edit` loads the group's custom names with `BookStore.Categories` next to the book and passes them, with the label the expense had when opened, to `CategoryPicker`. The picker keeps the committed value apart from the search text: typing only filters, and the expense label changes only when a row is chosen. Leaving the field (Tab or blur) with text still typed takes the row that text names exactly, by any language or as a saved name; text that names no row stays in the field with an error, and `Edit` refuses to save until it is fixed, so a typed category is never silently dropped. Rows are the built-ins in catalog order, then the group's names in the order they were added, then the opened expense's old label if it is neither. "+ Add a new category" opens a name field prefilled from the search. `Add` first resolves the name against existing rows (a built-in by any language, or a saved name) and only calls `BookStore.AddCategory` for a new one, which stores it under the group inside an immediate transaction and returns the stored spelling. While that name field is open, including after a failed add or while the add is in flight, `Edit` also refuses to save and asks the user to add or cancel the name first; the picker reports both cases through `CategoryPicker.SaveBlocker`. Display everywhere goes through `L.Category(label)`, which turns a `category:<key>` code into the current language and leaves any other label as typed.

## Theme and layout

`site.js` runs in `<head>` before `book.css` and sets `data-theme="light"` or `"dark"` on `<html>` from `localStorage` (`ie.theme`) or the OS preference, then wires the header toggle and follows OS changes until the user chooses. `book.css` defines the brand tokens for both themes and switches on `data-theme`. Breakpoints follow `DESIGN-ASTRA.md`: one column below 768px, paired fields from 768px, two-column sections from 1025px. Below 768px the expense, history and settlement tables become one row per entry, and `LabelledCell` supplies the column name that the hidden header no longer shows.

## Localization

All page text comes from `IStringLocalizer<SharedResource>`, injected as `L` in `_Imports.razor`. The strings are in `Resources/SharedResource.resx` (English, the neutral resources) and `Resources/SharedResource.bn.resx`. Page labels use short keys such as `Group.SettleUp`.

Validation messages are thrown in English by `Money`, `Allocator`, `Ledger`, `PortionInput` and `BookStore`. The domain knows nothing about languages. The pages pass the message through `L.Message`, which looks the English text up as a resource key. A message that has no entry is shown as it was thrown.

Culture selection:

1. `UseRequestLocalization` reads only the `.AspNetCore.Culture` cookie. Without it, or with a culture that is not in `Languages.Supported`, the request runs as `en`. `Accept-Language` is ignored.
2. The header switch is a plain GET form to `/culture`, so the interactive router does not intercept it. The endpoint accepts only supported cultures and only local return URLs (one leading `/`, not `//` or `/\`, no control characters), then redirects.
3. The browser reloads the page. The new circuit starts under the new culture, and `<html lang>` follows `CultureInfo.CurrentUICulture`.

Formatting: the amount and date patterns are resources (`Format.Amount` is `0.00` in English and `#,##0.00` in Bengali, which gives lakh grouping; `Format.DateTime` is `yyyy-MM-dd HH:mm` and `d MMMM yyyy, HH:mm`). .NET always formats with ASCII digits, so `Digits.ToNative` swaps in `NumberFormat.NativeDigits` for the current culture. On input, `Digits.ToAscii` turns any Unicode decimal digit into ASCII before `Money.Parse` or the share parser runs, so `১২০.৫০` and `120.50` save the same amount. `Money.Parse` itself still accepts ASCII only. Edit forms prefill amounts in ASCII.

## Concurrency model

- One `BookStore` singleton and a `DbContext` factory. Each operation creates its own context.
- Writes to a group are serialised by SQLite's single write lock through the immediate transaction.
- Reads do not take a lock and do not wait for writers beyond what SQLite does itself.
- Blazor Interactive Server keeps per-user component state on the server. Nothing in the app is shared between users except the database.

## Startup

`Program.cs` registers Razor components with interactive server rendering, `AddDbContextFactory<HouseBook>` using `ConnectionStrings:Settle` (default `Data Source=settle.db`), `BookStore` as a singleton and localization with `Resources` as the resource path. Before static files and routing it adds request localization, and it maps the `/culture` endpoint. It calls `BookStore.Initialize()` before serving. `Initialize` runs in an immediate transaction, calls `EnsureCreated`, adds the `Categories` table and index to an older database if they are missing, and seeds Mirpur Mess only when the `Houses` table is empty.
