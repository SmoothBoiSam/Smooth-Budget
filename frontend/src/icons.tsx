import type { ReactNode } from 'react'
import type { LifeTask } from './api'

// Icons drawn in the style of your cat logo (DECISIONS.md 140): flat shapes, gold coins, pink blush and an outline.
// The shapes, their grey details and the outline follow the theme (DECISIONS.md 339): charcoal shapes with a white
// outline on the dark theme, white shapes with a charcoal outline on the light one. Gold, pink and red stay the same.
const C = { body: 'var(--icon-body)', ring: 'var(--icon-ring)', line: 'var(--icon-line)', coin: '#FFCE47', coinRim: '#F2B533', coinSide: '#E0A12A', dollar: '#D99A1E', blush: '#F28DA8', red: '#E25B5B' }

const art = (children: ReactNode) => (
  <svg viewBox="0 0 32 32" aria-hidden className="mx-auto size-7">
    {children}
  </svg>
)
/** Shapes inside get the logo's outline (white on dark, charcoal on light), drawn behind their fill. */
const outlined = (children: ReactNode) => (
  <g stroke={C.line} strokeWidth={2.4} strokeLinejoin="round" style={{ paintOrder: 'stroke' }}>
    {children}
  </g>
)

/** Every icon: the tab bar, the Debt and Savings links on Plan, and the parts of Tasks. */
export const icons = {
  home: <img src="/brand/logo.png" alt="" aria-hidden className="mx-auto size-7" />,
  budget: art(
    <>
      {outlined(
        <>
          <path d="M15 6.5a11 11 0 1 0 11 11H15z" fill={C.body} />
          <path d="M18 3.5a11 11 0 0 1 10.5 10.5H18z" fill={C.coin} />
        </>,
      )}
      <path d="M18 3.5a11 11 0 0 1 10.5 10.5" fill="none" stroke={C.coinRim} strokeWidth={1} />
    </>,
  ),
  /** A gold coin: Budget's widget on Home (DECISIONS.md 334, 337). Centered in the box like the other row icons. */
  budgetApp: art(
    <>
      {outlined(<circle cx="16" cy="16" r="12.5" fill={C.coin} />)}
      <circle cx="16" cy="16" r="9.6" fill="none" stroke={C.coinRim} strokeWidth={1.4} />
      <path d="M16 8.6v14.8" stroke={C.dollar} strokeWidth={1.8} strokeLinecap="round" />
      <path
        d="M19.4 12.6c-.6-1.2-1.8-1.9-3.4-1.9-1.9 0-3.3 1-3.3 2.5 0 3.4 7 1.9 7 5.6 0 1.6-1.5 2.7-3.7 2.7-1.8 0-3.1-.8-3.7-2.1"
        fill="none"
        stroke={C.dollar}
        strokeWidth={2}
        strokeLinecap="round"
      />
    </>,
  ),
  /** A plane, tilted as if climbing: a trip (DECISIONS.md 334), and later the Flights app. */
  plane: art(
    <g transform="rotate(45 16 16)">
      {outlined(
        <>
          <path d="M16 12 29 19v2.5l-13-4-13 4V19z" fill={C.body} />
          <path d="M16 23.5 21 27v1.8l-5-1.2-5 1.2V27z" fill={C.body} />
          <rect x="13.8" y="3" width="4.4" height="25" rx="2.2" fill={C.body} />
        </>,
      )}
      <circle cx="9.6" cy="19.6" r="1.3" fill={C.coin} />
      <circle cx="22.4" cy="19.6" r="1.3" fill={C.coin} />
      <rect x="15" y="6" width="2" height="3" rx="1" fill={C.ring} />
    </g>,
  ),
  /** Two people, one behind the other: People, a share request, and what a linked person shares (DECISIONS.md 335). */
  people: art(
    <>
      {outlined(
        <>
          <circle cx="21.5" cy="9.5" r="4.2" fill={C.ring} />
          <path d="M14.5 24a7 7 0 0 1 14 0v1.5h-14z" fill={C.ring} />
          <circle cx="12" cy="12.5" r="5" fill={C.body} />
          <path d="M3 28a9 9 0 0 1 18 0z" fill={C.body} />
        </>,
      )}
      <circle cx="9.8" cy="14" r="0.9" fill={C.blush} />
      <circle cx="14.2" cy="14" r="0.9" fill={C.blush} />
    </>,
  ),
  /** A paw with pink beans: the Pets app, its widget on Home, and pet care on Tasks (DECISIONS.md 340). */
  pets: art(
    <>
      {outlined(
        <>
          <path d="M16 14.5c4.6 0 8.6 4.4 8.6 8.4 0 3.2-2.6 4.6-5 4.1-1.5-.3-2.4-.9-3.6-.9s-2.1.6-3.6.9c-2.4.5-5-.9-5-4.1 0-4 4-8.4 8.6-8.4z" fill={C.body} />
          <ellipse cx="6.6" cy="14.2" rx="2.7" ry="3.3" transform="rotate(-20 6.6 14.2)" fill={C.body} />
          <ellipse cx="12" cy="8.2" rx="2.7" ry="3.4" transform="rotate(-8 12 8.2)" fill={C.body} />
          <ellipse cx="20" cy="8.2" rx="2.7" ry="3.4" transform="rotate(8 20 8.2)" fill={C.body} />
          <ellipse cx="25.4" cy="14.2" rx="2.7" ry="3.3" transform="rotate(20 25.4 14.2)" fill={C.body} />
        </>,
      )}
      <ellipse cx="16" cy="21.6" rx="3.4" ry="2.4" fill={C.blush} />
      <circle cx="6.8" cy="14.6" r="1.1" fill={C.blush} />
      <circle cx="12" cy="8.6" r="1.1" fill={C.blush} />
      <circle cx="20" cy="8.6" r="1.1" fill={C.blush} />
      <circle cx="25.2" cy="14.6" r="1.1" fill={C.blush} />
    </>,
  ),
  /** A cat's head, like the logo's: a cat on Pets. */
  cat: art(
    <>
      {outlined(<path d="M5.5 15.5V5l6.2 4.6h8.6L26.5 5v10.5c0 6.6-4.8 11-10.5 11s-10.5-4.4-10.5-11z" fill={C.body} />)}
      <circle cx="11.6" cy="16" r="1.7" fill={C.coin} />
      <circle cx="20.4" cy="16" r="1.7" fill={C.coin} />
      <path d="M14.8 19.6h2.4L16 21z" fill={C.blush} />
      <circle cx="9.4" cy="20" r="1" fill={C.blush} />
      <circle cx="22.6" cy="20" r="1" fill={C.blush} />
    </>,
  ),
  /** A coiled snake: a snake on Pets. */
  snake: art(
    <>
      <path d="M6 25.5h15.5a4.6 4.6 0 0 0 0-9.2h-11a4.6 4.6 0 0 1 0-9.2H19" fill="none" stroke={C.line} strokeWidth={7.4} strokeLinecap="round" strokeLinejoin="round" />
      <path d="M6 25.5h15.5a4.6 4.6 0 0 0 0-9.2h-11a4.6 4.6 0 0 1 0-9.2H19" fill="none" stroke={C.body} strokeWidth={4.6} strokeLinecap="round" strokeLinejoin="round" />
      <path d="M10 25.5h2M17 16.3h2M8 7.1h2" stroke={C.coin} strokeWidth={2} strokeLinecap="round" />
      {outlined(<ellipse cx="22.5" cy="7.1" rx="4" ry="3.2" fill={C.body} />)}
      <circle cx="23.6" cy="6.2" r="0.9" fill={C.line} />
      <path d="M26.4 7.4l2.4.2m-.5-1.2.5 1.2-.6 1" fill="none" stroke={C.red} strokeWidth={0.9} strokeLinecap="round" />
    </>,
  ),
  /** A calendar with a heart: Care, the routines on Pets. */
  care: art(
    <>
      {outlined(
        <>
          <rect x="4.5" y="6" width="23" height="21.5" rx="3.5" fill={C.body} />
          <rect x="9" y="3.5" width="3" height="5.5" rx="1.5" fill={C.ring} />
          <rect x="20" y="3.5" width="3" height="5.5" rx="1.5" fill={C.ring} />
        </>,
      )}
      <rect x="6.5" y="10.5" width="19" height="2" rx="1" fill={C.ring} />
      <path d="M16 24.2s-5.2-3-5.2-6.4a2.7 2.7 0 0 1 5.2-1 2.7 2.7 0 0 1 5.2 1c0 3.4-5.2 6.4-5.2 6.4z" fill={C.blush} />
    </>,
  ),
  /** A calendar page with today marked in gold: the Days app. */
  days: art(
    <>
      {outlined(
        <>
          <rect x="4.5" y="6" width="23" height="21.5" rx="3.5" fill={C.body} />
          <rect x="9" y="3.5" width="3" height="5.5" rx="1.5" fill={C.ring} />
          <rect x="20" y="3.5" width="3" height="5.5" rx="1.5" fill={C.ring} />
        </>,
      )}
      <rect x="6.5" y="10.5" width="19" height="2" rx="1" fill={C.ring} />
      <rect x="8.5" y="15.5" width="3.5" height="3" rx="1" fill={C.ring} />
      <rect x="14.25" y="15.5" width="3.5" height="3" rx="1" fill={C.ring} />
      <rect x="20" y="15.5" width="3.5" height="3" rx="1" fill={C.ring} />
      <rect x="8.5" y="21" width="3.5" height="3" rx="1" fill={C.ring} />
      <rect x="14.25" y="21" width="3.5" height="3" rx="1" fill={C.coin} />
    </>,
  ),
  /** A gold flag on a hilltop: the Quests app. */
  quests: art(
    <>
      {outlined(
        <>
          <path d="M3.5 27.5 13 15.5l4.5 5 3.5-4 7.5 11z" fill={C.body} />
          <rect x="15" y="4" width="2.4" height="17" rx="1.2" fill={C.ring} />
        </>,
      )}
      <path d="M17.2 4.8h8.3l-2.4 3.4 2.4 3.4h-8.3z" fill={C.coin} stroke={C.coinRim} strokeWidth={1} strokeLinejoin="round" />
    </>,
  ),
  /** A bed with a gold pillow: Overnights on Flights (DECISIONS.md 391). */
  hotel: art(
    <>
      {outlined(
        <>
          <rect x="4" y="8" width="4.5" height="19" rx="1.5" fill={C.body} />
          <rect x="4" y="15.5" width="24" height="7.5" rx="2" fill={C.body} />
          <rect x="23.5" y="21" width="4.5" height="6" rx="1.5" fill={C.body} />
        </>,
      )}
      <rect x="10" y="11.5" width="8" height="4" rx="2" fill={C.coin} />
    </>,
  ),
  /** Three bars, the tallest gold: Stats on Flights (DECISIONS.md 393). */
  stats: art(
    <>
      {outlined(
        <>
          <rect x="4.5" y="16" width="6" height="11" rx="1.5" fill={C.body} />
          <rect x="13" y="10" width="6" height="17" rx="1.5" fill={C.body} />
          <rect x="21.5" y="4.5" width="6" height="22.5" rx="1.5" fill={C.coin} />
        </>,
      )}
    </>,
  ),
  /** An open notebook: the care log on Pets. */
  log: art(
    <>
      {outlined(
        <>
          <path d="M3.5 7.5c4-1.6 8.2-1.4 12.5 1v19c-4.3-2.4-8.5-2.6-12.5-1z" fill={C.body} />
          <path d="M28.5 7.5c-4-1.6-8.2-1.4-12.5 1v19c4.3-2.4 8.5-2.6 12.5-1z" fill={C.body} />
        </>,
      )}
      <path d="M6.5 12.5c2.3-.6 4.6-.4 6.5.5M6.5 17c2.3-.6 4.6-.4 6.5.5M19 13c1.9-.9 4.2-1.1 6.5-.5M19 17.5c1.9-.9 4.2-1.1 6.5-.5" fill="none" stroke={C.ring} strokeWidth={1.6} strokeLinecap="round" />
      <path d="M21 21.5h4v6.5l-2-1.5-2 1.5z" fill={C.coin} />
    </>,
  ),
  tasks: art(
    <>
      {outlined(
        <>
          <rect x="6" y="6" width="20" height="23" rx="3.5" fill={C.body} />
          <rect x="11" y="3.5" width="10" height="5.5" rx="1.8" fill={C.ring} />
        </>,
      )}
      <rect x="10" y="12.5" width="9" height="2.2" rx="1.1" fill={C.ring} />
      <rect x="10" y="17.5" width="5.5" height="2.2" rx="1.1" fill={C.ring} />
      <path d="m15.5 22.8 2.6 2.6 5.4-5.8" fill="none" stroke={C.coin} strokeWidth={2.6} strokeLinecap="round" strokeLinejoin="round" />
    </>,
  ),
  debt: art(
    <>
      {outlined(
        <>
          <rect x="3" y="8" width="26" height="17" rx="3.5" fill={C.body} />
        </>,
      )}
      <rect x="3" y="12" width="26" height="3.2" fill={C.ring} />
      <rect x="7" y="18.5" width="6.5" height="4" rx="1.2" fill={C.coin} />
      <circle cx="21.5" cy="20.5" r="2.1" fill={C.red} />
      <circle cx="24.3" cy="20.5" r="2.1" fill={C.blush} fillOpacity={0.9} />
    </>,
  ),
  /**
   * A piggy bank with a gold coin dropping into its slot: Savings (DECISIONS.md 330). Drawn so the whole outlined shape
   * is centered in the 32 × 32 box (top of the coin to the feet, tail to snout), so it sits level with the other row
   * icons; the old stack of coins sat low.
   */
  savings: art(
    <>
      {/* The curly tail, with its own outline under it. */}
      <path d="M5.2 16.2c-1.9-.6-2.9 1.2-1.9 2.2 1 1 2.4-.2 1.4-1.2" fill="none" stroke={C.line} strokeWidth={4} strokeLinecap="round" />
      <path d="M5.2 16.2c-1.9-.6-2.9 1.2-1.9 2.2 1 1 2.4-.2 1.4-1.2" fill="none" stroke={C.body} strokeWidth={1.6} strokeLinecap="round" />
      {outlined(
        <>
          <circle cx="14" cy="6.6" r="3.4" fill={C.coin} />
          <rect x="8.5" y="20" width="4.2" height="7.8" rx="1.8" fill={C.body} />
          <rect x="18.3" y="20" width="4.2" height="7.8" rx="1.8" fill={C.body} />
          <path d="M19.6 10.6 22.4 5.8l2.2 6.4z" fill={C.body} />
          <ellipse cx="15.5" cy="17" rx="10.8" ry="7.8" fill={C.body} />
          <rect x="24.6" y="13.8" width="4.6" height="6.4" rx="2.2" fill={C.ring} />
        </>,
      )}
      <circle cx="14" cy="6.6" r="2.6" fill="none" stroke={C.coinRim} strokeWidth={0.9} />
      <rect x="11" y="10.3" width="6" height="1.6" rx="0.8" fill={C.ring} />
      <circle cx="26.2" cy="17" r="0.75" fill={C.body} />
      <circle cx="27.8" cy="17" r="0.75" fill={C.body} />
      <circle cx="21.2" cy="14.2" r="1.15" fill={C.coin} />
      <circle cx="21.6" cy="19.2" r="1.9" fill={C.blush} fillOpacity={0.9} />
    </>,
  ),
  /** A bank with a coin in its roof: Debit, your checking accounts (DECISIONS.md 256). */
  debit: art(
    <>
      {outlined(
        <>
          <path d="M16 3.5 28.5 10.5v1.5h-25v-1.5z" fill={C.body} />
          {[6, 11.5, 17.5, 23].map((x) => (
            <rect key={x} x={x} y="13.5" width="3" height="10" rx="1" fill={C.body} />
          ))}
          <rect x="3.5" y="24.5" width="25" height="4" rx="1.4" fill={C.body} />
        </>,
      )}
      <circle cx="16" cy="8.6" r="2.3" fill={C.coin} stroke={C.coinRim} strokeWidth={0.9} />
      <rect x="5.5" y="25.8" width="21" height="1.4" rx="0.7" fill={C.ring} />
    </>,
  ),
  /** A list under a magnifier with a gold coin for its lens: Money → Transactions and search (DECISIONS.md 282). */
  search: art(
    <>
      {outlined(<rect x="3.5" y="4" width="19" height="22" rx="3" fill={C.body} />)}
      <rect x="7" y="8.5" width="12" height="2.2" rx="1.1" fill={C.ring} />
      <rect x="7" y="13.5" width="8" height="2.2" rx="1.1" fill={C.ring} />
      <rect x="7" y="18.5" width="5" height="2.2" rx="1.1" fill={C.ring} />
      {outlined(
        <>
          <rect x="24.2" y="21.5" width="3.6" height="8.5" rx="1.8" transform="rotate(-45 26 25.75)" fill={C.body} />
          <circle cx="20.5" cy="19.5" r="6" fill={C.coinRim} />
        </>,
      )}
      <circle cx="20.5" cy="19.5" r="4.5" fill={C.coin} />
      <path d="M18 17.6a3.2 3.2 0 0 1 2.4-1.4" stroke="#fff" strokeOpacity={0.8} strokeWidth={1.3} strokeLinecap="round" fill="none" />
    </>,
  ),
  /** A wallet with a coin peeking out: the Money tab, once Plan (DECISIONS.md 256). */
  money: art(
    <>
      {outlined(<circle cx="12" cy="9" r="5.6" fill={C.coinRim} />)}
      <circle cx="12" cy="9" r="4.3" fill={C.coin} />
      <path d="M12 6.8v3.6" stroke={C.dollar} strokeWidth={1.4} strokeLinecap="round" />
      {outlined(<rect x="3" y="11" width="25" height="17" rx="4" fill={C.body} />)}
      <path d="M3 15h25" stroke={C.ring} strokeWidth={1.6} />
      <rect x="19" y="17" width="11" height="7.5" rx="2.5" fill={C.ring} stroke={C.line} strokeWidth={1.2} />
      <circle cx="23.5" cy="20.75" r="1.7" fill={C.blush} />
    </>,
  ),
  payday: art(
    <>
      {outlined(
        <>
          <rect x="4" y="6.5" width="24" height="22" rx="3.5" fill={C.body} />
        </>,
      )}
      <path d="M4 10a3.5 3.5 0 0 1 3.5-3.5h17A3.5 3.5 0 0 1 28 10v2.5H4z" fill={C.red} />
      <rect x="9.5" y="3.5" width="3" height="6" rx="1.5" fill={C.ring} stroke={C.line} strokeWidth={1.2} />
      <rect x="19.5" y="3.5" width="3" height="6" rx="1.5" fill={C.ring} stroke={C.line} strokeWidth={1.2} />
      <circle cx="16" cy="20.5" r="5.6" fill={C.coinRim} />
      <circle cx="16" cy="20.5" r="4.3" fill={C.coin} />
      <path
        d="M17.6 18.6c-.3-.7-1-1.1-1.7-1.1-1 0-1.8.5-1.8 1.2 0 1.7 3.7 1 3.7 2.9 0 .8-.8 1.4-1.9 1.4-.9 0-1.6-.4-1.9-1.1M15.9 16.4v8.2"
        fill="none"
        stroke={C.dollar}
        strokeWidth={1.3}
        strokeLinecap="round"
      />
    </>,
  ),
  // The four parts of Tasks (DECISIONS.md 206).
  /** A receipt with a coin: purchases to confirm. */
  transactions: art(
    <>
      {outlined(
        <>
          <path d="M7.5 5.5A1.5 1.5 0 0 1 9 4h14a1.5 1.5 0 0 1 1.5 1.5V28l-2.8-2-2.8 2-2.9-2-2.9 2-2.8-2-2.8 2z" fill={C.body} />
          <circle cx="22" cy="20.5" r="5.4" fill={C.coinRim} />
        </>,
      )}
      <rect x="11" y="8.5" width="10" height="2.2" rx="1.1" fill={C.ring} />
      <rect x="11" y="13.5" width="6" height="2.2" rx="1.1" fill={C.ring} />
      <circle cx="22" cy="20.5" r="4.1" fill={C.coin} />
      <path d="M22 18.3v4.4" stroke={C.dollar} strokeWidth={1.5} strokeLinecap="round" />
    </>,
  ),
  /** An envelope sealed with a coin: bills. No red on it, so it isn't mistaken for a count bubble. */
  bills: art(
    <>
      {outlined(
        <>
          <rect x="3.5" y="7.5" width="25" height="18" rx="3" fill={C.body} />
        </>,
      )}
      <path d="m5 9.5 11 8.5 11-8.5" fill="none" stroke={C.ring} strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" />
      <circle cx="16" cy="18.5" r="4.9" fill={C.coinRim} stroke={C.line} strokeWidth={1.2} />
      <circle cx="16" cy="18.5" r="3.6" fill={C.coin} />
      <path d="M16 16.4v4.2" stroke={C.dollar} strokeWidth={1.4} strokeLinecap="round" />
    </>,
  ),
  /** Two coins passing between friends: the running tab. */
  tab: art(
    <>
      {[
        'M18.5 5.5h5a2.5 2.5 0 0 1 2.5 2.5v4.5m-2.6-2.4 2.6 2.6 2.6-2.6',
        'M13.5 26.5h-5A2.5 2.5 0 0 1 6 24v-4.5m2.6 2.4L6 19.3l-2.6 2.6',
      ].map((d) => (
        <g key={d} fill="none" strokeLinecap="round" strokeLinejoin="round">
          <path d={d} stroke={C.line} strokeWidth={4.6} />
          <path d={d} stroke={C.body} strokeWidth={2.2} />
        </g>
      ))}
      {outlined(
        <>
          <circle cx="11.5" cy="11.5" r="6" fill={C.coinRim} />
          <circle cx="20.5" cy="20.5" r="6" fill={C.body} />
        </>,
      )}
      <circle cx="11.5" cy="11.5" r="4.6" fill={C.coin} />
      <circle cx="20.5" cy="20.5" r="2.6" fill={C.blush} />
    </>,
  ),
  /** A checklist with gold checks: the steps for a paycheck. */
  payTasks: art(
    <>
      {outlined(
        <>
          <rect x="5" y="4" width="22" height="25" rx="3.5" fill={C.body} />
        </>,
      )}
      {[9.5, 16.5, 23.5].map((y, i) => (
        <g key={y}>
          <rect x="8.5" y={y - 2.2} width="4.4" height="4.4" rx="1.2" fill={i < 2 ? C.ring : C.blush} />
          <rect x="15" y={y - 1.1} width="8.5" height="2.2" rx="1.1" fill={C.ring} />
          {i < 2 && <path d={`m8.6 ${y - 0.2} 2 2 4-4.6`} fill="none" stroke={C.coin} strokeWidth={2.2} strokeLinecap="round" strokeLinejoin="round" />}
        </g>
      ))}
    </>,
  ),
  /** A page with a gold arrow going up: a schedule or pay stub to upload (DECISIONS.md 312). */
  upload: art(
    <>
      {outlined(
        <>
          <path d="M8 4h11l6.5 6.5v18A1.5 1.5 0 0 1 24 30H8a1.5 1.5 0 0 1-1.5-1.5v-23A1.5 1.5 0 0 1 8 4z" fill={C.body} />
        </>,
      )}
      <path d="M19 4v5a1.5 1.5 0 0 0 1.5 1.5h5z" fill={C.ring} />
      <path d="M16 25.5v-10" stroke={C.coin} strokeWidth={2.6} strokeLinecap="round" />
      <path d="m11.6 19.6 4.4-4.6 4.4 4.6" fill="none" stroke={C.coin} strokeWidth={2.6} strokeLinecap="round" strokeLinejoin="round" />
    </>,
  ),
  more: art(
    <>
      {outlined(
        <>
          {[7, 16, 25].map((x) => (
            <circle key={x} cx={x} cy="16" r="3.8" fill={C.body} />
          ))}
        </>,
      )}
      {[7, 16, 25].map((x) => (
        <circle key={x} cx={x} cy="16" r="1.5" fill={C.blush} />
      ))}
    </>,
  ),
}

/** A task's icon, by the app it's from and what it is (Home's Tasks, and each app's tasks button). */
export const taskIcon = (t: LifeTask) =>
  t.source === 'quests'
    ? icons.tasks
    : t.source === 'flights'
    ? icons.plane
    : t.source === 'pets'
    ? icons.pets
    : t.source === 'people' || t.key.startsWith('money:')
    ? icons.people
    : t.key === 'review'
      ? icons.transactions
      : t.key.startsWith('paytasks')
        ? icons.payTasks
        : t.key.startsWith('upload')
          ? icons.upload
          : t.key === 'sync'
            ? icons.debit
            : t.key === 'income'
              ? icons.payday
              : icons.tasks
