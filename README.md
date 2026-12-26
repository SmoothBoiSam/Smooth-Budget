# Smooth Life

A phone-first app made of small connected apps on one account: **Budget**, **Pets**, **Days**, **Quests** and **Flights**. They share one timeline (everything with a date) and one task list (everything waiting on you), so a trip on your schedule moves your pets' care, shows on your calendar and lines up your pay.

It started as Smooth Budget, a budgeting app whose home screen answers one question: **how much do I have left to spend this month?** Budget is still that, built around a monthly flight schedule and paychecks, bank sync through Plaid, and an automatic budget that follows your pay. Version 1.0 (the [`v1.0` tag](../../releases/tag/v1.0)) is Smooth Budget as it first shipped; everything since is built here on `main`, a piece at a time.

The full spec (`SPEC.md`) stays out of the repo because its appendices contain real pay figures. [DECISIONS.md](DECISIONS.md) records every choice made where the spec is silent, numbered; code comments cite those numbers ("DECISIONS.md 308").

## Home

The app opens on **Home**:
- **Quests:** a widget as wide as the screen (its icon is mountains with a flag; a task's is a clipboard with a check) with the top 3 tasks that need you, from every app, with counts: transactions to review, pay period tasks, a schedule or pay stub to upload, a bank to reconnect, someone's money that's late or short, a month with no income figure, someone asking to share with you, pet care that's due (missed care moves to your next day home), your crew to review after a trip, and your own tasks. Its title row shows straight away and opens Quests while the rest loads. Under **Needs Attention** it previews what's yours, due this week or with no day first, then later ones while there's room, and "N more" for what doesn't fit; snoozed ones wait in Quests. It says "All caught up" only when nothing's waiting. Done things drop off. Under them, **In Progress**: up to 3 quests going, each with its bar.
- **Apps:** a widget per app, two to a row and all the same size, each showing the one thing that app is about; tap it to open the app. Budget's shows Left to Spend in a small ring, Pets' shows the care that's next, Days' shows what's next today or tomorrow, and Flights' shows your next trip (or today's flying) with when to leave. Each has a count of its tasks.
- Inside an app, a round tasks button at the top right of its home page shows how many of that app's tasks are waiting; it opens them in a sheet, each a tap from where it's done.
- A gear at the top opens **Settings** for the whole app.

You pick the order of the app widgets, and hide the ones you don't use, in Settings → Home Screen. Quests always shows first.

There are no tab bars. Each app's home page ends in a row for each of its parts, and every page has a red pill at the top to go back up a level. When a page was opened from somewhere else (a task on Home, say), its pill goes back there instead, named for it. While something loads, three dots hold its place at the size it was last time, so nothing above or below it jumps.

## Budget

The Budget app's home page:
- **Left to Spend** for the budget month, with a ring and a cat that shows at a glance how much is left: five emeralds and sparkles when you're on track, three when it's getting low, wide eyes and the last emerald when it's running low, and tears once you're over. **Safe to Spend** (its title in gold, "until payday" in the ring) when checking might not keep up before the next payday. When money lands sooner, the ring says what it's waiting for ("until your paycheck lands", "until Jordan sends $800.00"). On payday and the day after, until the bank shows the paycheck, its low estimate counts as on its way, so the number doesn't drop below zero while the deposit is still coming through. Below zero, the ring fills red and shows how far over you are. Under the ring, a one-line **Next payday** bubble gives the day and about what it brings home after taxes ("Next Payday Jan 7 · $1,673.62"), on Budget and on Home's widget. At the bottom of its card: **Instant Update** (a lightning bolt), which asks Plaid to check every bank now, with how many of this month's updates are left beside it, and when it last synced. New transactions to review show in the task bubble at the top as soon as it's done.
- Anything that needs you (a bank to reconnect, someone's late payment, purchases to confirm or file) is in Tasks, behind the button at the top. The only card under Left to Spend is a warning when the plan goes beyond the month's money.
- Pull to refresh.
- Rows for **Breakdown**, **Accounts**, **Income** and **Transactions**, titles only:
  - **Breakdown:**
    - The **month overview** at the top, in numbers: income in vs expected, bills, spending, debt and savings.
    - Spending categories, bills (one bill per line, always: bills never share a category, and a line's older prices are part of its one bill; a bill line shows its due date, and tapping it on its page opens the bill; any charge filed to the line pays its bill, and one still pending at the bank says "Pending"), debt payments and savings, each with spent vs limit and a "Maxed" state. Card spending left on the card (Payback off) shows as a grey part of its category's bar and doesn't count; when it passes the limit, or the line has none, the bar stretches to fit both, so the grey part still shows. A category's **history** chart greys the part of each month that was one-time expenses. A spending category's page shows its card spending ("$X on Credit Cards"), the median the budget plans from, and how much the automatic budget squeezed it this month. $0 left is grey; green is money you still have.
    - The **automatic budget** proposes limits from your history and your expected pay. It squeezes the least important spending first when a month brings in less. Limits you set yourself stay. A bill line plans the bills in it at their current price; otherwise it plans the median of its last 6 months, the latest 3 counting double, and only from the month it started, so a new bill isn't planned at $0.
    - Every card, loan and savings account has a **monthly amount** (set in Accounts → Monthly Contributions): one you type, which is always planned, or **Auto**. For a card or loan you type only the extra: its minimum or payment is fixed and comes first. An account with an amount set gets exactly that; the money left over goes to the ones on Auto. Auto works from your expected pay and your budget, with no dates to pick: a card gets its minimum and a loan its payment, plus its share of the money left over; a savings account gets its share. Each says why ("The $115 minimum, plus $152 of the money left over"). A plan beyond the month's money shows on Home and is never cut on its own. When the month brings in less, extra card payments give way before any spending is squeezed. Paying off card charges from just before the month (they were last month's spending) doesn't count as this month's card payment, and the card lines never drop below each card's minimum still to pay.
    - Budget Settings (the gear): **+ Add a Spending Category**; archived and unused categories; and **Refresh categories from bank**. The demo leaves that last one out.
  - **Income:** the income chart, then:
    - **Current Pay Period:** the current pay period quest's card.
    - **Upcoming Paydays:** every payday your imported schedules cover (at least the next 3) and the other income you expect, by date, with what should land after taxes ("rough guess" when the forecast isn't sure). Tap a paycheck for how it's figured (pay lines, gross, taxes, deductions, take-home); tap expected income to remove it. **+ Add Expected Other Income** at the bottom: what you expect to take home, the day, and a name. Until it lands, the budget month it's due in counts it; a deposit around that day for about that much is matched to it, or you pick it in Review. More than 10 days late, the budget stops counting it.
    - Finished paychecks are pay period quests in Quests → Completed Quests. Predicted vs actual is still kept for the forecast, just not shown.
    - The forecast comes from your schedules (Flights → Schedule) and pay stub PDFs. Stubs are reviewed before saving, and the app learns your taxes and deductions from them.
    - A pay period starts when its paycheck actually lands, and so does a budget month: the paycheck due on its first day that lands early starts it that day. It lands the day the bank first shows it, even if the bank dates it later when it posts. The check then says the day it landed, the next paycheck shown is the one after it, and Breakdown shows the new month under the one that ended.
    - **Income settings** (the gear): pay stub uploads (listed by month, the newest open), **Past other income** (every deposit counted as other income in the last 12 months, named for the expected income it was, if any) and the pay profile.
  - **Transactions:** every transaction, with search.
  - **Accounts:** a card for each kind you have, hidden when you have none:
    - **Checking** and **Savings**: the total now, a chart of the last year with each account's line in its own color and, with more than one, the total in the text color (white in dark mode), and a row for each account (its color's dot, its name, its balance; hovering the chart shows that day's). Savings adds a small chart of the interest it paid you each month, then its **Savings Quests** (each goal, with its bar and a line at every 20%) and **+ Start a Savings Quest**.
    - **Credit** and **Loans**: what's owed now, "used of" the cards' combined limit with the percent and this month's amounts, the same chart with this month's amounts carried forward dashed until it's paid off, a row for each card or loan, and a small chart of the interest charged each month. A card left out of the plan still has a row. A card that needs its APR and minimum asks at the top, with **Fill in from my bank**. Each ends with its **Debt Payoff Quests** and **+ Start a Debt Payoff Quest**.
    - **Monthly Contributions**: one row per card, loan and savings account (its name, what it gets this month, **$** or **%**, and the amount). **$** is a set amount (a card's or loan's is the extra over its minimum or payment); **%** is a percentage of the money your pay leaves over after bills, spending and minimums. The **Auto** switch at the top picks the percentages (the highest-APR card first, then savings goals by how much each still needs) and shows them as soon as you turn it on, before you save; without it, yours add up to 100%. An account on a set amount gets exactly that and no percentage (unless every account has one). A paid-off card keeps its percentage for when it owes again; until then its share goes to the others. Each paycheck sends its share, and anything unspent when a month closes is shared the same way. It says when your choices cost more interest than paying the highest rate first.
    - Tapping a row opens that account's **edit menu** as a pop-up: its nickname and kind, **Count in budget**, a card's or loan's payoff details, the balance of one you track yourself, and closing or deleting it.
    - **Account Settings** (the gear): add one (connect a bank through Plaid, add one you upload CSVs for (Chase checking, Chase credit, Apple Card), or track one yourself with a balance you update, or add a loan), bank connections and uploaded files (with undo), and closed accounts. A new card asks what it owes today, and its credit limit and APR if you know them; its later charges and payments count from there.
    - A **nickname** is used everywhere in place of an account's bank name and last four digits. Checking and savings can swap kinds, and the account's transfers are filed again.
    - Disconnecting a bank asks whether to keep its accounts as closed history, keep tracking them, or delete them.
    - **Close** an account and it keeps its history (past months, transfers, bills) but leaves balances, Accounts' cards and the pay period tasks. **Delete** also deletes its transactions. Either way its savings goals, its percent of the extra money and any leftover move go to the account you pick, and bills paid from it follow. **Reopen** brings a closed one back.

Budget's tasks, opened from Quests or the Tasks button:
- **Review transactions:** file anything the app couldn't categorize. One card covers spending, bills, income and transfers. It starts on the most likely category from what you filed before; there are no merchant rules to keep up.
  - **Income** is a Paycheck, a Friend's money or **Other income**. For other income, **Which one?** lists the expected other income still to come (from Income → + Add Expected Other Income), or **Not expected** for money you didn't plan for, like a gift. Both count the same way; expected income was just counted ahead of time.
  - Filing a charge as a bill brings that bill's other charges along. Two bills from one store (two app subscriptions) stay apart: a charge filed in another bill line moves only with the charges at its price, and from then on they're two bills. Each line still finds its bill at every price it's had, so a line whose subscription changed price plans the current one. A bill that stopped before the months a line plans from doesn't lower it.
  - **Payback** (above Confirm, for spending on a credit card, off by default): off leaves the charge on the card, tracked in its category but not counted in the budget or Left to Spend; on counts it and has the pay period tasks send it to the card. Bills on a card always count, and so does a refund (no switch: it comes off its category and off what's sent to the card). Charges from before Dec 6, 2026 count as Payback unless you change them. The same card edits any transaction.
  - **One-time expense** (below Payback, for any spending), then **Apply to all past transactions** from the store, then Confirm: it counts this month as usual, but the automatic budget leaves it out of the months it plans from, so one big purchase doesn't raise the category's limit for the months after. The line's explanation says how much it left out, and the transaction shows "One-time".
- **Pay Period Tasks:** for each paycheck, what to keep in checking for bills, what to pay the cards, and what to move to savings. The check you're on is its **pay period quest** in Quests, and Budget's link opens it. A bill past its usual day that hasn't come out yet stays on the check you're on (marked late), rolling over to the next check if it's still unpaid, until it's late enough to look canceled (a third of its cycle, at least 5 days).
  - Tasks only check themselves off, from what your accounts show; there's nothing to tick by hand. Moves to the same account merge into one. A card whose minimum is paid but whose payment includes extra money says so, and what the rest is for. A move follows your budget until money goes toward it; from then on it keeps that amount for the rest of the pay period, and a move seen done stays done (though if its payment is undone, the money still counts as owed in what checking can spare); anything that changes after that is picked up by the next check. The budget's card payment and savings lines follow what the tasks send: never below what's sent or on its way, and on the month's last check, once that side's payments have started, they stay put and a change starts next month (the Budget tab, Debt and Savings pages say so).
  - Each task shows how far along it is: how far over or short an account is for its bills, or how much of a move has been sent and how much is left, with a bar.
  - A later check in the month sends what the earlier ones left of the month's card payment and savings, not just an even share. It counts what's actually been paid to each card since the check you're on: a card already paid past its minimum gets nothing more, and paying one card extra doesn't pay another's minimum.
  - They never ask for more than checking can spare right now. The rest waits for expected other income still to come, or for room in checking, and the task says when.
  - **Pay off what you charged** sends each card its Payback charges and bills from the pay period before; spending left on the card stays there.

Its notifications: paydays, bills due tomorrow, a category maxed, Left to Spend running low, Safe to Spend, a bill's price going up, a friend's contribution running late (asking if it's still coming), a bank that needs you, a newer file for an account you upload CSVs for, and a Sunday review nudge.

## Pets

Smooth Pets, with its own pages under `#/pets`:
- **Up Next:** care that's due (including missed care, moved to your next day home) or coming in the next few days, with a **Done** button on what's due. Pets people share with you wait here to be accepted.
- **Before Your Trips:** care in the next two weeks that falls on days you're away and can't be moved to a day you're home, with **Assign to <name>** for someone who can care for those pets. Assigned care goes on their tasks and timeline for that stretch of days.
- **Pets:** each pet's kind (cat, dog, snake or other), birthday and age, notes, latest weight (pounds for cats and dogs, grams otherwise) and, for a snake, the last shed. Log a weight or a shed from its page.
  - **Don't handle until Thu:** after a feed, for 2 days for a snake by default (change it per pet). It shows on the pet's page, the pet list and the shared timeline.
  - **Feeding Guide:** rows by age, length or weight, each with a prey size and how often. The row that fits sets the feed routine's window (or pick one by hand), and it asks "Time to move up to …?" when he's fed a smaller size. Type rows in or import a guide CSV.
  - **Growth:** charts of length (from sheds) and weight over time, and the days between sheds.
  - **Sharing:** share a pet with a linked person as **Can see** (its care, log and growth) or **Can care** (they can also log its care). They accept first, then it shows in their own Pets app with your name on it. What they log lands in your log with their name.
  - **Import History:** CSV files exported from Numbers (one per table: feeding tables named by prey size, plus sheds or weights) or a zip of them, or the app's own CSV with Date and Type. Dates without a year are worked out from the birthday. A preview shows every row, what's already logged and what to check before anything is saved.
- **Care:** routines started from a template (scoop the litter, change the litter, clip nails, feed, vet checkup, monthly meds, or your own), each on a fixed schedule (every N days, weekly, monthly, yearly) or counted from the last time it was done, with leeway early and late.
  - Each is planned on a day you're home, worked out from the trips on your imported schedule: a trip's middle days are away, and its first and last days count as home when you report late enough or are released early enough. When nothing in its window works, it goes to the closest home day and says how late or early that is. Care that wasn't done on its day moves to the next day you're home and says which day it missed.
  - Log it **done**, **skipped**, or for a feed **refused** (with what was offered). A refusal doesn't restart the count: the next try is planned a few days on.
- **Log:** everything done, refused, skipped or noted, newest first, by month (this month open, the rest a tap away). Tap an entry to remove it.
- **Settings** (the gear): when a trip's first and last days count as home (report at or after noon, released by 6 PM, by default).
- Its notification: **Care due today**, in the morning, with what's due or missed.

## Days

Smooth Days, with its own pages under `#/days`:
- **Agenda:** everything with a date from every app, day by day from today, four weeks at a time: trips (on each of their days, with that day's flights and where you overnight), paydays, bills, card due dates, pet care and birthdays, your own events, and what linked people share with you. Bills read "Bill - <name>" and feedings "Feed <pet>". Tap anything to open it where it lives.
- **Day, Week and Month:** sized to fill the screen, so the page doesn't scroll (the hours scroll inside the grid). A day or a week to scale on a time grid, with each trip as one bar from report to its last arrival and its flights inside at their own times (deadheads lighter, marked DH). Month shades your duty days and shows each trip's legs per day; tap a day to open it. Days remembers the view you picked.
- **Filters:** show or hide Events, Trips, Money, Pets, Quests (tasks, milestones and quest target days) and People. Kept on this device.
- **Events:** **Add** one, or tap Add on a day. A name, a time or whole days, a place (with Directions), notes, and a repeat (daily, weekly, every 2 weeks, monthly, yearly, with an optional last day). A change or delete is to every repeat.
  - **I'm away:** Pets plans care around it, like a trip, and lists what can't wait in "Before Your Trips".
  - **Private:** never shared, even with people who see your calendar.
- **Settings** (the gear): **Subscribe in Your Calendar** makes a private link for Apple or Google Calendar with your trips and their flights, events, paydays, bills, card due dates and pet care, a month back to six months ahead. It's shown once; make a new one to stop the old, or turn it off. What others share with you stays out of it.
- Its notification: **Event reminder**, about 30 minutes before an event with a time.

## Quests

Smooth Quests, with its own pages under `#/quests`:
- **Home:** **Create New Quest** and **+ Add a Task** at the top, then three sections, with the rest folded at the bottom (Snoozed, Done This Week). The gear opens Quests Settings, with **Completed Quests**, the newest first.
- **Needs Attention:** every task from every app but your own tasks, with **Sort by** When (Late, Today, This week, Later, Whenever) or App (hidden when nothing needs attention), and each one's progress bar when it has one. A quest's task is here from a week before its day. Pull down to refresh. Once anything is assigned to you or by you, **Show** All, Mine, From others (pet care someone assigned you) or For others (care you handed off while you're away).
- **Quests:** each quest going, with its icon, its bar (a line for each milestone) and where it stands. Tap one for its page.
- **Tasks:** tasks that aren't part of a quest. **Add a Task** with a name, notes, an optional due day and a repeat (daily, weekly, every 2 weeks, monthly, yearly). Tick it off right on its row, with Undo: a one-off waits a week under Done, and a repeating one moves to its next day. Dated ones show on Days.
- **Snooze:** the bell on any task puts it off until tomorrow, in 3 days, next week, or a day you pick. It leaves Home until then, for you only, and waits under Snoozed, where you can bring it back.
- **A quest** is made of **milestones** (a ribbon with a star) and **tasks**. Its page has why it matters, its bar, and a roadmap from the day it started to its target, with today and each dated milestone on it. It's on track or behind (gold, never red): behind when a milestone's day has passed with it undone, or the target day has passed. Finishing one shows the cat, pleased. There are four kinds:
  - **Your Own Quest** (Create New Quest → Your Own Quest): a name, why it matters, an optional target day and milestones, each with an optional day. On its page, each milestone has its tasks under it and **Add a Task**; tasks under no milestone are under **Other tasks**. A milestone with tasks ticks itself off when they're all done (its line on the bar sits where its tasks end); one without tasks you tick yourself. The bar is the share of steps done (each task, and each milestone with no tasks; a repeating task keeps going, so it isn't counted). It finishes when every step is done, or with **Finish quest**.
  - **Savings Quest** (Create New Quest → Savings, or + Start a Savings Quest on Accounts): a savings goal (its name, target and where its progress comes from), with milestones at 20%, 40%, 60%, 80% and 100% that tick themselves as the money grows and stay ticked. **Edit goal** on its page; deleting it deletes the goal. Every savings goal has its quest, and the only goals are the ones you make (the demo starts with a rainy-day fund).
  - **Debt Payoff Quest** (Create New Quest → Debt, or + Start a Debt Payoff Quest on Accounts): a card or loan, with milestones at every 20% of the balance, dated from the payoff plan.
  - **Pay period** ("Dec 7 – 22 Pay Period"): made for each paycheck with steps, never by hand. Its page is the check's pay period tasks, which tick themselves off. Once the next check comes, what's left can be ticked by hand; it stays open until it's all done and never fails. Only you see it.
- Points (XP) are still counted on the server, but they aren't shown for now.
- Its notification: **Tasks due today**, in the morning, with the ones due or late.

## Flights

Smooth Flights, with its own pages under `#/flights`, from your uploaded schedules:
- **Next flight** (live flight data, with an airline code in Flights Settings): your next flight, or the one you're on, with its tail (assigned, planned on your schedule, or yours), "changed from" when it changes, the aircraft type, and the plane coming in for it: where from, when it lands, how late, and how long before you leave. Its page has a color map (never satellite) with the radar, the flight plan dotted gray, the trail it has flown in blue and the plane moving on it (from free public position feeds by tail, adsb.fi then adsb.lol, or the flight-data service when neither can see it), the RON badge and checklist, and your next legs. The tail only changes with live data. Trip pages show each followed leg's plane, its times as flown and the RON badge, and open the leg's page.
  - **RON:** a day's last leg shows whether the plane stays the night, from the day's own data: from 3 hours before that flight leaves, the app looks up the plane's next flight out of where you land, and it's a RON when that flight leaves on a later day than the duty day itself, after 4 hours or more on the ground (so a late landing after midnight still counts as that day's). Nothing is shown before then: there's no guess. Say "It stays the night" or "It doesn't" to settle it, and check off your RON list (dump the ice, lock the liquor and BOB to start; edit it in Flights Settings).
  - Pushes (each can be turned off): **Tail changed** ("Tomorrow's 14:05 to COS is now N456CD (was N123AB)") and **Your plane is running late**, when the plane coming in is due 15 minutes or more later than before; and **RON prep** (below).
  - Checks get closer together toward departure: once a day until 12 hours before report, hourly, then every 15 minutes, and every 5 in the last hour (every 30 when your own previous leg brings the plane); after push-back, every 15 minutes until it takes off, then once after it's due in. When the position feed sees your plane take off or land first, the flight moves to In the air or Landed at once, and the service is asked for the real time. The service charges per lookup, so a monthly cap (`AEROAPI_MONTHLY_CAP_DOLLARS`, $15 by default) pauses it until next month once used; the app then shows your schedule and says so. Flights Settings shows this month's cost. Only flight numbers, tails and airport codes are sent, from the server.
- **Live flight** (the flight's page), top to bottom. Briefings for your next flight and the rest of that day's flights are saved whenever Flights opens online (at report and at each sit) and kept fresh, so the page still works without wifi.
  - **The flight**, centered with no card: "Flight UA4743", its day (the same number flies the same route every day), the miles and block time, and a **Live** badge (updated just now) while online, or **Offline: from 08:12** when it's showing the briefing saved on your phone; CRJ200 legs say **No wifi expected**. **Pull down** from the top to refresh the flight and the plane at once.
  - **Both airports** side by side, departure left and arrival right: the code, the town ("Denver, CO"), the airport's operations now as a colored bubble from the FAA's free airport status (nasstatus.faa.gov, asked by the server every 5 minutes): **On time** in green, **Departure delays 31–45 min**, **Arrival delays …** or **Ground delay · avg 1 h 47 min** in yellow, **Ground stop until 1:30 PM MST** or **Closed until …** in red, with the reason under it when there is one ("Thunderstorms"); a closure counts only when the whole airport is closed, not "closed to private planes". A ground stop or ground delay at an airport holds flights flying into it. Small airports the FAA doesn't list show On time. The gate as it changes, the scheduled time, and the actual or estimated time (gold when 5 minutes or more late), each in that airport's local time with its zone ("1:58 PM MST").
  - **Aircraft:** the tail, with where it comes from, its type and "changed from" on one line under it, the plane coming in for it, and **Where's This Plane** at the top right.
  - **Flight phase:** the phase now in big type (before departure, taxi out, takeoff, climb out below and above 10,000, cruise, descent, landing, taxi in) and a countdown to the next one. In the air they follow the plane's altitude and climb from the position feed (so the next one's time is worked out from how fast it's climbing or coming down); otherwise the real out and off times and the expected landing; without live data, the schedule and the leg's own times. There's no boarding (no data source has it; that's yours to know): it counts down to departure. The leg's own times: **taxi out** from the median of your last year's flights from that airport once there are 3, else the airport's usual for that time of day (the median from a year of every US airline flight in the Bureau of Transportation Statistics' on-time data, built into the app), else your setting, plus 20 minutes when snow, ice pellets or freezing rain, drizzle or fog is reported or forecast for departure (deicing); **taxi in** the same way at the arrival airport; **climb** and **descent** from the cruise altitude (filed, else estimated) at your flights' median climb and descent rates from their tracks once there are 3, else a regional jet's usual 2,000 and 1,500 ft a minute. Until takeoff, a line under the phase says where they come from. Only live data moves it: there's nothing to tap. Offline, or before new data comes in, the clock moves it on from the last update by the expected times (through takeoff, cruise, descent and landing). The map, the phase and the Ride graph all read the same live picture, so they move together. A **RON prep** push comes once at about top of descent (while flight data is on).
  - **Ride:** the altitude graph (below).
  - **The map**, out of any card: edge to edge on a phone, as wide as the cards on a bigger screen. A color map (never satellite, no parks) with the radar while online, the flight plan dotted gray (the filed route's waypoints once it's filed, else the straight line), the trail in blue from takeoff (the path flown while you weren't looking is filled in from flight data whenever there's a gap of 5 minutes or more, at most every 10 minutes, and once more after it lands, so a finished flight keeps its whole path), the plane moving on it (offline, or with nothing fresh from it, the plane is placed from its last position along the rest of the route so it reaches the airport at the expected landing, drawn as an estimate with "Plane estimated since 3:12"), pilot reports as small dots in their colors that fade over 90 minutes, as on the ride graph, and the weather advisories (SIGMETs, center advisories and the broad forecasts for now) shaded in their colors as one even see-through layer with no border, the roughest on top, also as on the graph. Under the map, **Radar** (while online), **Advisories** and **Pilot Reports** turn each on or off (remembered on the phone), then one key for the map and the ride graph: the live line, Smooth, Light, Moderate and (when there's some) Severe, and that dots are pilot reports and shading advisories. State borders show at every zoom. In dark mode the map is Midnight Navy: navy water, charcoal land, soft gray borders and muted labels. The plane's position is asked every 30 seconds, and the page every minute while the plane is moving; both again the moment the app comes back to the front.
  - A **RON** label sits by the live badge on a RON leg. **Where's This Plane** opens the flight your plane is on now, else its next one; the plane coming in isn't drawn on this map. Then your next legs (none that have landed, by when they leave). The app plans no service: the ride, the flight's length and its times are there for your own judgement. Every flight number shows its airline ("UA5813"): the airline it's sold as, from flight data, else the one set for that number under **Carriers** in Flights Settings, else United Express (boarding follows it).
- **Commute:** pick your train station in Flights Settings, with three times: when you leave home before the train (10 minutes), how long before report the train gets to the airport (20 minutes, to walk from the train and through security), and from release to the train home (30 minutes). Every trip from the airport then shows **Leave home by** and the train to take, with the train before it as a backup, and the train home. The times come from the transit agency's public schedule (RTD by default), refreshed daily, and its live feed near the time: a late train shows how late, but **Leave home by** stays on the scheduled train, since late trains often catch up; only a cancelled train (or one that skips your station) moves you to the next one, with a note. The train shows on the trip's page, Next flight, Flights home and Home's Leave by, and as Commute and Commute Home blocks in Days (Commute Home runs from release to when the train gets you home). Reminders come the evening before (from 19:00) and about 30 minutes before you need to leave, and again if the live feed moves you to another train. Only the station and the minutes are kept, never your address.
- **Home:** **Now** at the top: a card for each trip or flight happening now, in this order: your trip, your own flights, your friends' trips, their flights, then the flights you track. With none, the next trip in one line. Then **My Flights**, **Friends Flights**, **Flight Search** and **Stats**. The section keeps up by itself every minute.
  - **Your trip** (from the day before it to 18 hours after you're home): "Your Trip • D124" centered, its dates and aircraft ("Dec 20 - Dec 24 • 200"), and a progress line from left to right with an icon for each step (a train for a commute, one plane for each day's flights, a bed for an overnight): the step you're on is green and larger, the line behind it solid green. Tap it for the trip's page. Under it, the step you're on:
    - **Commute:** from the day before until your train leaves (else your minutes before report, else report): when to leave and which train, as on the trip's page. After the trip's last flight is at the gate: the train home, until you're home (90 minutes after release with no commute set up).
    - **Flight:** from then, and from the van on later days, to the day's last flight at the gate: the flight, small: its number, both airports with the gate and the scheduled and actual or estimated times, the plane, the phase and the ride as a dotted line from takeoff to landing (pilot reports as dots along it, forecasts as boxes over it, the plane and its blue trail moving along), with the ride where the plane is now beside it while it flies. Tap it for the flight's page. Deadheads show your connection.
    - **Overnight:** once the day's last flight is at the gate: "When's your van?" (the front desk tells you at check-in), filled in with the same gap before report as your last stay at that hotel; with **Pin Hotel Here**; then a van countdown, a push 15 minutes before, the hotel on a map, what it has (free breakfast and its times, a microwave, a fridge, a gym, a pool), the hotel's phone, the shuttle, your star rating and your notes.
    - **Summary:** once you're home, for 18 hours: pay after taxes, flights, credit, block, time away and nights.
  - **Your flight** (a personal flight), **a friend's flight** and **a flight you track**: its title ("Your Flight • UA6333"), its date and aircraft, and the flight, small, from 3 hours before it leaves (or once the plane coming in for it is in the air) until 6 hours after it's in.
  - **A friend's trip** (while they share their trips): "Their Trip" with their name (their trip number isn't shared), dates, aircraft and progress line; their flight, their overnight (where, and how long until their next flight), or a summary without pay for 12 hours after their last flight. No commute. With their flights shared too, their flight opens a read-only page from their own data.
  - **Ride:** on the flight's page, the cruise level and an altitude graph of the planned climb, cruise and descent (the filed altitude, or an estimate), the live line and the plane on a line down the graph while it flies (lighter, with "Estimated since", when it's placed by the times), turbulence forecasts as one even see-through layer with no border (the worst on top, so overlaps never stack into darker boxes), pilot reports as small dots in front of them that fade over 90 minutes (tap one for how long ago), your current altitude by the cruise level, and the ride along the route as one bar whose colors blend (Smooth, Light, Moderate and, when there is some, Severe in purple, named in the legend). It's saved with the briefing for flights without wifi.
    - **How the ride is estimated:** each point of the flight, at the altitude you'll be there and the time you'll get there, blends what every source says, by how much it should count, as turbulence strength (EDR), then rates it for your aircraft's weight class with the thresholds NOAA's model uses (a regional jet: Light from 0.15, Moderate from 0.20, Severe from 0.44). The sources, all free from NOAA: its **turbulence nowcast** (GTGN, a 3 km grid every 1,000 ft, each hour, from pilot reports, airliners' automatic turbulence reports, radar, satellite and the weather model; read on the server about once an hour while flights are being looked at; counts less the further ahead of its time you'll be there), **pilot reports** from the last 3 hours (each read for the aircraft that sent it, so a small plane's "moderate" is a jet's light; counting less with distance, altitude difference and age; a smooth one pulls the ride down as much as a rough one pulls it up; "light to moderate" sits in between), **center weather advisories** (a center's meteorologist's warning for the next two hours), **SIGMETs** (severe turbulence and thunderstorms) and the broad **G-AIRMET** forecasts for the hour you'll be there. An advisory on its own rates a step under its word and reaches it when a report or the model agrees. In the air, the ride **now** is read at the plane's position and altitude, and the rest of the way at the altitude it's level at. The line under the graph says what the estimate is from.
- **My Flights:** **Trips** (your trips still to come, by month, each month folding away, this month and next open, with the pairing, dates and equipment; a trip across the end of a month is listed once), **Flights** (your flights that aren't part of a work trip; tap one for its flight page, where the **×** at the top right removes it) and **Tracking** (flights you follow but aren't on, until a day after they land); then **Past Trips** (by month) and **Upload a Schedule**. A trip's steps, its progress line and the times it fades are worked out in each airport's own time, as the schedule prints them, never the phone's. While a trip is on, its page asks for the flights' times every minute, and a flight counts as done once it touches down, so the progress line moves on when it lands, early or late.
- **Flight Search:** any airline's flight by its code (UA or UAL), number and date, from about 10 days back to 2 days ahead. It opens the flight's own page, with the same live times, map, ride graph and trail as yours, and a **+** at the top right: **Add to My Flights** (a personal flight: in your flights and stats) or **Track This Flight** (in Tracking). Once you have, the **+** turns into an **×** to take it out or stop tracking. A flight you only looked up goes after a day. Looking up and tracking use the month's flight data, and wait while it's over 80% used, like personal flights.
  - **Aircraft:** shown as 200, 550, 700 or 175. Each flight's type comes from its plane: once a tail number is assigned (usually close to the day), the app looks the tail up once in the FAA's public registry, which tells a 550 from a 700 (flight data can't). Until then, a trip uses the type you set on its page (tap **Aircraft**, offered only while none of its flights has a tail) or the month's **CSV**, which adds each flight's type to the text schedule without touching its times, credit or crew. The text export's CR7 isn't a type and is ignored, so a trip with nothing yet shows "—". A swapped plane shows on its own flight, and the trip lists both types.
  - **Personal flights:** add one from Flight Search, or by hand from there (**Can't find it? Add it by hand**: **Look it up** fills in the airports and times when flight data is on, or type them). It's followed live as a passenger (only while the month's flight data is under 80% used, so your work flights come first), shows in Days, and is never in pay or your work stats.
- **Friends Flights:** everyone who shares "Your Trips" with you, each in their own color, with a chip per friend when more than one shares. A Now card for each friend on a trip; their **Trips** coming up below, then their **Flights** that aren't part of a trip (with "Your Flights" shared). A friend who also shares **Your Flights** (flight numbers, cities and times; never pay, crew, hotels or notes) shows where they are: in the air and when they land, on a turn and their next flight, or on a layover and in which city. Their status comes from their own live flight data, so following them costs nothing. **Follow** sends a push when each of their flights lands.
- **Live pay:** once a flight has flown, the trip's pay follows it by the compensation rules: a leg pays the greater of its scheduled or actual block (a deadhead its scheduled block), a day the greatest of its legs, one hour for every two of actual duty, the 4:12 minimum day and its printed credit, and the trip the greater of its days and actual time away ÷ 4; per diem follows the actual time away and a cancelled leg keeps its credit. Pay never drops below the schedule's. The trip page says what changed, and Budget's payday forecast follows. (Entering holding is hidden for now.)
- **Schedule:** import a month's SkedPlus+ schedule (the detailed text export, or the older CSV) and check its trips before confirming; past schedules by year, the newest open, each with its choices (reserve month, trips flown as overtime, dropped trips, paid entries), an updated upload and Remove. Your trips and the pay forecast come from these. A trip across the end of a month is in both months' schedules but is one trip everywhere (Flights, Days, pet care, commute, pay): each month shows and pays only its own days of it, with a note saying where the rest is paid, and marking it overtime or dropped in one month marks it in both.
- **Trips:** by month. Each trip's page has a map of its route (today's flights in blue, on top; the rest gray), then Credit, Pay (after taxes), Days and Aircraft, then the trip in the order it happens: the **Commute** out, each day (report first, each flight with its tail, aircraft and miles, the turn between two flights, or **Plane swap** when the next flight is on another plane, then release, duty and credit), each **Overnight** in its own card (the hotel, how long, and the van once you've typed it), and the **Commute Home** after the last flight. Down the right runs a dotted progress line with the trip card's icons (a train for each commute, a plane for each flight, a bed for each overnight): the step you're on is a larger green disc (the next flight during a turn), the line behind it solid green, finished steps fade, and a finished section folds to one line you can open again. A 24+ hour overnight, which the schedule prints as a day at the hotel with a report and release for its pay, shows as one overnight that runs to the next report (its pay is unchanged). Then who you're flying with and the trip's pay, before and after taxes. After taxes uses the tax rates learned from your pay stubs, on what the trip adds to a typical check (per diem stays untaxed), or your flat net percent until you've added two stubs. Days opens trips here.
- **Crew:** names are read from the schedule with every number dropped (employee numbers are never kept), stored encrypted, and only you see them. Each person shows the trips you've flown together and your notes from each.
  - **Review Your Crew:** after a trip, a task asks you to review who you flew with: quick tags (or your own), notes and an optional private star rating for each, or skip anyone. It's done once everyone is reviewed or skipped, and it asks for 30 days.
  - The next time you're scheduled with someone, the trip shows your last notes on them. If a name shows up spelled two ways, merge the two from either's page.
- **Hotels** (in Stats): a page for each airport and hotel that stays from trip to trip: a map with the hotel as a blue pin and your places as smaller green pins (no names on them), **Pin Where I Am** to pin the hotel at your phone's location, **Open in Maps**, **Call the Hotel** and **Call the Shuttle** (a third party's); your star rating; then a row for each thing it has, every one optional and "Not set" until you tap it: **Phone** (the front desk), **Breakfast** (free, paid or none, its times and how good it is), **Shuttle** (hotel operated, or a third party with its name and phone), **Microwave** (in the room, somewhere in the hotel and where, or none), **Refrigerator** (in the room or not), **Gym** (and its equipment, or none), **Pool** (or none) and **Notes**. Then your **Places**, each a name, notes and a pin you tap onto the map. A gym and a pool are filled in the first time from OpenStreetMap when you haven't set them, with the hotel's spot on the map.
- **Stats:** **Crew** and **Hotels** at the top, then this month, this year, 12 months or all time: flights, block, credit, duty days, days away and miles, a map of everywhere you've been sized by visits, records, airports, overnights, hotels, routes, aircraft, tails, each month, and the crew you've flown with most, with your personal travel kept apart. Only what has happened counts.
- Maps need a connection (MapLibre with OpenFreeMap's free tiles, light or dark to match the app); everything else works offline. The map data's credit is a small line in a corner (no "i" button). A map that comes up empty asks for its tiles again when it settles or comes back into view.
- Its notifications (Tail changed, Your plane is running late, RON prep, Van time, Friend landed and Commute) are the only ones that come while you're on duty.

## Settings

The gear on Home, for the whole app:
- **People** are who you split costs and share with. They can have their own linked account or none, and each has a settle-up balance. A fixed contribution toward a bill, like part of the rent, is matched to their transfers. When it doesn't come in its window (or comes up short), Budget's tasks and a push ask **"Is it still coming?"**: **Yes, by** a day counts it toward Left to Spend again until then, and their payment by that day counts for its month, even when it lands after the month ends (their bigger payment wins over a small one marked as theirs). If that day passes too, it asks again. **No** leaves it out of that month; said after the month closed counting it as coming, the missing amount comes out of the month you're in. Last month's is asked about while that month is still open.
  - With a linked person, a **Sharing** card turns on what you share: your trips (days with report and release times, never pay, crew or notes) and your calendar (your Days events, never the private ones). Nothing is shared until they accept, and what they share waits for your Accept or Decline; you can hide it again any time. Unlinking stops all of it. What others share shows in Days with their name.
- **Appearance:** System, Light or Dark; the icons follow it, with charcoal outlines on light and white ones on dark.
- **Home Screen:** the order of Home's app widgets, and which ones show.
- **Notifications** (Web Push), grouped by app: a switch for all of an app's, and one for each kind under it. Alerts about something that just happened come any time; reminders (paydays, due dates, the morning's care and tasks) wait for daytime. While you're on duty (report to release on a day you fly, with an hour's slack each side), only Flights' come through, and the rest wait until you're released.
- Your account, and Sign Out.

## Also

- It installs to a phone's home screen.
- When offline, Budget and Home's Budget widget show the last known numbers, and Home says you're offline where its tasks go.
- **One look everywhere:** every map has no border and runs edge to edge on a phone (as wide as the cards on a bigger screen); information sits in plain sections under a bold title, with no border, and a thin divider above each section title; only the big things you tap (widgets, menus, main buttons) are raised. Small things (small buttons, chips, the back and gear buttons, inputs) are flat. Titles, section names, tabs and buttons are in Title Case, and helper text is kept to warnings, errors and one-line empty states.
- Sign-up is invite-only through a friend's link once an account exists.
- **Try the demo** on the sign-in screen gives each visitor a fresh copy of made-up data, with bank sync and notifications off. Each copy has two made-up linked people of its own: Jordan already shares trips and a calendar, and Riley is asking to share trips. It also has two made-up cats and a snake with half a year of care log, one thing due today and one overdue, a few made-up events, one weekly and one a weekend away, a list of tasks (one late, one today, two repeating, one weeks off, one with no day and one done), and quests: a 10K with its first milestone reached and the next one late, a summer trip being planned, and a Savings Quest for each of its savings goals. Its trips have made-up crew, tails and hotels, its last trip waits for one crew review (the captain's is done, and they fly the next trip too, which shows the notes), and its Pierre hotel has notes and three saved places. Its pay got a raise this month and it's spending at a lighter pace, so Left to Spend has room and the money left over goes to the highest-APR card.

## What's next

Every Smooth Life milestone is in. The one left, a **bid helper** for picking next month's trips, is on hold until it's wanted. Smaller ideas wait for later: a packing list for each trip, and a trip's per diem and pay on more pages.

## Stack

- **Backend:** ASP.NET Core (.NET 10) minimal API, EF Core, ASP.NET Core Identity (cookie auth), PostgreSQL 17
- **Frontend:** React 19 + TypeScript, Vite, Tailwind CSS v4
- **Money math:** `backend/src/SmoothBudget.Core`, pure C# with unit tests. The frontend only displays results.

```
backend/src/SmoothBudget.Core        Budget-month calendar, Left to Spend, budget generator, payoff engine, pay engine,
                                     CSV parsing, merchant cleanup, dedup, categorizer, transfer detector,
                                     repeating dates planned on home days (Recurrence/)
backend/src/SmoothBudget.Api         EF Core model + migrations, auth, endpoints (one folder per area), Plaid,
                                     import pipeline, notifications, demo seeder
backend/tests/SmoothBudget.Core.Tests    Unit tests for the money math and import logic
backend/tests/SmoothBudget.Api.Tests     End-to-end API tests against a throwaway Postgres DB
frontend/                            Vite React app (one file per screen in frontend/src)
scripts/                             Seed fake data, move or pull hosted data (see DEPLOY.md)
```

## Prerequisites

- .NET SDK 10
- Node.js 22+ (LTS)
- PostgreSQL 17 running locally, with a database and login role for the app

## First-time setup

1. Copy `.env.example` to `.env` and fill in `ConnectionStrings__Default` and `SEED_DEMO_PASSWORD`.
2. Install the tools and dependencies:
   ```bash
   dotnet tool restore
   npm --prefix frontend install
   ```
3. Create the schema and load fake data (safe to re-run: it resets only the demo household):
   ```bash
   ./scripts/seed.sh        # or: pwsh scripts/seed.ps1
   ```

## Run

Run these in two terminals:

```bash
dotnet run --project backend/src/SmoothBudget.Api --launch-profile http
```

```bash
npm --prefix frontend run dev
```

Open http://localhost:5173 and sign in as `demo@smoothbudget.test` with the `SEED_DEMO_PASSWORD` from your `.env`.
On a phone on the same Wi-Fi, run `npm --prefix frontend run dev -- --host` and open the printed network URL.

### Install and offline (production build)

The service worker only runs in a production build. To try it locally, build and serve the frontend (the API keeps running as above):

```bash
npm --prefix frontend run build
```

```bash
npm --prefix frontend run preview -- --port 4173
```

Open http://localhost:4173, sign in and load Home once. Stop both servers and reload: the app opens to the last known Left to Spend, marked as offline. On a phone, installing needs the app served over HTTPS (once it's hosted): Safari's Share → **Add to Home Screen**, or Chrome's **Install app**.

### Importing your bank exports

1. Download the CSV from Chase (checking or credit card) or Apple Card (Wallet → Card Balance → Statements → Export Transactions → CSV).
2. In the app, open **Budget → Accounts →** the gear **→ Upload a CSV**, add the account once (name, type, optionally the last 4 digits, and for a card what it owes today and optionally its limit and APR), pick the file, and import.
3. Card payments and transfers are detected automatically. Everything else waits in **Review transactions** (the Tasks button on Budget counts it) to be confirmed or filed.

Re-importing an overlapping export is safe: rows already in the account are skipped, including ones your bank already synced through Plaid (in either order). Each import can be undone from its file, listed under the upload.

### Connecting banks with Plaid

1. Put your Plaid keys in `.env`: `PLAID_CLIENT_ID`, `PLAID_SECRET`, `PLAID_ENV=sandbox`, and a `PLAID_TOKEN_KEY` (see `.env.example` for the one-line command that generates it).
2. Open **Budget → Accounts → Bank Connections**:
   - **Connect a bank** opens Plaid Link. In sandbox, sign in with Plaid's test login `user_good` / `pass_good`.
   - **Add Plaid's sandbox test bank (dev only)** links Plaid's test bank without the Link screen.
3. Choose, for each account at the bank, **Import as a new account**, **Same as …** (pick the account you already imported CSVs into, so nothing is counted twice), or **Don't import**.
4. Pull down on Home (or tap **Instant Update**, or **Sync now**) to sync. A background sweep also syncs every 6 hours.

In sandbox, **Simulate new activity** makes Plaid post pending purchases, so you can watch them post without being counted twice.
Webhooks need a public HTTPS URL. Set `PLAID_WEBHOOK_URL` when the app is hosted.

### Live flight data

Gates, terminals and the filed cruise altitude come in the same flight lookups, at no extra cost. A hotel's spot, gym and pool are looked up once per hotel on OpenStreetMap's free Overpass API (the hotel's name and the airport's place only, from the server, with a generic app name); tests never call it.

Set `AEROAPI_KEY` (a FlightAware AeroAPI key) and, if you like, `AEROAPI_MONTHLY_CAP_DOLLARS` (30 by default), then add your airline's three-letter code in **Flights → Settings**. Without the key, Flights shows your schedule as before. Weather comes from NOAA's free Aviation Weather Center data API, the turbulence nowcast from NOAA's NOMADS server (set `TURBULENCE_GRID=off` to skip it) and the radar from Iowa State's free NEXRAD tiles; none needs a key. Tests never call any of these: they use made-up recorded answers.

The commute planner downloads RTD's public GTFS schedule (about once a day, only when it changed) and reads its GTFS Realtime trip updates near the time, from the server with a generic app name; nothing about you is sent, and neither needs a key. The agency's files and the airport station's name are in `TransitOptions` (`Flights/Commute.cs`). Tests use a small made-up feed instead.

Keep your real exports outside the repo (or under `/private/`, which is git-ignored).

## Test

```bash
dotnet test SmoothBudget.slnx
```

```bash
npm --prefix frontend run lint
```

```bash
npm --prefix frontend run build
```

The API tests need PostgreSQL. They read `ConnectionStrings__Default` from `.env` (or the environment), and create and drop their own `smoothbudget_test_*` database. The role needs `CREATEDB`.

Plaid is replaced by an in-process fake in every test, except `PlaidSandboxLiveTests`. That one talks to the real Plaid sandbox, runs only when `.env` has sandbox keys (it's skipped in CI), and takes about 1–2 minutes:

```bash
dotnet test SmoothBudget.slnx --filter "FullyQualifiedName~PlaidSandboxLiveTests"
```

`PrivateSampleTests` checks the pay engine against your real schedule and pay stubs. Put them in the git-ignored `private/pay` folder as `schedule.txt` (the detailed text export), `schedule.csv` and `stub1.pdf`, `stub2.pdf`, … and run:

```bash
dotnet test SmoothBudget.slnx --filter "FullyQualifiedName~PrivateSampleTests" --logger "console;verbosity=detailed"
```

It's skipped when the folder is missing (as in CI), and it never writes your numbers anywhere.

CI (`.github/workflows/ci.yml`) runs all of the above on every push and PR, with Postgres as a service container. It also fails if the EF model has changes that no migration covers.

## Database migrations

```bash
dotnet ef migrations add <Name> --project backend/src/SmoothBudget.Api --output-dir Data/Migrations
```

In Development, migrations apply automatically on startup.

## API

Everything is under `/api`, signed in with the auth cookie (except sign-in, the demo, the Plaid webhook and `/api/health`).
Each area maps its own endpoints in its folder under `backend/src/SmoothBudget.Api`:

| Area | Where | Covers |
|---|---|---|
| Auth | `Auth/AuthEndpoints.cs` | Sign up (with a friend's invite), sign in and out, `me`, the demo (`POST /api/auth/demo`) |
| Home | `Program.cs`, `Home/` | `GET /api/home/summary`: Left to Spend, Safe to Spend, the month overview, notices, sync health; `GET`/`PUT /api/home/apps`: Home's app widgets in your order, and the hidden ones |
| Accounts | `Accounts/` | Accounts and balances, each kind's year of balances, nicknames, closing, reopening and deleting an account |
| Transactions | `Transactions/TransactionEndpoints.cs` | Search, Review, filing a transaction, income |
| Budget | `Budget/BudgetEndpoints.cs` | Categories, the summary, the automatic budget and generator, month close and sweeps, settings (`/api/settings/extra`: the extra money percentages) |
| Bills | `Bills/RecurringEndpoints.cs` | Bills and subscriptions found from your transactions |
| Debt | `Debt/DebtEndpoints.cs` | Cards and loans, Credit and Loans with their projections, each one's monthly amount, interest |
| Savings | `Savings/` | Savings accounts with their monthly amounts, goals |
| Payday | `Payday/PaydayEndpoints.cs` | Schedules, pay stubs, the withholding model, pay rules, expected income, the next checks and their tasks |
| People | `Shared/SharedEndpoints.cs`, `Shared/Sharing.cs` | People (the routes keep the name `friends`), invites, shared costs and settle-up; `GET /api/shared/friends/{id}/sharing`, `PUT …/sharing/{app}` (`{on}`) and `POST …/sharing/{app}/answer` (`{accept}`) for what linked people share |
| Import | `Import/ImportEndpoints.cs` | CSV import and undo |
| Plaid | `Plaid/PlaidEndpoints.cs` | Link, connections, sync, Update bank data, the verified webhook, sandbox helpers (dev only) |
| Notifications | `Notifications/Notifications.cs` | Web Push subscriptions; `GET /api/push/types` (each kind, with its app) and `PUT /api/push/types/{id}`; `GET /api/push/apps` and `PUT /api/push/apps/{id}` (a switch per app) |
| Home | `Life/` | `GET /api/timeline?from=&to=` (trips, paydays, bills and card due dates, pet care and birthdays, Days events, up to 93 days; two weeks by default; for the Days app) and `GET /api/tasks` (review, pay period tasks, uploads, Budget's notices, share requests, pet care, your own tasks; `snoozed` with `snoozedUntil` for what you put off, `assignedTo` and `from` for assigned care), each merged from every sub app's sources; shared items carry `sharedBy` |
| Days | `Days/` | `GET`/`PUT`/`DELETE /api/days/events/{id}` and `POST /api/days/events` (title, start, end, all day, place, notes, repeat, repeat until, away, private; times are local); the views read `GET /api/timeline`, where your own trips carry their flights (`parts`); the calendar feed: `GET`/`POST`/`DELETE /api/days/feed` (status, a new link shown once, off) and `GET /api/days/feed/{token}.ics` (no sign-in; the link is the key) |
| Quests | `Quests/` | `GET`/`PUT`/`DELETE /api/quests/todos/{id}` and `POST /api/quests/todos` (title, notes, due, repeat); `POST /api/quests/todos/{id}/done` and `/undo`; `POST /api/quests/snooze` (`key` as "source:key", `until` a day, or null to bring it back); `GET /api/quests` (level, quests of every kind, debt suggestions), `GET /api/quests/payperiod` (the pay period quest you're on, or 204) and `GET`/`PUT`/`DELETE /api/quests/{id}`, `POST /api/quests` (your own, with milestones) and `/api/quests/auto` (`kind` savings or debt, `id`); `POST /api/quests/{id}/finish` and `/reopen`; a to-do with `questId` (and `milestoneId`) is one of a quest's tasks; `POST /api/quests/{id}/milestones`, `PUT`/`DELETE /api/quests/milestones/{id}`, `POST /api/quests/milestones/{id}/done` and `/undo`; dated to-dos, milestones and quest target days are on `GET /api/timeline` |
| Flights | `Flights/` | `GET /api/flights` (next trip, today, leave by), `PUT /api/flights/settings` (`leaveMinutes`); `GET /api/flights/trips` and `GET /api/flights/trip?year&month&key`; `GET /api/flights/crew` and `/crew/{id}` (owner-only), `POST /api/flights/crew/{id}/merge` (`otherId`); crew review: `GET /api/flights/review?year&month&key`, `PUT /api/flights/reviews` (year, month, key, crew member, tags, notes, rating, skipped; empty clears it), `POST /api/flights/review/skip`; `GET /api/flights/overnights`, `GET`/`PUT /api/flights/overnights/{id}`, `POST /api/flights/overnights/{id}/places`, `PUT`/`DELETE /api/flights/places/{id}`; `GET /api/flights/stats?range=` (month, year, 12m, all); live flight data: `GET /api/flights/next`, `GET /api/flights/legs/{id}`, `GET /api/flights/legs/{id}/position` (the plane, its climb, the trail your flight has flown and the leg's phase after what the feed saw; no content when nothing can see the plane and there's no trail), `PUT /api/flights/legs/{id}/tail` (`tail`, null for the data's), `/ron` (`mark`: yes, no or null) and `/checklist` (`checked`), `GET`/`PUT /api/flights/live-settings` (airline code, RON checklist, RON hour; and this month's flight-data cost); live flight: `GET /api/flights/legs/{id}/weather` and `/briefing` (flight with each end's town, time zone and the miles, weather with each end's operations from the FAA, timers, and the altitude profile with the ride), `PUT /api/flights/legs/{id}/holding` (`minutes`, null clears it); the rework (L13): `GET /api/flights/now` (the Now section's state), `PUT /api/flights/van` (`night`, `vanUtc`, null clears it), `GET /api/flights/friends` and `PUT /api/flights/friends/{friendId}/follow` (`on`), `GET`/`POST /api/flights/personal`, `GET /api/flights/personal/lookup?flight&date`, `PUT /api/flights/personal/{id}/chosen`, `DELETE /api/flights/personal/{id}`; Flight Search: `POST /api/flights/search` (`carrier`, `number`, `date`), `PUT /api/flights/legs/{id}/watch` (`action`: add, remove, track or untrack), `GET /api/flights/legs/{id}/plane` (the flight its plane is on now or next), `GET /api/flights/tracked`; `PUT /api/flights/overnights/{id}/pin` (`lat`, `lon`); `PUT /api/flights/carriers` (`flight`, `carrier`: UA, DL, AA, AS or null), `GET`/`PUT /api/flights/phase-settings` (carriers, taxi times for an airport with no data); commute: `GET`/`PUT /api/flights/commute` (`stationId`, `minutesToStation`, `minutesFromAirport`, `bufferMinutes`, `showBackup`; and the stations to pick from) and `GET /api/flights/commute/trip?year&month&key` (when to leave, the train, a backup and the train home; no content without a station) |
| Pets | `Pets/` | `GET /api/pets` (pets, routines with their next planned day, the latest 100 log entries, settings and templates); `POST`/`PUT`/`DELETE` on `/api/pets/pets`, `/api/pets/routines` and `/api/pets/log`, `PUT /api/pets/settings`, and the feeding guide (`POST /api/pets/pets/{id}/guide`, `PUT`/`DELETE /api/pets/guide/{id}`, `PUT /api/pets/pets/{id}/guide/pick`, `POST /api/pets/pets/{id}/guide/import` with a CSV), sharing (`PUT /api/pets/pets/{id}/share`, `POST /api/pets/shared/{shareId}/answer`) and assigning care (`POST /api/pets/assign`, `DELETE /api/pets/assign/{id}`), each answering with the whole overview, which includes pets shared with you; `POST /api/pets/pets/{id}/import` (CSV files or a zip, `confirm=true` to save) answers with the preview |

## Hosting

See [DEPLOY.md](DEPLOY.md): one Docker container on Render with a managed Postgres database, deployed on every push, and `scripts/move-data.ps1` to move your local data across.

## Data safety

All seed data is invented. Never commit `.env`, real exports, pay stubs or schedules. `.gitignore` blocks `*.csv`, `*.pdf`, `/data/` and `/private/`.
