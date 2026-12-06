import { useCallback, useEffect, useRef, useState } from 'react'
import { ApiError, api, type Me } from './api'
import Pets from './Lola'
import BreakdownScreen from './BreakdownScreen'
import BudgetHome from './BudgetHome'
import DebtScreen from './DebtScreen'
import HomeScreen from './HomeScreen'
import LoginScreen from './LoginScreen'
import MoreScreen from './MoreScreen'
import FriendsScreen from './FriendsScreen'
import FriendScreen from './FriendScreen'
import ReviewScreen from './ReviewScreen'
import PayTasksScreen from './PayTasksScreen'
import PaySetupScreen from './PaySetupScreen'
import PetsApp from './PetsApp'
import DaysApp from './DaysApp'
import QuestsApp from './QuestsApp'
import FlightsApp from './FlightsApp'
import DebitScreen from './Accounts'
import SavingsScreen from './SavingsScreen'
import { inViewTransition, reducedMotion } from './motion'
import { saved, useOnline } from './offline'
import { ConfirmHost, DemoBar, OfflineBar } from './ui'

/**
 * Where you are (DECISIONS.md 337): Home at the bare address; Budget's home page at #/home; Breakdown at #/budget;
 * Settings at #/more. The addresses are older than the names, and are kept so links keep working.
 */
type Route = 'home' | 'budgethome' | 'transactions' | 'breakdown' | 'review' | 'paytasks' | 'debt' | 'savings' | 'paysetup' | 'debit' | 'more' | 'friends' | 'friend' | 'pets' | 'days' | 'quests' | 'flights'

const noop = () => undefined

// Back from a bank's own sign-in (Plaid OAuth, DECISIONS.md 185): open Bank connections, which picks Plaid up again.
// The path and ?oauth_state_id stay in the address for Plaid to read.
if (window.location.pathname.startsWith('/plaid-oauth') && !window.location.hash.startsWith('#/more/banks')) window.location.hash = '#/more/banks'

/**
 * The lists that became the Transactions page, filtered (DECISIONS.md 259): Past income, interest charges, payments,
 * savings transactions, and each account's transactions.
 */
function listMoved(hash: string): string | null {
  if (hash === 'income/history') return 'transactions?type=income&back=income'
  if (hash === 'debt/interest') return 'transactions?type=interest&back=debt'
  if (hash === 'debt/payments') return 'transactions?type=debt&back=debt'
  if (hash === 'savings/history') return 'transactions?type=savings&back=savings'
  const m = hash.match(/^(debit|debt|savings)\/transactions(?:\/([0-9a-f-]+))?$/)
  if (!m) return null
  const kind = m[1] === 'debit' ? 'checking' : m[1] === 'debt' ? 'card' : 'savings'
  return m[2] ? `transactions?accountId=${m[2]}&back=${m[1]}` : `transactions?accountType=${kind}&back=${m[1]}`
}

function currentRoute(): Route {
  let hash = window.location.hash.replace(/^#\/?/, '')
  // Old links land where their page lives now: Bills moved into Review (DECISIONS.md 152), the inbox became Review, and
  // Review became Tasks (DECISIONS.md 206), whose plain #/review meant transactions.
  const moved =
    hash === 'bills' || hash.startsWith('bills/') || hash === 'tasks/bills' || hash.startsWith('tasks/bills/')
      ? 'budget' // All bills is gone (DECISIONS.md 250): bills are edited from their category on Budget
      : hash === 'budget/inbox' || hash === 'review'
        ? 'tasks/transactions'
        : hash.startsWith('review/')
          ? 'tasks/' + hash.slice('review/'.length)
          : hash === 'shared'
            ? 'friends' // Shared was renamed Friends (DECISIONS.md 207)
            : hash === 'partner'
              ? 'friends/transfers' // Partner became the friend whose transfers are tracked
              : hash === 'payday/setup' || hash.startsWith('payday/setup/')
                ? 'income' + hash.slice('payday/setup'.length) // Schedule & pay stubs became Income (DECISIONS.md 254)
                : listMoved(hash)
  if (moved) {
    window.history.replaceState(null, '', '#/' + moved)
    hash = moved
  }
  // The Money page is gone (DECISIONS.md 338): its rows are on Budget's home page.
  if (hash === 'payday') {
    window.history.replaceState(null, '', '#/home')
    return 'budgethome'
  }
  // The Tasks tab is gone (DECISIONS.md 337): Home's Tasks lists the same things.
  if (hash === 'tasks') {
    window.history.replaceState(null, '', '#/')
    return 'home'
  }
  // Smooth Pets has its own pages under #/pets (DECISIONS.md 340).
  if (hash === 'pets' || hash.startsWith('pets/') || hash.startsWith('pets?')) return 'pets'
  // Smooth Days, under #/days (DECISIONS.md 370).
  if (hash === 'days' || hash.startsWith('days/') || hash.startsWith('days?')) return 'days'
  // Smooth Quests, under #/quests (DECISIONS.md 384).
  if (hash === 'quests' || hash.startsWith('quests/') || hash.startsWith('quests?')) return 'quests'
  // Smooth Flights, under #/flights (DECISIONS.md 390).
  if (hash === 'flights' || hash.startsWith('flights/') || hash.startsWith('flights?')) return 'flights'
  if (hash === 'transactions' || hash.startsWith('transactions?')) return 'transactions' // all transactions and search (DECISIONS.md 171, 259)
  if (hash === 'tasks/payday') return 'paytasks'
  if (hash.startsWith('tasks/')) return 'review' // tasks/transactions
  if (hash === 'income' || hash.startsWith('income/')) return 'paysetup' // Income: your pay, schedule and stubs (DECISIONS.md 254)
  // Money → Debit, and every Accounts card's Transactions (DECISIONS.md 256).
  if (hash === 'debit') return 'debit'
  // Budget's home page moved to #/home when Home became the front door at the bare address (DECISIONS.md 334, 337).
  if (hash === 'home') return 'budgethome'
  return hash.startsWith('budget') ? 'breakdown' : hash === 'debt' ? 'debt' : hash === 'savings' ? 'savings' : hash === 'friends' || hash.startsWith('join/') ? 'friends' : hash.startsWith('friends/') ? 'friend' : hash === 'more' || hash.startsWith('more/') ? 'more' : 'home'
}

export default function App() {
  const [me, setMe] = useState<Me | null | undefined>(undefined) // undefined = still checking
  const [route, setRoute] = useState<Route>(currentRoute)

  useEffect(() => {
    // Offline (or the server down), the account saved on this phone opens the app to the last known numbers.
    // Anything else (401) lands on the sign-in screen, which reports its own errors.
    api
      .me()
      .then((m) => {
        saved.setMe(m)
        setMe(m)
      })
      .catch((e) => {
        const cached = e instanceof ApiError && e.offline ? saved.me() : null
        if (!cached) saved.clear()
        setMe(cached)
      })
    const onHash = () => setRoute(currentRoute())
    window.addEventListener('hashchange', onHash)
    return () => window.removeEventListener('hashchange', onHash)
  }, [])

  const online = useOnline()

  // A page change the tap's view transition didn't animate (the back button, or a phone without view transitions):
  // the new screen fades up on its own (DECISIONS.md 190).
  const screen = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const onHash = () => {
      if (inViewTransition() || reducedMotion()) return
      screen.current?.animate([{ opacity: 0, transform: 'translateY(6px)' }, { opacity: 1, transform: 'none' }], {
        duration: 420,
        easing: 'cubic-bezier(0.22, 1, 0.36, 1)',
      })
    }
    window.addEventListener('hashchange', onHash)
    return () => window.removeEventListener('hashchange', onHash)
  }, [])
  const signedOut = useCallback(() => {
    saved.clear()
    setMe(null)
  }, [])
  const signedIn = useCallback((m: Me) => {
    saved.setMe(m)
    setMe(m)
    // The sign-in screen set the address (Home, or People from an invite) without a hashchange, so read it again;
    // otherwise you'd land back on the tab you signed out from (DECISIONS.md 219).
    setRoute(currentRoute())
  }, [])

  if (me === undefined) {
    return (
      <div role="status" className="flex min-h-dvh items-center justify-center text-ink-faint">
        Loading…
      </div>
    )
  }

  if (me === null) return <LoginScreen onSignedIn={signedIn} />

  return (
    <>
      {!online && <OfflineBar />}
      <ConfirmHost />
      {me.demo && <DemoBar onLeave={() => void api.logout().finally(() => { window.history.replaceState(null, '', '#/'); signedOut() })} />}
      <div ref={screen}>
      {route === 'home' && <HomeScreen me={me} onSignedOut={signedOut} />}
      {route === 'budgethome' && <BudgetHome me={me} onSignedOut={signedOut} />}
      {(route === 'breakdown' || route === 'transactions') && <BreakdownScreen key={route} demo={me.demo} onChanged={noop} onSignedOut={signedOut} />}
      {route === 'paytasks' && <PayTasksScreen onSignedOut={signedOut} />}
      {route === 'review' && <ReviewScreen onChanged={noop} onSignedOut={signedOut} />}
      {route === 'debt' && <DebtScreen onSignedOut={signedOut} />}
      {route === 'savings' && <SavingsScreen onSignedOut={signedOut} />}
      {route === 'debit' && <DebitScreen />}
      {route === 'paysetup' && <PaySetupScreen onSignedOut={signedOut} />}
      {route === 'pets' && <PetsApp onSignedOut={signedOut} />}
      {route === 'days' && <DaysApp onSignedOut={signedOut} />}
      {route === 'quests' && <QuestsApp onSignedOut={signedOut} />}
      {route === 'flights' && <FlightsApp onSignedOut={signedOut} />}
      {route === 'friends' && <FriendsScreen onSignedOut={signedOut} />}
      {route === 'friend' && <FriendScreen key={window.location.hash} id={window.location.hash.slice('#/friends/'.length)} onSignedOut={signedOut} />}
      {route === 'more' && <MoreScreen me={me} onChanged={noop} onSignedOut={signedOut} />}
      </div>
      {/* The pets (DECISIONS.md 295, 297): now and then Lola asleep on a card, or Draco coiled round a bar. */}
      <Pets />
    </>
  )
}
