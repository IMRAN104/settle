# Settle

A group expense book that accounts for every poisha and shows how to settle the balance.

**Live demo:** [wake page](https://fcho4mcew4r6qzguudpxykah3e0orhjn.lambda-url.ap-southeast-2.on.aws/) then https://settle.demos.imranemon.xyz

The demo server sleeps when idle to save cost, so press the wake button first and give it a minute.

[![CI](https://github.com/IMRAN104/settle/actions/workflows/ci.yml/badge.svg)](https://github.com/IMRAN104/settle/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10-334e43)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![MIT license](https://img.shields.io/badge/license-MIT-78735e)](LICENSE)

In Bangladesh, people in shared bachelor mess houses often keep the rent, bazar and bills in a notebook or a WhatsApp thread. At the end of the month someone adds it all up, and there is usually an argument over a few taka. Even a bill for Tk 100 gives you a problem. Write down Tk 33.33 against each of three names and the book accounts for Tk 99.99.

I built Settle so I could answer two questions at the end of the month. Where did my number come from? Who do I need to pay? Each expense accounts for its full amount, each correction leaves the old entry in place, and a household with eight or fewer people owing or owed money gets the fewest transfers needed to settle up.

![Mirpur Mess group book showing expenses, member balances, and settlement plan](docs/mirpur-book.png)

## Run locally

Install the .NET 10 SDK. From the directory containing `Settle.sln`, run these commands.

```sh
dotnet restore
dotnet build --no-restore
dotnet test --no-build
dotnet run --project src/Settle.Web --no-build
```

Open [Settle on localhost](http://localhost:5080). On the first run, the app creates `settle.db` in its working directory (`src/Settle.Web/settle.db` with the `dotnet run` command above) and, when the database has no groups, fills it with **Mirpur Mess**: four members and three opening expenses. Later runs open the same book without seeding again. To keep the database elsewhere, set `ConnectionStrings__Settle` to a SQLite connection string such as `Data Source=/data/settle.db`.

For Docker, run `docker compose up --build` and open the same address. The Compose file runs one web container and keeps SQLite in the `ledger` volume.

## Follow the Mirpur book

Open **Mirpur Mess**, find **Friday bazar** and expand its split. Imran paid Tk 1000.00 for Rafi, Nabil and Hasan. The initial division gives each person Tk 333.33. The expense's tie-break gives the last poisha to Rafi.

| Expense | Paid by | People sharing | What each owes |
| --- | --- | --- | --- |
| Friday bazar | Imran | Rafi, Nabil, Hasan | Tk 333.34, 333.33, 333.33 |
| Electricity | Rafi | All four | Tk 150.00 each |
| Cooking gas | Nabil | All four | Tk 50.00 each |

Count one IOU each time someone owes another person part of a bill. Each expense above has three such shares, giving nine IOUs. After netting them, Imran is owed Tk 800.00 and Rafi Tk 66.66. Nabil owes Tk 333.33 and Hasan Tk 533.33. The plan clears all four accounts.

| From | To | Taka |
| --- | --- | ---: |
| Hasan | Imran | 533.33 |
| Nabil | Imran | 266.67 |
| Nabil | Rafi | 66.66 |

Click **Rafi** in the balances table to see the entries behind Tk 66.66: a bazar debit of 333.34, a net electricity credit of 450.00 (Rafi paid 600.00 and owes 150.00) and a gas debit of 50.00. To try an edit, open **Friday bazar**, change its amount to Tk 1003.00 and save the correction. Return to Rafi's balance to see the original charge and the new adjustment. The three Mirpur demo tests in `tests/Settle.Tests/Accounts.cs` use the same seed records as the app.

## How it works

```mermaid
flowchart LR
    Form[Expense or correction] --> Event[(SQLite ledger)]
    Event --> Split[Allocate each revision]
    Split --> Delta[Post the change per member]
    Delta --> Balance[Member balances]
    Delta --> History[Balance history]
    Balance --> Plan[Settlement plan]
```

1. Record a payer, an amount and the people sharing it. Choose equal parts, whole-number shares, exact taka amounts or percentages. The payer can cover a bill without taking a share.
2. The allocator divides integer minor units by the total weight, rounds each share down and awards spare units in order of largest remainder. A hash of the expense ID and member ID breaks equal remainders consistently across edits and input orderings. Percentages use hundredths of a percent. Exact amounts must already sum to the bill. Everyone sharing a new bill needs a portion above zero; leave a person out instead of giving them nothing. Older stored equal splits that carry a zero value still open, so books written before that rule keep working.
3. The ledger credits the payer and debits the people sharing the bill. An edit appends a full revision. On replay, only the change from the previous revision affects each balance, and members whose amount did not change get no entry. Saving takes the SQLite write lock before checking the expected revision, so when two people edit the same entry the second one is told to reload instead of silently replacing the first.
4. The planner matches the largest debtor with the largest creditor to get a working plan. When eight or fewer people have an open balance, it also searches other matches and keeps the shortest plan. The true minimum is NP-hard in general. Larger groups get a greedy plan that clears every balance and can take extra transfers.

## English and Bangla

The header has an **English | বাংলা** switch. The Bangla screens use the words a mess manager would write in the khata (খরচ, কে দিয়েছে, ভাগ, পাওনা-দেনা, হিসাব মেটানো), with Bengali digits and lakh grouping for amounts (১,০০০.০০) and dates such as ৫ জানুয়ারী ২০২৬, ১৩:০০. The amount and share boxes accept both ১২০ and 120. Names and labels you type, including the Mirpur demo data, are shown exactly as entered. The choice is kept in a cookie, and English is the default.

To add a language, copy `src/Settle.Web/Resources/SharedResource.bn.resx` to `SharedResource.<culture>.resx`, translate the values and add the culture name to `Languages.Supported` in `src/Settle.Web/Localization/Languages.cs`. The switch, cookie and digit handling pick it up from there. `LocalizationTests` fails if a key is missing from either side.

## Categories, themes and phones

The expense form picks its category from a searchable list instead of a free text box, so the same bill is not filed as "Bazar", "bazaar" and "bajar". The list holds the common mess costs: bazar, rice, gas, electricity, water, internet, house rent, maid (bua), transport, repairs and miscellaneous. Typing filters the list by both the English and the Bangla name, so "gas" and "গ্যাস" find the same row in either language. Built-ins are saved as a stable code (`category:gas`) and shown in the page language, so switching to Bangla relabels old entries too. **+ Add a new category** adds a name of your own. It is saved for that group and offered again next time; typing an existing name reuses it. Labels typed before the list existed, such as Friday bazar, are shown as typed and stay selectable when you correct that expense.

The header carries the Imran Emon mark, links to the other projects, the language switch and a light/dark toggle. The theme follows the operating system until you press the toggle; the choice is kept in `localStorage` and applied by a small script in `<head>` before the stylesheet, so the page never flashes the wrong theme. The layout is built for phones at about 390px up to wide desktops: forms stack, the header wraps, controls are at least 44px tall, and the expense and history tables turn into labelled rows on narrow screens instead of scrolling sideways.

## Design choices and limits

Money lives in signed 64-bit minor units. A single expense is capped at half the 64-bit range, so a correction that moves a whole bill to another payer still fits. Allocation uses wider integer products so multiplying a large amount by a weight cannot overflow before division. Seeded randomized tests cover all split modes, replay corrections across the ledger and apply the proposed transfers. Integration tests run the store against a temporary SQLite file, including concurrent edits of one expense. A separate zero-sum partition calculation checks the exact planner on small random groups.

The domain project has no database or web dependencies. The Blazor Interactive Server app replays one group's SQLite events when it opens or saves to the book. That keeps the audit path short, at the cost of reading more rows as the history grows. The settlement plan is only a suggestion; Settle does not move money or record bank payments.

I left out auth, multiple currencies and FX, receipt OCR, notifications and a mobile app. This version assumes a trusted household, one currency and a shared book in the browser. There is no way to delete an expense yet. To cancel one, correct it to a bill the payer covers alone.

## Documentation

Architecture, design decisions, limitations, and an interview guide live in [docs/](docs/README.md).

## License

Settle is available under the [MIT license](LICENSE).
