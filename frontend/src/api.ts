// Thin client for the backend. The frontend never computes money; it only displays what the API returns.

export type Status = 'healthy' | 'low' | 'overspent'

/** Flight hours to pick up to cover a shortfall, at today's rate and the latest stub's take-home share. */
export interface PickUp {
  hours: number
  rateCents: number
  takeHomePerHourCents: number
}

/** Home's Month overview (DECISIONS.md 286). notPlannedCents is below zero when the plan is more than the month's money. */
export interface MonthOverview {
  incomeExpectedCents: number
  incomeReceivedCents: number
  lines: { key: 'bills' | 'spending' | 'debt' | 'savings'; label: string; limitCents: number; spentCents: number }[]
  carriedOverCents: number
  notInCategoryCents: number
  notPlannedCents: number
}

export interface HomeSummary {
  budgetMonth: { start: string; end: string; label: string; usualStart?: string | null }
  today: string
  leftToSpendCents: number
  status: Status
  totalVariableLimitCents: number
  totalVariableSpentCents: number
  carriedInDeficitCents: number
  overBudgetCategoryCount: number
  overBudgetCents: number
  daysRemaining: number
  safeToSpendPerDayCents: number
  uncategorizedCount: number
  lastUpdatedUtc: string | null
  computedUtc: string
  sync: SyncStatus
  pendingSweeps: PendingSweep[]
  reviewCount: number
  /** The next 3 bills due. */
  upcomingBills: { name: string; amountCents: number; date: string }[] | null
  /** The partner's fixed contributions this month (late / different amount flags). */
  contributions: ContributionStatus[] | null
  partnerShortfallCents: number
  /** Spending not filed in a category yet (it still comes off Left to Spend). */
  unfiledSpendingCents: number
  /** How far the plan goes beyond the month's money (it comes off Left to Spend). */
  overplannedCents: number
  /** No income figure this month while there is a plan: Left to Spend can't check the plan against your money. */
  incomeUnknown: boolean
  /** How much Left to Spend was lowered because the accounts can't cover more (DECISIONS.md 183). */
  cashShortCents: number
  /** Left to Spend checked against the bank; null unless every checking balance comes from the bank. */
  cash: CashCheck | null
  /** When the accounts come up short: the flight hours that would make it up (DECISIONS.md 192). */
  pickUp: PickUp | null
  /** Each spending category in your budget's order, for the tiles under Left to Spend (DECISIONS.md 254). */
  spending: { id: string; name: string; limitCents: number; spentCents: number; leftCents: number; health: Health }[] | null
  // Safe to Spend: only when checking can't cover Left to Spend until the next payday (DECISIONS.md 276).
  // until: the first money still to land (277): "payday Dec 4", "Bonus lands Nov 24", "Jane sends $800.00".
  safeToSpend?: { payDate: string; days: number; safeCents: number; until: string; untilDate: string } | null
  /** Home's Month overview (DECISIONS.md 286): money in, minus each kind of plan, down to what isn't planned yet. */
  overview?: MonthOverview | null
  /** The next paycheck, once a schedule or pay stub is in. */
  nextPayday: { payDate: string; hasSchedule: boolean; netCents: number; lowNetCents: number; highNetCents: number; lowConfidence: boolean } | null
  /** Accounts that won't cover the bills due before the next payday. */
}

export interface Me {
  email: string
  householdId: string
  /** A demo copy started from the sign-in screen (DECISIONS.md 213): made-up data, gone in a day. */
  demo: boolean
}

export class ApiError extends Error {
  readonly status: number
  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }

  /** The server couldn't be reached at all (no connection, or it's down). */
  get offline() {
    return this.status === 0
  }
}

export const OFFLINE_MESSAGE = "Can't reach Smooth Life right now. Check your connection and try again."

/** fetch, but a network failure becomes an ApiError with status 0 and a plain message. */
async function send(input: string, init: RequestInit): Promise<Response> {
  try {
    const res = await fetch(input, init)
    // The dev proxy and most hosts answer 502-504 when the API itself is down.
    if (res.status >= 502 && res.status <= 504) throw new ApiError(0, OFFLINE_MESSAGE)
    return res
  } catch (e) {
    if (e instanceof ApiError) throw e
    throw new ApiError(0, OFFLINE_MESSAGE)
  }
}

const changeListeners = new Set<() => void>()

/**
 * Runs `listener` after anything is saved through the API (DECISIONS.md 251), whichever screen saved it. Each screen
 * reloads its own data after its own saves; this is for what's shared across screens, like the tab badges.
 * Returns how to stop listening.
 */
export function onDataChanged(listener: () => void) {
  changeListeners.add(listener)
  return () => {
    changeListeners.delete(listener)
  }
}

function changed(path: string) {
  if (!path.startsWith('/auth')) changeListeners.forEach((l) => l())
}

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const res = await send(`/api${path}`, {
    method,
    credentials: 'same-origin',
    headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  })
  if (!res.ok) {
    let message = `Request failed (${res.status})`
    try {
      const problem = await res.json()
      if (problem.errors) message = Object.values(problem.errors).flat().join(' ')
      else if (problem.detail) message = problem.detail
      else if (problem.title) message = problem.title
    } catch {
      /* not JSON */
    }
    throw new ApiError(res.status, message)
  }
  if (method !== 'GET') changed(path)
  return res.status === 204 ? (undefined as T) : ((await res.json()) as T)
}

export const api = {
  me: () => request<Me>('GET', '/auth/me'),
  login: (email: string, password: string) => request<Me>('POST', '/auth/login', { email, password }),
  /** With a partner's invite (DECISIONS.md 205), sign-up works even while it's closed, and links the two accounts. */
  register: (email: string, password: string, invite?: string, name?: string) => request<Me>('POST', '/auth/register', { email, password, invite, name }),
  logout: () => request<void>('POST', '/auth/logout'),
  /** A fresh copy of the demo, just for this browser (DECISIONS.md 213). */
  demo: () => request<Me>('POST', '/auth/demo'),
  homeSummary: () => request<HomeSummary>('GET', '/home/summary'),
  /** Home's app widgets in your order, and the ones you hid (DECISIONS.md 423). */
  homeApps: () => request<HomeApps>('GET', '/home/apps'),
  setHomeApps: (a: HomeApps) => request<HomeApps>('PUT', '/home/apps', a),
}

export interface HomeApps {
  order: string[]
  hidden: string[]
}

export interface Account {
  id: string
  name: string
  type: 'Checking' | 'Savings' | 'CreditCard'
  mask: string | null
  source: string
  includedInBudget: boolean
  bankSynced: boolean
  /** Set once you've closed it (DECISIONS.md 318). */
  closedOn?: string | null
}

export interface Category {
  id: string
  name: string
  type: 'FixedBill' | 'Variable' | 'DebtPayment' | 'SavingsTransfer'
  monthlyLimitCents: number
  priority: Priority
  sortOrder: number
}

/**
 * The group a category is listed under (DECISIONS.md 196, 202). Card interest works as a bill line underneath (it's
 * added to the card, not paid on its own), but it's shown with the debt payments everywhere you pick or see categories.
 */
export function listedType(c: { name: string; type: Category['type'] }): Category['type'] {
  return c.type === 'FixedBill' && c.name.trim().toLowerCase() === 'card interest' ? 'DebtPayment' : c.type
}

export interface Transaction {
  id: string
  date: string
  amountCents: number
  merchant: string
  description: string
  kind: 'Purchase' | 'Refund' | 'Income' | 'Fee' | 'CardPayment' | 'Transfer' | 'Other' | 'PartnerContribution' | 'PartnerTransfer' | 'Interest'
  categoryId: string | null
  categoryName: string | null
  categorySource: 'None' | 'Bank' | 'Rule' | 'Transfer' | 'User' | 'Learned' | 'BestGuess'
  isTransfer: boolean
  pending: boolean
  accountId: string
  accountName: string
  bankCategory: string | null
  /** Filed automatically and not confirmed yet: every automatic category waits for you. */
  needsReview: boolean
  /** The app's least certain guesses; shown first when reviewing. */
  unsure: boolean
  /** Money to or from a friend (by the name on their transfers), and which friend (DECISIONS.md 211). */
  isPartnerTransfer: boolean
  friendId: string | null
  friendName: string | null
  /** Income you marked a paycheck or other income (DECISIONS.md 254); null when the app decides. */
  incomeType: 'paycheck' | 'other' | 'friend' | null
  /** While money between you waits for a label: the category the app suggests (counted nowhere). */
  suggestedCategoryId: string | null
  categoryReason: string | null
  /** A transfer's other account, or the savings account that paid interest (DECISIONS.md 259). */
  transferAccountId: string | null
  transferAccountName: string | null
  /** The card or loan a payment went to, or that charged interest. */
  debtAccountId: string | null
  debtAccountName: string | null
  /** On a credit card, and whether you pay it back from this month's money (DECISIONS.md 397). */
  onCard?: boolean
  payback?: boolean
  /** A one-time expense (DECISIONS.md 404): counted this month, left out of what future budgets plan. */
  oneTime?: boolean
}

/** Everything the review and edit card's dropdowns offer (DECISIONS.md 259). */
export interface TransactionChoices {
  /** Your accounts: kind is checking, savings or card; a card's debt; a savings account's goals. */
  accounts: { id: string; name: string; type: 'checking' | 'savings' | 'card'; debtId: string | null; goals: { id: string; name: string }[] }[]
  /** Loans you track by hand (no bank account). */
  loans: { id: string; name: string }[]
  /** Every card and loan, for interest. */
  debts: { id: string; name: string }[]
  friends: { id: string; name: string }[]
  bonuses: { id: string; name: string; amountCents: number; expectedDate: string; depositTransactionId: string | null }[]
}

/** How income is filed (DECISIONS.md 259): a new friend or bonus is created by name. */
export interface MarkIncome {
  as: IncomeKind | 'bonus'
  friendId?: string
  newFriendName?: string
  expectedIncomeId?: string
  newBonusName?: string
}

export interface ImportResult {
  batchId: string
  format: string
  rowCount: number
  imported: number
  duplicates: number
  transfers: number
  categorized: number
  needsCategory: number
  errors: { rowNumber: number; message: string }[]
  alreadySynced: number
  coveredBySync: number
  /** Set from the file's newest row, for a checking or savings account the bank doesn't sync. */
  balanceSetCents: number | null
}

export interface ImportBatch {
  id: string
  accountId: string
  accountName: string
  fileName: string
  format: string
  importedUtc: string
  rowCount: number
  importedCount: number
  duplicateCount: number
  errorCount: number
}

async function upload<T>(path: string, form: FormData): Promise<T> {
  const res = await send(`/api${path}`, { method: 'POST', credentials: 'same-origin', body: form })
  if (!res.ok) {
    let message = `Upload failed (${res.status})`
    try {
      const problem = await res.json()
      message = problem.detail ?? problem.title ?? message
    } catch {
      /* not JSON */
    }
    throw new ApiError(res.status, message)
  }
  changed(path)
  return (await res.json()) as T
}

export const budgetApi = {
  accounts: () => request<Account[]>('GET', '/accounts'),
  /** With a balance, it's an account you track yourself (DECISIONS.md 319). */
  /** creditLimitCents and aprBps: a card's limit and APR, if you know them (DECISIONS.md 356, 358). */
  createAccount: (
    name: string,
    type: Account['type'],
    mask: string | null,
    balanceCents: number | null = null,
    owedCents: number | null = null,
    creditLimitCents: number | null = null,
    aprBps: number | null = null,
  ) => request<Account>('POST', '/accounts', { name, type, mask, balanceCents, owedCents, creditLimitCents, aprBps }),
  categories: () => request<Category[]>('GET', '/budget/categories'),
  /** back = how many budget months before this one (0 = this month). */
  monthTransactions: (back = 0) =>
    request<{ from: string; to: string; items: Transaction[]; label: string | null }>('GET', back > 0 ? `/transactions?back=${back}` : '/transactions'),
  /** One transaction, to open its edit pop-up (DECISIONS.md 258). */
  transaction: (id: string) => request<Transaction>('GET', `/transactions/${id}`),
  /** The newest few transactions from any month, for Home (DECISIONS.md 171). */
  recent: (count = 5) => request<Transaction[]>('GET', `/transactions/recent?count=${count}`),
  /** Every transaction matching all the filters set (DECISIONS.md 164); newest first, up to 200, with the full count and total. */
  search: (f: SearchFilters) => {
    const p = new URLSearchParams()
    if (f.q.trim()) p.set('q', f.q.trim())
    if (f.categoryId) p.set('categoryId', f.categoryId)
    if (f.min) p.set('min', f.min)
    if (f.max) p.set('max', f.max)
    if (f.from) p.set('from', f.from)
    if (f.to) p.set('to', f.to)
    if (f.type) p.set('type', f.type)
    if (f.accountId) p.set('accountId', f.accountId)
    if (f.accountType) p.set('accountType', f.accountType)
    if (f.unconfirmed) p.set('unconfirmed', 'true')
    if (f.debtId) p.set('debtId', f.debtId)
    return request<{ items: Transaction[]; total: number; netCents: number }>('GET', `/transactions/search?${p}`)
  },
  inbox: () => request<Transaction[]>('GET', '/transactions/inbox'),
  inboxCount: () => request<{ count: number; review: number }>('GET', '/transactions/inbox/count'),
  review: (scope: ReviewScope = 'month') => request<Transaction[]>('GET', `/transactions/review?scope=${scope}`),
  reviewSummary: () => request<ReviewSummary>('GET', '/transactions/review/summary'),
  /** "Use most likely" (DECISIONS.md 259): settle these the way the app has them. */
  mostLikely: (ids: string[]) => request<{ confirmed: number }>('POST', '/transactions/most-likely', { ids }),
  /** "Use most likely for all", in one part of Review. */
  mostLikelyAll: (scope: ReviewScope | 'all') => request<{ confirmed: number }>('POST', '/transactions/review/most-likely', { scope }),
  choices: () => request<TransactionChoices>('GET', '/transactions/choices'),
  /** A transfer to or from one of your accounts, a loan you track by hand, or (neither) an account not in Smooth Budget. */
  transfer: (id: string, r: { accountId: string | null; loanId?: string | null; goalId?: string | null }) =>
    request<{ transaction: Transaction; otherHalfFound: boolean }>('POST', `/transactions/${id}/transfer`, {
      accountId: r.accountId,
      loanId: r.loanId ?? null,
      goalId: r.goalId ?? null,
    }),
  /** Interest charged by a card or loan (debtId), or paid by a savings account (accountId). */
  interest: (id: string, r: { debtId?: string | null; accountId?: string | null }) =>
    request<Transaction>('POST', `/transactions/${id}/interest`, { debtId: r.debtId ?? null, accountId: r.accountId ?? null }),
  /** "Apply to all past transactions from this merchant": earlier ones not confirmed yet are filed like this one; later ones aren't touched. */
  applyToMerchant: (id: string) => request<{ applied: number }>('POST', `/transactions/${id}/apply-to-merchant`),
  context: (id: string) => request<TransactionContext>('GET', `/transactions/${id}/context`),
  confirmGuesses: (ids: string[]) => request<{ confirmed: number }>('POST', '/transactions/review/confirm', { ids }),
  /** Money in is your income (DECISIONS.md 254, 259): a paycheck, a friend's money, a bonus, or other income. */
  markIncome: (id: string, m: MarkIncome) =>
    request<Transaction>('POST', `/transactions/${id}/income`, {
      as: m.as,
      friendId: m.friendId ?? null,
      newFriendName: m.newFriendName ?? null,
      expectedIncomeId: m.expectedIncomeId ?? null,
      newBonusName: m.newBonusName ?? null,
    }),
  autoCategorize: () => request<AutoCategorizeResult>('POST', '/transactions/auto-categorize'),
  suggestedCategories: () => request<SuggestedCategory[]>('GET', '/transactions/suggested-categories'),
  updateTransaction: (id: string, categoryId: string | null, isTransfer: boolean, extra: { partnerPurpose?: PartnerPurpose; payback?: boolean; oneTime?: boolean } = {}) =>
    request<{ transaction: Transaction; billChargesMoved: number }>('PATCH', `/transactions/${id}`, {
      categoryId,
      isTransfer,
      rulePattern: null,
      partnerPurpose: extra.partnerPurpose ?? null,
      payback: extra.payback ?? null,
      oneTime: extra.oneTime ?? null,
    }),
  importCsv: (accountId: string, file: File) => {
    const form = new FormData()
    form.append('accountId', accountId)
    form.append('file', file)
    return upload<ImportResult>('/import/csv', form)
  },
  batches: () => request<ImportBatch[]>('GET', '/import/batches'),
  undoBatch: (id: string) => request<void>('DELETE', `/import/batches/${id}`),
}

export type Health = 'onTrack' | 'low' | 'over'

export interface BudgetCategoryLine {
  id: string
  name: string
  type: Category['type']
  priority: Priority
  limitCents: number
  hasMonthOverride: boolean
  spentCents: number
  remainingCents: number
  health: Health
  /** For Card interest: each card's expected interest this month (DECISIONS.md 285). */
  expectedInterest?: { card: string; cents: number; aprBps: number }[] | null
  /** Why the pay tasks hold this line this month (DECISIONS.md 362): what's already sent, or a change that starts next month. */
  heldNote?: string | null
  /** Spending left on a card with Payback off (DECISIONS.md 397): tracked, not counted against the limit. */
  cardKeptCents?: number
  transactionCount: number
  /** What the partner's fixed contribution covers of this line (Rent: the $800). */
  partnerOffsetCents: number
  /** The card payment line holds the full card minimums (DECISIONS.md 254): this much of its limit is the Card interest line's. */
  interestIncludedCents: number
  /** Card interest under Debt: paid by the card payment line, so the group's totals leave it out (DECISIONS.md 254). */
  partOfCardPayments: boolean
}

export interface BudgetGroup {
  type: Category['type']
  label: string
  countsTowardLeftToSpend: boolean
  limitCents: number
  spentCents: number
  categories: BudgetCategoryLine[]
}

export interface BudgetSummary {
  budgetMonth: { start: string; end: string; label: string; usualStart?: string | null }
  today: string
  leftToSpendCents: number
  status: Status
  totalVariableLimitCents: number
  totalVariableSpentCents: number
  carriedInDeficitCents: number
  daysRemaining: number
  safeToSpendPerDayCents: number
  uncategorizedCount: number
  incomeExpectedCents: number
  plannedCents: number
  unallocatedCents: number
  incomeReceivedCents: number
  partnerExpectedCents: number
  partnerReceivedCents: number
  partnerName: string | null
  reviewCount: number
  groups: BudgetGroup[]
  lastMonth: LastMonth | null
  pendingSweeps: PendingSweep[]
  contributions: ContributionStatus[] | null
  /** What Left to Spend is missing because a contribution is late or short. */
  partnerShortfallCents: number
  /** Spending not filed in a category yet (it still comes off Left to Spend). */
  unfiledSpendingCents: number
  /** How far the plan goes beyond the month's money (it comes off Left to Spend). */
  overplannedCents: number
  /** How much the cash check lowered Left to Spend. */
  cashShortCents: number
  /** The automatic budget: on or off, its last change, any shortfall, and the limits you set yourself. */
  auto: { on: boolean; note: string | null; noteUtc: string | null; shortCents: number; setByYou: string[]; incomeSetByYou: boolean; heldBackCents: number } | null
}

export const budgetSummaryApi = {
  get: () => request<BudgetSummary>('GET', '/budget/summary'),
  /** A category's spending in each of the last six budget months and this one so far (DECISIONS.md 222). */
  history: (categoryId: string) =>
    request<{ months: CategoryMonth[]; unsqueezedCents: number | null; medianCents?: number | null; medianMonths?: number }>('GET', `/budget/categories/${categoryId}/history`),
}

export interface CategoryMonth {
  /** The budget month's label: the 1st of its calendar month. */
  month: string
  start: string
  end: string
  spentCents: number
  /** This month, still going. */
  current: boolean
  /** How much of spentCents is one-time expenses (DECISIONS.md 404), which the budget doesn't plan from. */
  oneTimeCents?: number
}

export interface SyncStatus {
  state: 'none' | 'ok' | 'stale' | 'error'
  lastSyncedUtc: string | null
  message: string | null
}

export interface PlaidConfig {
  enabled: boolean
  environment: string
  sandboxShortcut: boolean
  webhooks: boolean
}

export interface PlaidAccountProposal {
  plaidAccountId: string
  name: string
  mask: string | null
  type: string
  subtype: string | null
  accountType: Account['type'] | null
  suggestedAccountId: string | null
}

export interface LinkResult {
  itemId: string
  institutionName: string | null
  accounts: PlaidAccountProposal[]
  existingAccounts: Account[]
  /** This bank is already connected through that connection: add accounts there instead (DECISIONS.md 157). */
  duplicateOfItemId?: string | null
}

export interface AccountMapping {
  plaidAccountId: string
  action: 'new' | 'existing' | 'skip'
  accountId: string | null
}

export interface SyncResult {
  itemId: string
  institutionName: string | null
  ok: boolean
  added: number
  updated: number
  removed: number
  pendingPosted: number
  matchedToCsv: number
  skippedAsCsvHistory: number
  error: string | null
}

export interface PlaidItem {
  id: string
  institutionName: string | null
  status: 'PendingSetup' | 'Active' | 'LoginRequired' | 'Error'
  statusMessage: string | null
  lastSyncedUtc: string | null
  accounts: string[]
  /** Bank checks from Home's "Update bank data" (DECISIONS.md 242): nextUtc null means it can be checked now. */
  bankCheck: { lastUtc: string | null; thisMonth: number; perMonth: number; nextUtc: string | null; costCents: number | null }
}

/** What "Update bank data" did (DECISIONS.md 242). */
export interface BankUpdate {
  checked: string[]
  /** The soonest a skipped bank can be checked again. */
  nextCheckUtc: string | null
  problems: string[]
  results: SyncResult[]
}

export const plaidApi = {
  config: () => request<PlaidConfig>('GET', '/plaid/config'),
  /** With an item: sign in again, or (addAccounts) choose more of that bank's accounts to share. */
  linkToken: (itemId?: string, addAccounts = false) =>
    request<{ linkToken: string }>('POST', '/plaid/link-token', { itemId: itemId ?? null, addAccounts }),
  itemAccounts: (id: string) => request<LinkResult>('GET', `/plaid/items/${id}/accounts`),
  exchange: (publicToken: string) => request<LinkResult>('POST', '/plaid/exchange', { publicToken }),
  sandboxLink: (dynamic: boolean) => request<LinkResult>('POST', '/plaid/sandbox/link', { dynamic }),
  sandboxRefresh: (itemId: string) => request<void>('POST', `/plaid/sandbox/items/${itemId}/refresh`),
  confirmAccounts: (itemId: string, mappings: AccountMapping[]) =>
    request<SyncResult>('POST', `/plaid/items/${itemId}/accounts`, { mappings }),
  items: () => request<PlaidItem[]>('GET', '/plaid/items'),
  /** Its accounts stay and stop syncing, become closed history ('close'), or go with their transactions ('delete'). */
  removeItem: (id: string, accounts?: 'close' | 'delete') => request<void>('DELETE', `/plaid/items/${id}${accounts ? `?accounts=${accounts}` : ''}`),
  reconnected: (id: string) => request<SyncResult>('POST', `/plaid/items/${id}/reconnected`),
  syncAll: () => request<SyncResult[]>('POST', '/sync'),
  /** Home's "Update bank data" (DECISIONS.md 242): Plaid checks each bank now (paid, per bank), then everything syncs. */
  checkBanks: () => request<BankUpdate>('POST', '/plaid/check-banks'),
  /** The Plaid session to pick up again after a bank's own sign-in sends you back (DECISIONS.md 185); 404 when none. */
  oauthPending: () => request<{ linkToken: string; itemId: string | null; addAccounts: boolean }>('GET', '/plaid/oauth-pending'),
  clearOAuthPending: () => request<void>('DELETE', '/plaid/oauth-pending'),
}

export interface PendingSweep {
  id: string
  kind: 'Debt' | 'Savings'
  amountCents: number
  destination: string
  fromMonth: string
}

export interface SweepItem {
  id: string
  kind: 'Debt' | 'Savings'
  amountCents: number
  destination: string
  done: boolean
}

export interface LastMonth {
  month: { start: string; end: string; label: string }
  closed: boolean
  closesOn: string
  totalUnspentCents: number
  totalOverspentCents: number
  carriedInDeficitCents: number
  closingNetCents: number
  surplusCents: number
  deficitCents: number
  sweeps: SweepItem[]
  partnerShortfallCents: number
  unfiledSpendingCents: number
  overplannedCents: number
}

export interface ProposedLimit {
  categoryId: string
  name: string
  type: Category['type']
  currentLimitCents: number
  medianCents: number
  proposedCents: number
  explanation: string
  monthlyCents: number[]
}

export interface GeneratorProposal {
  monthsUsed: number
  months: { start: string; end: string }[]
  incomeCents: number
  incomeExplanation: string
  partnerCents: number
  partnerName: string | null
  categorization: AutoCategorizeResult
  categories: ProposedLimit[]
  allocatedCents: number
  unallocatedCents: number
  spendsMoreThanIncome: boolean
  uncategorizedCount: number
  hasCardDebt: boolean
  /** No categories yet: build them from your history first. */
  needsCategorySetup: boolean
  /** Partner money is her fixed contributions, not a median of what she sent. */
  partnerFromArrangements: boolean
  /** The automatic budget: this is what it applies, with nothing to confirm. */
  automatic: boolean
  /** What the month still needs after every squeeze. */
  shortCents: number
}

export const budgetEditApi = {
  createCategory: (name: string, type: Category['type'], limitCents: number, priority?: Priority) =>
    request<{ id: string }>('POST', '/budget/categories', { name, type, limitCents, priority: priority ?? null }),
  updateCategory: (
    id: string,
    body: {
      name: string
      type: Category['type']
      limitCents: number
      priority: Priority
      isHidden: boolean
      applyTo: 'month' | 'permanent'
      /** Hand the limit back to the automatic budget. */
      automatic?: boolean
    },
  ) => request<void>('PUT', `/budget/categories/${id}`, body),
  reorder: (ids: string[]) => request<void>('POST', '/budget/categories/order', { ids }),
  /**
   * Delete a category (DECISIONS.md 169). Its transactions move to `moveToId`, or without one they go to Review for a
   * new category. It can't be undone.
   */
  deleteCategory: (id: string, moveToId?: string) =>
    request<{ name: string; movedTo: string | null; movedTransactions: number; toReview: number }>(
      'DELETE',
      `/budget/categories/${id}${moveToId ? `?moveToId=${moveToId}` : ''}`,
    ),
  /**
   * Clear every category, yours too, re-download what the bank says, and file everything again from the bank and the
   * app's guesses (DECISIONS.md 176). It can't be undone.
   */
  resetCategoriesFromBank: () =>
    request<{ cleared: number; filed: number; guesses: number; stillUncategorized: number; bankNotes: string[] }>('POST', '/budget/categories/reset-from-bank'),
  /** Archived categories (what "hidden" was), with when each was last used (DECISIONS.md 180). */
  archivedCategories: () => request<ArchivedCategory[]>('GET', '/budget/categories/hidden'),
  /** Spending and bill lines nothing has been filed under in about 3 months: suggested for archiving. */
  unusedCategories: () => request<ArchivedCategory[]>('GET', '/budget/categories/unused'),
  archiveCategory: (id: string) => request<{ name: string; releasedToReview: number }>('POST', `/budget/categories/${id}/archive`),
  restoreCategory: (id: string) => request<{ name: string }>('POST', `/budget/categories/${id}/restore`),
  /** "Keep it" on the archive suggestion: not suggested again for a while. */
  mergeCategories: (fromIds: string[], intoId: string) =>
    request<{ id: string; name: string; movedTransactions: number }>('POST', '/budget/categories/merge', { fromIds, intoId }),
  keepCategory: (id: string) => request<void>('POST', `/budget/categories/${id}/keep`),
  setIncome: (incomeCents: number, partnerCents?: number, automatic = false) =>
    request<void>('PUT', '/budget/months/current/income', { incomeCents, partnerCents: partnerCents ?? null, automatic }),
  closeMonth: (start: string) => request<void>('POST', `/budget/months/${start}/close`),
  sweepDone: (id: string) => request<void>('POST', `/budget/sweeps/${id}/done`),
  sweepUndo: (id: string) => request<void>('DELETE', `/budget/sweeps/${id}/done`),
  generator: () => request<GeneratorProposal>('GET', '/budget/generator'),
  discoverCategories: () => request<CategoryDiscovery>('GET', '/budget/categories/discover'),
  applyDiscovery: (
    create: { name: string; type: Category['type']; isDiscretionary: boolean; merchantPattern: string | null; replaces: string | null }[],
    hideIds: string[],
  ) =>
    request<AutoCategorizeResult>('POST', '/budget/categories/discover/apply', { create, hideIds }),
  applyGenerator: (incomeCents: number, partnerCents: number, limits: { categoryId: string; limitCents: number }[]) =>
    request<void>('POST', '/budget/generator/apply', { incomeCents, partnerCents, limits }),
  settings: () => request<{ autoBudget: boolean }>('GET', '/settings/budget'),
  saveSettings: (autoBudget: boolean) => request<void>('PUT', '/settings/budget', { autoBudget }),
  /** Extra money (DECISIONS.md 344): each card, loan and savings account's percent of the money not planned. */
  extra: () => request<ExtraSettings>('GET', '/settings/extra'),
  /** Auto, or your percents adding up to 100. */
  saveExtra: (auto: boolean, shares: { id: string; percent: number }[] | null) => request<void>('PUT', '/settings/extra', { auto, shares }),
}

/** A card, loan or savings account in Budget settings → Extra money (DECISIONS.md 344). */
export interface ExtraAccount {
  /** An amount you set (DECISIONS.md 409): what it gets each month, with no percent. Null when it shares the extra money. */
  setAmountCents?: number | null
  /** The amount you set (a card's or loan's is the extra over its minimum), or null on a percentage. */
  typedCents: number | null
  /** A card's minimum or a loan's payment this month; 0 for savings. */
  minimumCents: number
  /** What it gets this month, its share of the extra money included. */
  monthCents: number
  id: string
  name: string
  kind: 'Card' | 'Loan' | 'Savings'
  balanceCents: number
  aprBps: number | null
  /** Its percent now: Auto's, or yours with paid-off cards shared out. */
  percent: number
  /** The percent you set (kept while on Auto). */
  setPercent: number | null
  /** Its percent on Auto, shown as soon as Auto is turned on, before saving (DECISIONS.md 425). */
  autoPercent: number
  paidOff: boolean
}

export interface ExtraSettings {
  auto: boolean
  accounts: ExtraAccount[]
  /** How much more interest your amounts and percentages cost than the highest rate first; null when the same. */
  interestCostCents: number | null
  /** This month's money not planned, shared by the percentages. */
  setAsideCents: number
}

export interface AutoCategorizeResult {
  filed: number
  guesses: number
  stillUncategorized: number
  partnerContributions: number
}

export interface SuggestedCategory {
  name: string
  type: Category['type']
  isDiscretionary: boolean
  transactionCount: number
}

export const partnerApi = {
  get: () => request<{ partnerName: string | null }>('GET', '/settings/partner'),
  /** The name on one friend's transfers (DECISIONS.md 207, 211); any number of friends can have one. */
  save: (partnerName: string | null, friendId?: string) => request<AutoCategorizeResult>('PUT', '/settings/partner', { partnerName, friendId }),
  suggestions: () => request<{ name: string; count: number; totalCents: number }[]>('GET', '/settings/partner/suggestions'),
}

/** Money from your partner that's her contribution or just money from her. Paying you back is a category instead. */
export type PartnerPurpose = 'contribution'

/** month: this budget month. earlier: before it, inside the months your budget is built from. older: before those. */
export type ReviewScope = 'month' | 'earlier' | 'older'

export interface ReviewCounts {
  total: number
  likely: number
  unsure: number
}

export interface ReviewSummary {
  month: ReviewCounts
  earlier: ReviewCounts
  /** Before the months your budget is built from: doesn't affect your budget. */
  older: ReviewCounts
  monthStart: string
  windowStart: string
}

export interface TransactionContext {
  history: { categoryName: string; count: number }[]
}

export interface DiscoveredCategory {
  name: string
  type: Category['type']
  isDiscretionary: boolean
  /** A pattern found in your spending rather than one of the common categories. */
  custom: boolean
  transactionCount: number
  monthsSeen: number
  monthlyCents: number
  examples: string[]
  reason: string
  status: 'new' | 'exists' | 'hidden'
  /** One bill per line: the merchant it's for, and the grouped category it's split out of. */
  merchantPattern: string | null
  replaces: string | null
}

export interface CategoryDiscovery {
  monthsAnalyzed: number
  proposed: DiscoveredCategory[]
  unused: { id: string; name: string; reason: string }[]
  unmatched: number
}

export interface Debt {
  id: string
  name: string
  mask: string | null
  isCard: boolean
  balanceCents: number
  /** APR in basis points: 2499 = 24.99%. */
  aprBps: number | null
  minimumCents: number | null
  dueDay: number | null
  nextDueDate: string | null
  creditLimitCents: number | null
  utilizationPercent: number | null
  startingBalanceCents: number
  startedOn: string
  fromBank: boolean
  isHidden: boolean
  /** APR or minimum missing, so it isn't in the plan yet. */
  needsDetails: boolean
  paidOffBy: string | null
  interestCents: number
  /** A bank-linked card: its balance comes from the bank. */
  balanceFromBank: boolean
  /** A card that isn't bank-linked (DECISIONS.md 253): the balance you typed and the day; what's owed follows from there. */
  typedBalanceCents: number | null
  typedOn: string | null
  /** Interest charged on it this year, and the latest charge (DECISIONS.md 232). */
  interestChargedThisYearCents: number
  lastInterestCents: number | null
  lastInterestDate: string | null
  /** The card's account, whose page in More → Accounts is where it's edited (DECISIONS.md 326). Null for a loan. */
  accountId: string | null
  /** Its monthly amount (DECISIONS.md 344): the one you typed, or null for Auto. */
  monthlyCents: number | null
  /** This month's amount, its share of the money left over (extraCents) included. */
  plannedCents: number
  extraCents: number
  amountWhy: string | null
  /** Short, when Auto's amount doesn't fit: "Payoff moves to Aug 2027". */
  amountNote: string | null
}

/** One month on a Credit or Loans chart: the total, and each account in the group's series order. */
export interface DebtPoint {
  month: string
  totalCents: number
  byAccount: number[]
}

/** Credit (your cards) or Loans on the Debt page (DECISIONS.md 344). */
export interface DebtGroup {
  owedCents: number
  /** The cards' limits added up; null when none is known, and always for loans. */
  limitCents: number | null
  series: { id: string; name: string }[]
  /** The last 12 months' ends, oldest first. */
  past: DebtPoint[]
  /** From now, at this month's amounts, until it's paid off. */
  projection: DebtPoint[]
  paidOffBy: string | null
  neverPaysOff: boolean
  monthlyCents: number
}

export interface DebtSummary {
  owedCents: number
  needsDetailsCount: number
  debts: Debt[]
  credit: DebtGroup | null
  loans: DebtGroup | null
  /** Why the pay tasks hold this month's card payments (DECISIONS.md 362), when they do. */
  heldNote?: string | null
}

export interface DebtFields {
  name: string
  balanceCents: number | null
  aprBps: number | null
  minimumCents: number | null
  dueDay: number | null
  creditLimitCents: number | null
  startingBalanceCents: number | null
  isHidden?: boolean
}

/** One past savings transaction (DECISIONS.md 239): cents positive into savings, negative out. */
export interface SavingsHistoryItem {
  id: string
  date: string
  cents: number
  account: string
  description: string
  goal: string | null
}

/** Interest charged on every card and loan (DECISIONS.md 237): 12 calendar months, and each charge newest first. */
export interface InterestHistory {
  months: { month: string; cents: number; current: boolean }[]
  charges: { id: string; date: string; merchant: string; amountCents: number; debtId: string | null; debtName: string | null }[]
  lastYearCents: number
}

/** A payment a card or loan received (DECISIONS.md 240). */
export type DebtPayment = InterestHistory['charges'][number]

export const debtApi = {
  interest: () => request<InterestHistory>('GET', '/debt/interest'),
  payments: () => request<DebtPayment[]>('GET', '/debt/payments'),
  summary: () => request<DebtSummary>('GET', '/debt'),
  /** Its monthly amount: dollars you type, or null for Auto; a card's payoff date for Auto (DECISIONS.md 344). */
  setAmount: (id: string, monthlyCents: number | null) => request<void>('PUT', `/debt/${id}/amount`, { monthlyCents }),
  add: (d: DebtFields) => request<{ id: string }>('POST', '/debt', d),
  update: (id: string, d: DebtFields) => request<void>('PUT', `/debt/${id}`, d),
  remove: (id: string) => request<void>('DELETE', `/debt/${id}`),
  fromBank: () => request<{ updated: number; message: string | null }>('POST', '/debt/from-bank'),
}

export type RecurringStatus = 'active' | 'priceUp' | 'priceDown' | 'possiblyCanceled' | 'canceled'

export interface RecurringItem {
  key: string
  name: string
  detectedName: string
  kind: 'Bill' | 'Subscription'
  frequency: 'Weekly' | 'Biweekly' | 'Monthly' | 'Quarterly' | 'Yearly'
  status: RecurringStatus
  amountCents: number
  previousAmountCents: number | null
  priceChangedOn: string | null
  monthlyCents: number
  lastDate: string
  /** Its last charge is still pending at the bank (DECISIONS.md 411). */
  lastPending?: boolean
  nextExpected: string
  dueDay: number | null
  occurrences: number
  accountName: string
  categoryId: string | null
  categoryName: string | null
  /** Filed in a bill category, so the budget plans for it as a bill. */
  inBillCategory: boolean
  confirmed: boolean
  possibleDuplicate: boolean
  /** One merchant bills only this, so a rule can send its future charges to a category. */
  merchantWide: boolean
  /** Every charge found for it, newest first. */
  charges: { date: string; amountCents: number }[]
  /** An older bill that may be this one before its price changed (DECISIONS.md 181). */
  sameAs: { key: string; name: string; amountCents: number; firstDate: string; lastDate: string; occurrences: number } | null
  /** While that's being asked: the newer bill this one may have become. */
  replacedBy: string | null
  /** How many bills you joined into this one (Split apart undoes it), and whether its price varies (DECISIONS.md 197). */
  mergedCount?: number
  varies?: boolean
  /** "Still going: keep looking" is on since this day, and how many newer charges it found (DECISIONS.md 200). */
  lookingSince?: string | null
  found?: number
}

export interface ArchivedCategory {
  id: string
  name: string
  type: Category['type']
  monthlyLimitCents: number
  lastUsed: string | null
}

export interface RecurringSummary {
  monthlyCents: number
  annualCents: number
  alertCount: number
  items: RecurringItem[]
  dismissed: RecurringItem[]
}

export interface RecurringUpdate {
  key: string
  name?: string
  kind?: 'Bill' | 'Subscription'
  dueDay?: number
  clearDueDay?: boolean
  confirmed?: boolean
  dismissed?: boolean
  canceled?: boolean
  acknowledgePrice?: boolean
  /** This bill is the same as that one (its price changed): its charges join it (DECISIONS.md 181). */
  mergeInto?: string
  /** This bill isn't the same as that one: stop asking. */
  notSameAs?: string
  /** Undo joining: the bills joined into this one are their own again. */
  split?: boolean
  /** It's still going: find its later charges, even at a new price. False stops looking. */
  keepLooking?: boolean
}

/** Where debt and savings money in review can go (DECISIONS.md 227): your debts, your savings accounts and hand-tracked goals. */
export interface TowardChoices {
  /** accountId: the card's or loan's account, when it's linked (an interest charge on it is for that debt). */
  debts: { id: string; name: string; accountId?: string | null }[]
  savings: { id: string; name: string }[]
}

/** Where a charge in review can go when it's a bill (DECISIONS.md 225). */
export interface ChargeBillChoices {
  bills: { key: string; name: string; categoryName: string | null; amountCents: number }[]
  lines: { id: string; name: string }[]
  /** The bill it already belongs to. */
  current: string | null
  /** A repeating charge it's part of that isn't a bill yet. */
  detected: string | null
  suggested: string | null
}

export const recurringApi = {
  summary: () => request<RecurringSummary>('GET', '/recurring'),
  towardChoices: () => request<TowardChoices>('GET', '/transactions/toward'),
  fileToward: (transactionId: string, kind: 'debt' | 'interest' | 'savings', id: string) =>
    request<{ towardName: string; categoryName: string }>('POST', `/transactions/${transactionId}/toward`, { kind, id }),
  billChoices: (transactionId: string) => request<ChargeBillChoices>('GET', `/recurring/for/${transactionId}`),
  fileAsBill: (body: { transactionId: string; billKey?: string; categoryId?: string; name?: string }) =>
    request<{ categoryId: string; categoryName: string; moved: number }>('POST', '/recurring/file-charge', body),
  update: (u: RecurringUpdate) => request<void>('PUT', '/recurring', u),
  trackAsBill: (key: string) => request<{ categoryId: string; name: string }>('POST', '/recurring/track-as-bill', { key }),
  /** File a bill's charges (past and future) under another category. */
  /** "Not a bill": its charges become spending in this category, and nothing expects it any more (DECISIONS.md 197). */
  notABill: (key: string, categoryId: string) => request<{ name: string }>('POST', '/recurring/not-a-bill', { key, categoryId }),
}

export interface ContributionStatus {
  arrangementId: string
  categoryId: string
  categoryName: string
  state: 'expected' | 'received' | 'differentAmount' | 'late'
  expectedCents: number
  receivedCents: number
  windowStart: string
  windowEnd: string
  shortfallCents: number
  /** Who sends it (DECISIONS.md 211). */
  friendId: string | null
  friendName: string | null
}

export interface PartnerOverview {
  partnerName: string | null
  contributions: {
    id: string
    categoryId: string
    categoryName: string
    amountCents: number
    windowFromDay: number
    windowToDay: number
    thisMonth: ContributionStatus | null
  }[]
  /** Transfers between you: waiting for a label, her money in, paying you back (in a category), or your share (in a category). */
  recent: {
    id: string
    date: string
    amountCents: number
    purpose: 'waiting' | 'contribution' | 'payback' | 'yourShare'
    categoryName: string | null
  }[]
  /** Her transfers from just before this month that may be this month's contribution, sent early. */
  earlyCandidates: EarlyDeposit[]
  /** Transfers you counted toward this month though they came before it started. */
  countedEarly: EarlyDeposit[]
}

/** Someone you share costs with (DECISIONS.md 205): just a name, or linked with their own account. */
export interface Friend {
  id: string
  name: string
  linked: boolean
  linkedSince: string | null
  /** An invite you sent that hasn't been used yet. */
  inviteExpiresUtc: string | null
  /** Their name on their bank transfers, for the one friend whose transfers are tracked (DECISIONS.md 207). */
  transferName: string | null
  /** Things they asked to share with you that wait for your yes or no (DECISIONS.md 335). */
  requests: number
}

/** A share's state, from either side (DECISIONS.md 335). Null: off. */
export type ShareState = 'requested' | 'accepted' | 'declined' | null

/** One thing linked accounts can share: what you share with them, and what they share with you. */
export interface SharingRow {
  app: string
  label: string
  about: string
  theirsLabel: string
  mine: ShareState
  theirs: ShareState
}

export interface PersonSharing {
  linked: boolean
  apps: SharingRow[]
}

/** Your friends, and your name as they see it. Each linked account keeps its own budget. */
export interface SharedOverview {
  yourName: string | null
  friends: Friend[]
}

export interface InvitePeek {
  valid: boolean
  fromName: string | null
  problem: string | null
}

export const sharedApi = {
  overview: () => request<SharedOverview>('GET', '/shared'),
  setName: (name: string) => request<void>('PUT', '/shared/name', { name }),
  addFriend: (name: string) => request<Friend>('POST', '/shared/friends', { name }),
  renameFriend: (id: string, name: string) => request<void>('PUT', `/shared/friends/${id}`, { name }),
  removeFriend: (id: string) => request<void>('DELETE', `/shared/friends/${id}`),
  /** A new one-time invite for this friend; the token is only ever shown now, in the link. */
  invite: (id: string) => request<{ token: string; expiresUtc: string }>('POST', `/shared/friends/${id}/invite`),
  cancelInvite: (id: string) => request<void>('DELETE', `/shared/friends/${id}/invite`),
  unlink: (id: string) => request<void>('DELETE', `/shared/friends/${id}/link`),
  /** What you and a linked person share with each other, besides money (DECISIONS.md 335). */
  sharing: (id: string) => request<PersonSharing>('GET', `/shared/friends/${id}/sharing`),
  /** Turns your share on (a request they answer) or off. */
  setSharing: (id: string, app: string, on: boolean) => request<void>('PUT', `/shared/friends/${id}/sharing/${app}`, { on }),
  /** Accepts or declines what they share with you; declining something accepted hides it again. */
  answerSharing: (id: string, app: string, accept: boolean) => request<void>('POST', `/shared/friends/${id}/sharing/${app}/answer`, { accept }),
  peek: (token: string) => request<InvitePeek>('GET', `/shared/invites/${encodeURIComponent(token)}`),
  join: (token: string) => request<void>('POST', '/shared/join', { token }),
}

/** The link to send: opens the app on the join screen. */
export const inviteLink = (token: string) => `${window.location.origin}/#/join/${token}`

/** The invite token in the address (#/join/<token>), if the app was opened from one. */
export function joinToken(): string | null {
  const m = window.location.hash.match(/^#\/join\/([A-Za-z0-9_-]+)$/)
  return m ? m[1] : null
}

/** A friend's money that didn't come in its window (DECISIONS.md 458). */
export type LateContribution = {
  arrangementId: string
  monthStart: string
  monthLabel: string
  friendId: string
  friendName: string
  categoryName: string
  missingCents: number
  expectedCents: number
  dueBy: string
  askedBefore: boolean
  comingBy?: string | null
  declined?: boolean
}
export const partnerPlanApi = {
  /** One friend's money: their fixed contributions and recent transfers (DECISIONS.md 211). */
  overview: (friendId: string) => request<PartnerOverview>('GET', `/partner?friendId=${encodeURIComponent(friendId)}`),
  addContribution: (friendId: string, categoryId: string, amountCents: number, windowFromDay?: number, windowToDay?: number) =>
    request<{ id: string }>('POST', '/partner/contributions', { friendId, categoryId, amountCents, windowFromDay, windowToDay }),
  updateContribution: (id: string, categoryId: string, amountCents: number, windowFromDay?: number, windowToDay?: number) =>
    request<void>('PUT', `/partner/contributions/${id}`, { categoryId, amountCents, windowFromDay, windowToDay }),
  removeContribution: (id: string) => request<void>('DELETE', `/partner/contributions/${id}`),
  /** Her transfer from just before this budget month counts toward this month's contribution (DECISIONS.md 166). */
  countEarly: (transactionId: string) => request<void>('POST', `/partner/early/${transactionId}`),
  /** A friend's money that's late (DECISIONS.md 458): one month's, and your answer, still coming by a day or not. */
  late: (arrangementId: string, month: string) => request<LateContribution>('GET', `/partner/late/${arrangementId}?month=${month}`),
  answerLate: (arrangementId: string, month: string, comingBy: string | null, declined: boolean) =>
    request<void>('PUT', `/partner/late/${arrangementId}`, { month, comingBy, declined }),
  undoEarly: (transactionId: string) => request<void>('DELETE', `/partner/early/${transactionId}`),
}

export interface EarlyDeposit {
  id: string
  date: string
  amountCents: number
}

export interface SavingsGoal {
  id: string
  name: string
  targetCents: number
  accountId: string | null
  accountName: string | null
  manualSavedCents: number | null
  isStarter: boolean
  savedCents: number
  remainingCents: number
  percent: number
  reached: boolean
  monthlyCents: number
  /** 'plan': from its account's amount this month (DECISIONS.md 344); 'pace': your deposits lately. */
  monthlySource: 'plan' | 'pace' | 'none'
  monthsToGo: number | null
  projectedDate: string | null
}

export interface SavingsSummary {
  totalSavedCents: number
  accounts: SavingsAccount[]
  goals: SavingsGoal[]
  history: { date: string; balanceCents: number }[]
  /** Money moved into savings, newest first, tracked from your accounts. */
  transfers: { date: string; cents: number; account: string; description: string }[] | null
  thisMonthCents: number
  plannedCents: number
  /** Why the pay tasks hold this month's savings (DECISIONS.md 362), when they do. */
  heldNote?: string | null
}

/** A savings account with its monthly amount (DECISIONS.md 344). */
export interface SavingsAccount {
  id: string
  name: string
  mask: string | null
  balanceCents: number
  balanceFromBank: boolean
  paceCents: number
  /** The amount you typed, or null for Auto. */
  monthlyCents: number | null
  /** This month's amount, its share of the money set aside (extraCents) included. */
  plannedCents: number
  extraCents: number
  amountWhy: string | null
  amountNote: string | null
}

export interface GoalFields {
  name: string
  targetCents: number
  accountId: string | null
  manualSavedCents: number | null
}

export const savingsApi = {
  transactions: () => request<SavingsHistoryItem[]>('GET', '/savings/transactions'),
  summary: () => request<SavingsSummary>('GET', '/savings'),
  addGoal: (g: GoalFields) => request<{ id: string }>('POST', '/savings/goals', g),
  updateGoal: (id: string, g: GoalFields) => request<void>('PUT', `/savings/goals/${id}`, g),
  removeGoal: (id: string) => request<void>('DELETE', `/savings/goals/${id}`),
  /** Its monthly amount: dollars you type, or null for Auto (DECISIONS.md 344). */
  setAmount: (accountId: string, monthlyCents: number | null) => request<void>('PUT', `/savings/accounts/${accountId}/amount`, { monthlyCents }),
  setBalance: (accountId: string, balanceCents: number) => request<void>('PUT', `/savings/accounts/${accountId}/balance`, { balanceCents }),
}

// Payday (milestone 9). The pay engine runs on the server; these only carry its results.
export interface PayLine {
  name: string
  cents: number
  note: string
}
export interface PayAmount {
  name: string
  cents: number
}
export interface PlanItem {
  key: string
  /** "hold": money to leave in the account for the next check's bills (DECISIONS.md 253). */
  kind: 'keep' | 'hold' | 'debt' | 'cardspend' | 'sweep' | 'savings' | 'send'
  label: string
  cents: number
  destination: string
  why: string
  /** Checked off by you, or done according to your accounts (auto). */
  done: boolean
  auto: boolean
  /** For the check you're on now: what the app sees. */
  status: string | null
  /** For "keep": the bills it covers. */
  bills: { name: string; cents: number; due: string }[] | null
  /** "Pay off what you charged" on the check you're on can be skipped; the charges then stay on the card (DECISIONS.md 195). */
  skippable?: boolean
  skipped?: boolean
  /** For "send": the tasks to the same account merged into it, each checked off on its own (DECISIONS.md 220). */
  parts?: PlanItem[] | null
  /** For the check you're on: the part of this move checking can't spare yet, and what it waits for (DECISIONS.md 308). */
  waitCents?: number
  /** With waitCents: what checking can spare for it now (single tasks; a merged one works it out from its parts). */
  nowCents?: number
  waitFor?: string | null
  /** With waitCents: the day the bonus it waits for is expected, and its name (none: it waits for room in checking). */
  waitDate?: string | null
  waitName?: string | null
  /** For a move on the check you're on: how much has gone toward it since payday (DECISIONS.md 313). */
  sentCents?: number
  /** For "keep" and "hold" on the check you're on: what the account has now, and what it needs (null: the app can't tell). */
  haveCents?: number | null
  needCents?: number | null
  /** For a card's payment: the part that's the card's minimum (the rest is extra). */
  minimumCents?: number
}
export interface PayCheck {
  payDate: string
  periodStart: string
  periodEnd: string
  hasSchedule: boolean
  grossCents: number
  taxableCents: number
  netCents: number
  lowNetCents: number
  highNetCents: number
  lowConfidence: boolean
  reasons: string[]
  notes: string[]
  lines: PayLine[]
  taxes: PayAmount[]
  deductions: PayAmount[]
  /** heldEarlierCents: how much of what this check needs is kept from the check paid on heldOn (DECISIONS.md 253). */
  plan: { items: PlanItem[]; shortCents: number; heldEarlierCents: number; heldOn: string | null } | null
  /** The check you're living on now (paid most recently). */
  isCurrent: boolean
  /** What actually landed for it. */
  landedNetCents: number | null
  /** The day its paycheck landed, once it has: before payday when it came early (DECISIONS.md 383). */
  landedOn?: string | null
}
export interface PayHistory {
  payDate: string
  predictedNetCents: number
  lowNetCents: number
  highNetCents: number
  actualNetCents: number | null
  varianceCents: number | null
  source: 'deposit' | 'stub' | null
}
export interface PayProfile {
  yearsOfService: number
  rateCents: number
  fullTime: boolean
  holidayPay: boolean
  flatNetPercent: number
  /** InFlight date of hire: years of service and the rate follow from it. */
  hireDate: string | null
  nextRaiseOn: string | null
  nextRaiseRateCents: number | null
}
export interface PaydaySummary {
  profile: PayProfile
  stubCount: number
  modelLearned: boolean
  modelEdited: boolean
  checks: PayCheck[]
  history: PayHistory[]
  scheduleMonths: string[]
  /** Schedules and pay stubs to upload now (DECISIONS.md 238). */
  uploadsDue?: { kind: 'schedule' | 'stub'; label: string; date: string }[]
}
export interface Trip {
  key: string
  code: string
  start: string
  end: string
  creditMinutes: number
  tafbMinutes: number
  revenueLegs: number
  overtime: boolean
  /** Dropped after importing: left out of pay. */
  dropped: boolean
  payCents: number
  creditPayCents: number
  boardingCents: number
  perDiemCents: number
  days: { date: string; report: string; release: string; creditMinutes: number; dutyMinutes: number; legs: number; route: string }[]
  /** A trip carried across the month's end: its credit and pay here are this month's days only, and this says so. */
  note?: string | null
}
export interface ScheduleEntry {
  key: string
  code: string
  start: string
  end: string
  creditMinutes: number
  paid: boolean
}
export interface ScheduleMonth {
  year: number
  month: number
  source: 'text' | 'csv'
  reserve: boolean
  importedUtc: string | null
  creditMinutes: number
  shortfallMinutes: number
  overrideMinutes: number
  trips: Trip[]
  entries: ScheduleEntry[]
  checks: string[]
  warnings: string[]
}
export interface StubData {
  payDate: string
  periodStart: string
  periodEnd: string
  rateCents: number
  grossCents: number
  fedTaxableCents: number
  totalTaxesCents: number
  totalDeductionsCents: number
  netCents: number
  earnings: { name: string; rateCents: number | null; hours: number | null; currentCents: number }[]
  taxes: { name: string; currentCents: number }[]
  preTax: { name: string; currentCents: number }[]
  afterTax: { name: string; currentCents: number }[]
  userHoursEarned: number | null
  vacationHoursEarned: number | null
  ytdGrossCents: number | null
  ytdNetCents: number | null
}
export interface StubReview {
  stub: StubData
  checks: string[]
  problems: string[]
  replaces: boolean
}
export interface StubListItem {
  id: string
  payDate: string
  periodStart: string
  periodEnd: string
  grossCents: number
  netCents: number
}
export type CheckSchedule = 'Every' | 'SecondHalf' | 'FirstHalf'
export interface TaxRule {
  name: string
  kind: 'Rate' | 'Flat'
  schedule: CheckSchedule
  rate: number
  interceptCents: number
  base: 'FederalTaxable' | 'WagesBeforePreTax'
  roundToDollar: boolean
  flatCents: number
}
export interface DeductionRule {
  name: string
  cents: number
  schedule: CheckSchedule
  percentOfGross: number | null
}
export interface WithholdingModel {
  nonTaxable: string[]
  preTax: DeductionRule[]
  afterTax: DeductionRule[]
  taxes: TaxRule[]
  recurringEarnings: { name: string; cents: number; schedule: CheckSchedule }[]
  leftOut: string[]
  ptoHoursPerCheck: number
  minTaxableCents: number
  maxTaxableCents: number
  stubCount: number
  notes: string[]
}
export interface ModelView {
  model: WithholdingModel | null
  edited: boolean
  backTests: { payDate: string; actualNetCents: number; predictedNetCents: number; taxErrorCents: number; errorCents: number }[]
  stubCount: number
}
export interface PayRules {
  rates: { years: number; centsPerHour: number }[]
  perDiemCentsPerHour: number
  minDayCreditMinutes: number
  dutyHoursPerCreditHour: number
  tafbHoursPerCreditHour: number
  lineGuaranteeHours: number
  reserveGuaranteeHours: number
  partTimeGuaranteeHours: number
  overrideAboveHours: number
  overrideCentsPerHour: number
  overtimeMultiplier: number
  holidayCreditMinutes: number
  holidays: string[]
  boardingHoursPerLeg: number
  boardingRateFactor: number
  reportMinutesBefore: number
  reportMinutesBeforeInternational: number
  releaseMinutesAfter: number
  pairingBreakHours: number
  base: string
  airports: { code: string; timeZoneId: string; international: boolean }[]
  firstHalfPayDay: number
  secondHalfPayDay: number
  lines: { regular: string; boarding: string; perDiem: string; override: string; holiday: string; overtime: string; pto: string[] }
}

function fileForm(file: File, extra?: Record<string, string>) {
  const form = new FormData()
  form.append('file', file)
  for (const [k, v] of Object.entries(extra ?? {})) form.append(k, v)
  return form
}

/** Payday plan steps still to do on the check you're on now: the Plan tab's badge (DECISIONS.md 188). */
export const openPlanItems = (s: PaydaySummary) =>
  s.checks.filter((c) => c.isCurrent && c.plan).reduce((n, c) => n + c.plan!.items.filter((i) => !i.done && !i.skipped).length, 0)

/** What the pay side adds to the Tasks badge: open steps on the check you're on, plus uploads due (DECISIONS.md 238). */
export const payBadge = (s: PaydaySummary) => openPlanItems(s) + (s.uploadsDue?.length ?? 0)

export type IncomeKind = 'paycheck' | 'friend' | 'other'
export interface IncomeMonth {
  month: string
  paycheckCents: number
  friendCents: number
  otherCents: number
}
export interface IncomeSummary {
  months: IncomeMonth[]
  thisMonthCents: number
  toReview: number
}
/** A bonus or other income you said is coming (DECISIONS.md 256). Landed once a deposit matched it; late once it's 10 days past due. */
export interface ExpectedIncome {
  id: string
  name: string
  amountCents: number
  expectedDate: string
  landedDate: string | null
  landedCents: number | null
  late: boolean
}

/** Which accounts an Accounts card shows (DECISIONS.md 256): checking on Debit, cards on Debt, savings on Savings. */
export type AccountKind = 'checking' | 'card' | 'savings'

/** An account with its balance now, pending charges already taken off. Owed on a card is negative. */
export interface AccountBalance {
  id: string
  name: string
  type: string
  mask: string | null
  bankSynced: boolean
  includedInBudget: boolean
  balanceCents: number
  pendingCents: number
}

/** Debit's Cash card (DECISIONS.md 257): every checking account's money now, and each day's close for the last 90 days. */
export interface AccountHistory {
  totalCents: number
  series: { id: string; name: string; balanceCents: number }[]
  points: { date: string; totalCents: number; byAccount: number[] }[]
  /** Savings only: interest they paid you each calendar month, the last 12. */
  interest: InterestHistory['months'] | null
}

export interface Cash {
  totalCents: number
  history: { date: string; balanceCents: number }[]
}

/** An account's nickname (DECISIONS.md 310): what the bank or the import calls it, and your name for it. */
export interface AccountNickname {
  id: string
  name: string
  mask: string | null
  type: string
  nickname: string | null
}

/** One account on More → Accounts (DECISIONS.md 318). Balance: money in it is positive, owed on a card is negative. */
export interface ManagedAccount {
  id: string
  label: string
  name: string
  mask: string | null
  nickname: string | null
  type: 'Checking' | 'Savings' | 'CreditCard'
  source: string
  bankSynced: boolean
  bankId: string | null
  bankName: string | null
  balanceCents: number
  balanceAsOf: string | null
  closedOn: string | null
  replacedById: string | null
  /** For a closed account: the one that took over from it. */
  replacedBy: string | null
  transactionCount: number
  firstDate: string | null
  lastDate: string | null
  includedInBudget: boolean
  lastSyncedUtc: string | null
  /** Something it needs from you, in a sentence (DECISIONS.md 319). */
  attention: string | null
  /** A savings account's monthly amount, or null for Auto (DECISIONS.md 344). */
  monthlyCents: number | null
  /** The savings goals kept in it. */
  goals: string[] | null
  aprBps: number | null
  minimumCents: number | null
  dueDay: number | null
}

/** What closing or deleting an account would touch. */
export interface AccountImpact {
  balanceCents: number
  transactionCount: number
  firstDate: string | null
  importCount: number
  goals: string[]
  /** Its percent of the extra money (DECISIONS.md 344). */
  extraPercent: number
  openSweeps: number
  moveTo: { id: string; label: string }[]
  bankId: string | null
  bankName: string | null
  lastOnBank: boolean
}

export const accountsApi = {
  manage: () => request<ManagedAccount[]>('GET', '/accounts/manage'),
  impact: (id: string) => request<AccountImpact>('GET', `/accounts/${id}/impact`),
  close: (id: string, moveToId: string | null) => request<void>('POST', `/accounts/${id}/close`, { moveToId }),
  reopen: (id: string) => request<void>('POST', `/accounts/${id}/reopen`),
  /** Its transactions go with it. */
  remove: (id: string, moveToId: string | null) => request<void>('DELETE', `/accounts/${id}${moveToId ? `?moveToId=${moveToId}` : ''}`),
  /** Checking and savings can trade places; the transfers touching it are filed again (DECISIONS.md 319). */
  setType: (id: string, type: ManagedAccount['type']) => request<void>('PUT', `/accounts/${id}/type`, { type }),
  /** "Count in budget": left out, every month leaves it out, past ones too. */
  setInBudget: (id: string, included: boolean) => request<void>('PUT', `/accounts/${id}/budget`, { included }),
  /** For an account the bank doesn't sync: its balance as of today. */
  setBalance: (id: string, balanceCents: number) => request<void>('PUT', `/accounts/${id}/balance`, { balanceCents }),
  cash: () => request<Cash>('GET', '/accounts/cash'),
  /** Checking or Savings on Accounts (DECISIONS.md 410): each account's balance every week for a year. */
  history: (type: 'checking' | 'savings') => request<AccountHistory>('GET', `/accounts/history?type=${type}`),
  /** An empty nickname clears it. */
  setNickname: (id: string, nickname: string) => request<AccountNickname>('PUT', `/accounts/${id}/nickname`, { nickname }),
  balances: (kind: AccountKind) => request<AccountBalance[]>('GET', `/accounts/balances?type=${kind}`),
  /** Newest first, up to 200: every account of that kind, or just one. */
  transactions: (kind: AccountKind, accountId?: string) =>
    request<Transaction[]>('GET', `/accounts/transactions?type=${kind}${accountId ? `&accountId=${accountId}` : ''}`),
}

export interface IncomeItem {
  id: string
  date: string
  cents: number
  description: string
  account: string
  kind: IncomeKind
  friendName: string | null
  /** You said what it is in Review; otherwise the app decided. */
  said: boolean
  needsReview: boolean
  /** The expected other income it was (DECISIONS.md 428); null when you didn't expect it. */
  expectedName: string | null
}

export const paydayApi = {
  summary: () => request<PaydaySummary>('GET', '/payday'),
  /** The Income page (DECISIONS.md 254): a year of income by month. */
  income: () => request<IncomeSummary>('GET', '/payday/income'),
  incomeTransactions: () => request<IncomeItem[]>('GET', '/payday/income/transactions'),
  /** Income you expect apart from your paychecks, like a bonus (DECISIONS.md 256). */
  expected: () => request<ExpectedIncome[]>('GET', '/payday/expected'),
  addExpected: (name: string, amountCents: number, expectedDate: string) =>
    request<ExpectedIncome[]>('POST', '/payday/expected', { name: name || null, amountCents, expectedDate }),
  removeExpected: (id: string) => request<ExpectedIncome[]>('DELETE', `/payday/expected/${id}`),
  setDone: (payDate: string, key: string, done: boolean) =>
    request<void>('PUT', `/payday/plan/${payDate}/${encodeURIComponent(key)}`, { done }),
  setSkipped: (payDate: string, key: string, skipped: boolean) =>
    request<void>('PUT', `/payday/plan/${payDate}/${encodeURIComponent(key)}`, { done: false, skipped }),
  setProfile: (p: Omit<PayProfile, 'rateCents' | 'nextRaiseOn' | 'nextRaiseRateCents'>) => request<void>('PUT', '/payday/profile', p),
  rules: () => request<{ rules: PayRules; edited: boolean }>('GET', '/payday/rules'),
  setRules: (r: PayRules) => request<void>('PUT', '/payday/rules', r),
  resetRules: () => request<void>('DELETE', '/payday/rules'),
  previewSchedule: (file: File) =>
    upload<{ month: ScheduleMonth; replaces: boolean; fills?: boolean }>('/payday/schedule', fileForm(file, { confirm: 'false' })),
  importSchedule: (file: File) => upload<{ month: ScheduleMonth }>('/payday/schedule', fileForm(file, { confirm: 'true' })),
  schedule: () => request<ScheduleMonth[]>('GET', '/payday/schedule'),
  setChoices: (year: number, month: number, reserve: boolean, overtime: string[], paidEntries: string[], dropped: string[]) =>
    request<void>('PUT', `/payday/schedule/${year}/${month}`, { reserve, overtime, paidEntries, dropped }),
  removeMonth: (year: number, month: number) => request<void>('DELETE', `/payday/schedule/${year}/${month}`),
  reviewStub: (file: File) => upload<StubReview>('/payday/paystubs', fileForm(file)),
  confirmStub: (stub: StubData) =>
    request<{ id: string; predictedNetCents: number | null; actualNetCents: number; varianceCents: number | null }>(
      'POST',
      '/payday/paystubs/confirm',
      stub,
    ),
  stubs: () => request<StubListItem[]>('GET', '/payday/paystubs'),
  removeStub: (id: string) => request<void>('DELETE', `/payday/paystubs/${id}`),
  model: () => request<ModelView>('GET', '/payday/model'),
  setModel: (m: WithholdingModel) => request<void>('PUT', '/payday/model', m),
  resetModel: () => request<void>('DELETE', '/payday/model'),
}

// Phone notifications (DECISIONS.md 151).
export const pushApi = {
  status: () => request<{ enabled: boolean; publicKey: string | null; problem: string | null }>('GET', '/push'),
  subscribe: (s: PushSubscriptionJSON) =>
    request<void>('POST', '/push/subscribe', { endpoint: s.endpoint, keys: { p256dh: s.keys?.p256dh, auth: s.keys?.auth } }),
  unsubscribe: (endpoint: string) => request<void>('POST', '/push/unsubscribe', { endpoint }),
  test: () => request<void>('POST', '/push/test'),
  /** Each kind of notification and whether it's on, for the whole household (DECISIONS.md 163). */
  types: () => request<NotificationType[]>('GET', '/push/types'),
  setType: (id: string, on: boolean) => request<void>('PUT', `/push/types/${encodeURIComponent(id)}`, { on }),
  /** One switch per app over its kinds (DECISIONS.md 423). */
  apps: () => request<NotificationApp[]>('GET', '/push/apps'),
  setApp: (id: string, on: boolean) => request<void>('PUT', `/push/apps/${encodeURIComponent(id)}`, { on }),
}

/** Transaction search filters. Amounts are dollars as typed ("12.50"), dates are yyyy-mm-dd; empty means not set. */
export interface SearchFilters {
  q: string
  categoryId: string
  min: string
  max: string
  from: string
  to: string
  /** What kind of transaction (DECISIONS.md 259); debt and savings are payments toward them. */
  type: '' | 'spending' | 'bill' | 'income' | 'transfer' | 'interest' | 'debt' | 'savings'
  accountId: string
  /** checking, savings or card. */
  accountType: string
  unconfirmed: boolean
  debtId: string
}

export interface NotificationType {
  id: string
  title: string
  detail: string
  on: boolean
  /** The app it belongs to, for its group (DECISIONS.md 423). */
  app: string
}

export interface NotificationApp {
  id: string
  title: string
  on: boolean
}

/** A recurring charge the app found under spending (or no category) that you haven't said anything about yet. */
export const isNewFind = (i: RecurringItem) =>
  !i.inBillCategory && !i.confirmed && i.status !== 'possiblyCanceled' && i.status !== 'canceled'

/** What Review → Bills asks about (DECISIONS.md 152): new finds, price changes, charges that stopped, possible duplicates. */
export const needsLook = (i: RecurringItem) =>
  isNewFind(i) ||
  i.status === 'priceUp' ||
  i.status === 'priceDown' ||
  (i.status === 'possiblyCanceled' && !i.replacedBy) ||
  i.possibleDuplicate ||
  i.sameAs != null

/**
 * How much a spending category matters when money is short (DECISIONS.md 182): the automatic budget squeezes Low
 * (nice to have) first, then Medium (important), then High (must have).
 */
export type Priority = 'Low' | 'Medium' | 'High'

export const priorityLabels: Record<Priority, string> = { High: 'Must have', Medium: 'Important', Low: 'Nice to have' }

/** The bank side of the month (DECISIONS.md 183): what the accounts can cover for spending the rest of it. */
export interface CashCheck {
  checkingCents: number
  incomeStillComingCents: number
  partnerStillComingCents: number
  billsStillDueCents: number
  cardsToPayCents: number
  savingsStillToMoveCents: number
  leftoverToMoveCents: number
  availableCents: number
}

/**
 * Smooth Life's shared timeline (plan 4.2, DECISIONS.md 332): every dated thing from every sub app, worked out fresh each
 * time. Times are the household's local time with no offset ("2026-12-07T00:00:00"); an all-day item starts at midnight.
 */
export interface TimelineItem {
  source: string
  sourceId: string
  kind: 'trip' | 'payday' | 'bill' | 'card' | (string & {})
  title: string
  start: string
  end: string | null
  allDay: boolean
  detail: string | null
  link: string
  color: string
  /** Who shared it with you, as you know them (DECISIONS.md 335). Null: yours. */
  sharedBy: string | null
  /** Your own trip's flights, in order (DECISIONS.md 374). */
  parts?: TimelinePart[] | null
}
/** One flight inside a trip: local departure and arrival. */
export interface TimelinePart {
  start: string
  end: string
  label: string
  from: string
  to: string
  deadhead: boolean
}
export interface Timeline {
  from: string
  to: string
  today: string
  items: TimelineItem[]
}

/** One thing waiting on you, from any sub app (plan 4.3). Done lives with its source; the list never keeps a copy. */
export interface LifeTask {
  source: string
  key: string
  title: string
  detail: string | null
  due: string | null
  status: 'todo' | 'done' | 'snoozed'
  progress: { done: number; total: number } | null
  link: string
  canTickByHand: boolean
  count: number
  /** A connection it's assigned to (theirs to do; DECISIONS.md 386). Null: yours. */
  assignedTo?: string | null
  /** The connection who assigned it to you. */
  from?: string | null
  /** While snoozed: the day it comes back (DECISIONS.md 385). */
  snoozedUntil?: string | null
}

/** Yours to do: not assigned to someone else. Home, its widgets and each app's tasks button count only these. */
export const mine = (t: LifeTask) => !t.assignedTo

export const lifeApi = {
  /** Dates as "2026-12-03"; without them, today and the next 13 days. */
  timeline: (from?: string, to?: string) => {
    const q = new URLSearchParams()
    if (from) q.set('from', from)
    if (to) q.set('to', to)
    const s = q.toString()
    return request<Timeline>('GET', `/timeline${s ? `?${s}` : ''}`)
  },
  tasks: () => request<LifeTask[]>('GET', '/tasks'),
}

// ---- Smooth Quests (DECISIONS.md 384, 420) ----

export type TodoRepeat = 'none' | 'daily' | 'weekly' | 'biweekly' | 'monthly' | 'yearly'
/**
 * A task: a to-do on its own, or one of a quest's (under a milestone or not). `done` is only ever true for a one-off; a
 * repeating one moves to its next day. `auto`: a pay period step that ticks itself off from your accounts.
 */
export type Todo = {
  id: string
  title: string
  notes: string | null
  due: string | null
  repeat: TodoRepeat
  done: boolean
  questId: string | null
  milestoneId: string | null
  auto: boolean
  questName: string | null
}
export type TodoInput = { title: string; notes: string | null; due: string | null; repeat: TodoRepeat; questId?: string | null; milestoneId?: string | null }

/** A to-do's id, from its link on the task list ("#/quests/todo/<id>"). */
export const todoId = (t: LifeTask) => t.link.slice(t.link.lastIndexOf('/') + 1)

export const questsApi = {
  todo: (id: string) => request<Todo>('GET', `/quests/todos/${id}`),
  add: (t: TodoInput) => request<Todo>('POST', '/quests/todos', t),
  update: (id: string, t: TodoInput) => request<Todo>('PUT', `/quests/todos/${id}`, t),
  remove: (id: string) => request<void>('DELETE', `/quests/todos/${id}`),
  done: (id: string) => request<Todo>('POST', `/quests/todos/${id}/done`),
  undo: (id: string) => request<Todo>('POST', `/quests/todos/${id}/undo`),
  /** Any task, by "source:key": put off until a day, or back now with null. */
  snooze: (key: string, until: string | null) => request<void>('POST', '/quests/snooze', { key, until }),

  // Quests (DECISIONS.md 387–389, 420)
  overview: () => request<QuestsOverview>('GET', '/quests'),
  quest: (id: string) => request<QuestInfo>('GET', `/quests/${id}`),
  /** The pay period quest for the check you're on; undefined with no pay steps. */
  currentPayPeriod: () => request<QuestInfo | undefined>('GET', '/quests/payperiod'),
  addQuest: (q: QuestInput) => request<QuestInfo>('POST', '/quests', q),
  /** A savings goal's quest (made with the goal: this gives it back), or a new Debt Payoff Quest for a card or loan. */
  addAuto: (kind: 'savings' | 'debt', id: string) => request<QuestInfo>('POST', '/quests/auto', { kind, id }),
  updateQuest: (id: string, q: QuestInput) => request<QuestInfo>('PUT', `/quests/${id}`, q),
  removeQuest: (id: string) => request<void>('DELETE', `/quests/${id}`),
  finish: (id: string) => request<QuestInfo>('POST', `/quests/${id}/finish`),
  reopen: (id: string) => request<QuestInfo>('POST', `/quests/${id}/reopen`),
  addMilestone: (questId: string, m: MilestoneInput) => request<QuestInfo>('POST', `/quests/${questId}/milestones`, m),
  updateMilestone: (id: string, m: MilestoneInput) => request<QuestInfo>('PUT', `/quests/milestones/${id}`, m),
  removeMilestone: (id: string) => request<QuestInfo>('DELETE', `/quests/milestones/${id}`),
  tickMilestone: (id: string) => request<QuestInfo>('POST', `/quests/milestones/${id}/done`),
  untickMilestone: (id: string) => request<QuestInfo>('POST', `/quests/milestones/${id}/undo`),
}

/** "manual": one you made. The rest track themselves: a savings goal, paying off a card or loan, a paycheck's steps. */
export type QuestKind = 'manual' | 'savings' | 'debt' | 'payperiod'
/** `at`: where its line sits on the bar (0–100). `auto`: it ticks itself off. `tasks`: how many lead to it. */
export type MilestoneInfo = { id: string; title: string; due: string | null; done: boolean; doneOn: string | null; auto: boolean; at: number; tasks: number }
export type QuestInfo = {
  id: string
  name: string
  why: string | null
  kind: QuestKind
  startedOn: string
  targetDate: string | null
  done: boolean
  doneOn: string | null
  /** On track or behind (DECISIONS.md 388); "open" when nothing's dated. */
  pace: 'done' | 'onTrack' | 'behind' | 'open'
  paceText: string | null
  percent: number
  /** Where it stands in words: "$412 of $1,000 saved", "3 of 5 tasks done". */
  progress: string | null
  milestones: MilestoneInfo[]
  tasks: Todo[]
  savingsGoalId: string | null
  debtId: string | null
  payDate: string | null
  /** A pay period quest for the check you're on: its steps tick themselves off. */
  current: boolean
  canDelete: boolean
}
export type QuestSuggestion = { kind: 'debt'; id: string; name: string; detail: string }
export type LevelInfo = { level: number; xp: number; levelStartXp: number; nextLevelXp: number; recent: { label: string; points: number; utc: string }[] }
/** `level`: points, kept but not shown for now (DECISIONS.md 420). `suggestions`: cards and loans a Debt Payoff Quest could start from. */
export type QuestsOverview = { level: LevelInfo; quests: QuestInfo[]; suggestions: QuestSuggestion[] }
export type MilestoneInput = { title: string; due: string | null }
export type QuestInput = { name: string; why: string | null; targetDate: string | null; milestones?: MilestoneInput[] }

/** The id inside a task's key ("milestone:<id>", "habit:<id>"), in the "N" form the server accepts. */
export const keyId = (t: LifeTask) => t.key.slice(t.key.indexOf(':') + 1)

// ---- Smooth Pets (DECISIONS.md 340) ----

export type Species = 'cat' | 'dog' | 'snake' | 'other'
export type RepeatKind = 'EveryDays' | 'Weekly' | 'Monthly' | 'Yearly' | 'AfterDone'
export type PlanFit = 'Home' | 'Maybe' | 'Outside' | 'NoHomeDay'

export type CareTemplate = { key: string; name: string; for: string; repeat: RepeatKind; every: number; day: number; month: number; flexEarly: number; flexLate: number }

export type PetInfo = {
  id: string
  name: string
  species: Species
  birthday: string | null
  notes: string | null
  /** The latest weight logged, and when. */
  weightGrams: number | null
  weighedOn: string | null
  lastShed: string | null
  /** Days not to handle him after a feed, as you set it; null means noHandleDefault (DECISIONS.md 364). */
  noHandleDays: number | null
  noHandleDefault: number
  /** The day he can be handled again after his last feed, while that's still to come. */
  noHandleUntil: string | null
  lastFed: string | null
  lastPrey: string | null
  /** Growth (DECISIONS.md 366): shed lengths in inches and weights in grams, oldest first, and every shed day. */
  lengths: PetPoint[]
  weights: PetPoint[]
  sheds: string[]
  /** His feeding guide, smallest first, and its row for him now (DECISIONS.md 365). */
  guide: GuideRowInfo[]
  feeding: FeedingNow | null
  /** A pet shared with you: who shares it, and how (DECISIONS.md 367). Null: yours. */
  owner: PetOwner | null
  /** Your pet: who you share it with. */
  shares: PetShare[] | null
}

export type ShareLevel = 'see' | 'care'
export type PetOwner = { friendId: string; name: string; level: ShareLevel; shareId?: string | null }
export type PetShare = { friendId: string; name: string; level: ShareLevel; status: 'requested' | 'accepted' | 'declined' }
export type PetShareRequestInfo = { shareId: string; friendId: string; from: string; petId: string; petName: string; species: Species; level: ShareLevel }
/** Before a trip: care that can't wait until you're back, and who could cover it (DECISIONS.md 369). */
export type AwayItem = {
  routineId: string
  name: string
  petNames: string[]
  from: string
  to: string
  days: string[]
  carers: { friendId: string; name: string }[]
  assignmentId: string | null
  assignedTo: string | null
}

export type PetPoint = { on: string; value: number }

/** One row of a feeding guide: ages in months, lengths in inches, weights in grams. Any range can be open. */
export type GuideRowInfo = {
  id: string
  ageFrom: number | null
  ageTo: number | null
  lengthFrom: number | null
  lengthTo: number | null
  weightFrom: number | null
  weightTo: number | null
  prey: string
  preyWeight: string | null
  everyFrom: number
  everyTo: number
}
export type GuideRowInput = Omit<GuideRowInfo, 'id'>

/** The guide's row for a pet now. moveUp: "Time to move up to …?", when it's bigger than what he was last fed. */
export type FeedingNow = { rowId: string; byHand: boolean; prey: string; preyWeight: string | null; everyFrom: number; everyTo: number; moveUp: string | null }

/** A history import, before or after it's saved (DECISIONS.md 363). */
export type ImportPreview = {
  tables: { name: string; kind: string; prey: string | null; everyDays: number | null; rows: number }[]
  rows: {
    table: string
    line: number
    on: string | null
    kind: 'feed' | 'shed' | 'weight'
    outcome: 'done' | 'refused'
    prey: string | null
    lengthInches: number | null
    weightGrams: number | null
    notes: string | null
    status: 'new' | 'duplicate' | 'problem'
    note: string | null
  }[]
  new: number
  duplicates: number
  problems: number
  birthday: string | null
  newRoutine: string | null
  saved: boolean
  overview: PetsOverview | null
}

/** When a routine is next planned: on a home day near its ideal day (plan 4.1.1). */
export type CarePlan = {
  ideal: string
  planned: string | null
  windowStart: string
  windowEnd: string
  fit: PlanFit
  daysOutside: number
  daysUntil: number
  /** "Due today", "2 days overdue". */
  label: string
  /** Refused last time: this is another try. */
  retry: boolean
  /** A connection covering it while you're away (DECISIONS.md 369). */
  assignedTo: string | null
  /** On a pet shared with you: it's yours to do. */
  assignedToYou: boolean
  assignmentId: string | null
  /** Its planned day went by without it being done, so it moved to the next open day (DECISIONS.md 401). */
  missed?: string | null
}

export type CareRoutineInfo = {
  id: string
  name: string
  template: string
  repeat: RepeatKind
  every: number
  anchor: string | null
  weekdays: number[]
  day: number
  month: number
  flexEarly: number
  flexLate: number
  petIds: string[]
  lastDone: string | null
  lastRefused: string | null
  next: CarePlan
  /** A feed planned from the pet's feeding guide instead of its schedule: what the guide says. */
  fromGuide: string | null
  /** A routine of a pet shared with you; level 'care' means you can log it. */
  owner: PetOwner | null
}

export type CareLogEntry = {
  id: string
  routineId: string | null
  petId: string | null
  kind: 'care' | 'shed' | 'weight'
  on: string
  outcome: 'done' | 'refused' | 'skipped'
  byYou: boolean
  prey: string | null
  lengthInches: number | null
  weightGrams: number | null
  notes: string | null
  /** A connection who logged it (DECISIONS.md 368). */
  by: string | null
}

export type PetsOverview = {
  today: string
  pets: PetInfo[]
  routines: CareRoutineInfo[]
  log: CareLogEntry[]
  settings: { reportAfter: string; releaseBefore: string }
  templates: CareTemplate[]
  /** Pets people want to share with you. */
  requests: PetShareRequestInfo[]
  /** Your linked people, to share a pet with. */
  connections: { friendId: string; name: string }[]
  away: AwayItem[]
}

export type PetInput = { name: string; species: Species; birthday: string | null; notes: string | null; noHandleDays?: number | null }
export type RoutineInput = {
  name: string
  template: string
  repeat: RepeatKind
  every: number
  anchor: string | null
  weekdays: number[]
  day: number
  month: number
  flexEarly: number
  flexLate: number
  petIds: string[]
  lastDone?: string | null
}
export type LogInput = {
  routineId?: string | null
  petId?: string | null
  kind: 'care' | 'shed' | 'weight'
  on: string
  outcome?: 'done' | 'refused' | 'skipped'
  prey?: string | null
  lengthInches?: number | null
  weightGrams?: number | null
  notes?: string | null
}

/** Every change answers with the whole overview, so the screens show the new plan at once. */
export const petsApi = {
  overview: () => request<PetsOverview>('GET', '/pets'),
  addPet: (p: PetInput) => request<PetsOverview>('POST', '/pets/pets', p),
  updatePet: (id: string, p: PetInput) => request<PetsOverview>('PUT', `/pets/pets/${id}`, p),
  deletePet: (id: string) => request<PetsOverview>('DELETE', `/pets/pets/${id}`),
  addRoutine: (r: RoutineInput) => request<PetsOverview>('POST', '/pets/routines', r),
  updateRoutine: (id: string, r: RoutineInput) => request<PetsOverview>('PUT', `/pets/routines/${id}`, r),
  deleteRoutine: (id: string) => request<PetsOverview>('DELETE', `/pets/routines/${id}`),
  log: (l: LogInput) => request<PetsOverview>('POST', '/pets/log', l),
  deleteLog: (id: string) => request<PetsOverview>('DELETE', `/pets/log/${id}`),
  settings: (reportAfter: string, releaseBefore: string) => request<PetsOverview>('PUT', '/pets/settings', { reportAfter, releaseBefore }),
  /** CSV files, or a zip of them: a preview first, saved with confirm. */
  importHistory: (petId: string, files: File[], confirm: boolean) => {
    const form = new FormData()
    for (const f of files) form.append('files', f)
    form.append('confirm', String(confirm))
    return upload<ImportPreview>(`/pets/pets/${petId}/import`, form)
  },
  addGuideRow: (petId: string, r: GuideRowInput) => request<PetsOverview>('POST', `/pets/pets/${petId}/guide`, r),
  updateGuideRow: (id: string, r: GuideRowInput) => request<PetsOverview>('PUT', `/pets/guide/${id}`, r),
  deleteGuideRow: (id: string) => request<PetsOverview>('DELETE', `/pets/guide/${id}`),
  /** A row picked by hand wins over the one his age and size fit; null goes back to that. */
  pickGuideRow: (petId: string, rowId: string | null) => request<PetsOverview>('PUT', `/pets/pets/${petId}/guide/pick`, { rowId }),
  /** Shares a pet with a linked person, changes how much, or stops (null). */
  sharePet: (petId: string, friendId: string, level: ShareLevel | null) => request<PetsOverview>('PUT', `/pets/pets/${petId}/share`, { friendId, level }),
  answerShare: (shareId: string, accept: boolean) => request<PetsOverview>('POST', `/pets/shared/${shareId}/answer`, { accept }),
  assign: (routineId: string, from: string, to: string, friendId: string) => request<PetsOverview>('POST', '/pets/assign', { routineId, from, to, friendId }),
  unassign: (id: string) => request<PetsOverview>('DELETE', `/pets/assign/${id}`),
  /** Replaces the whole guide. */
  importGuide: (petId: string, file: File) => upload<PetsOverview>(`/pets/pets/${petId}/guide/import`, fileForm(file)),
}

// ---- Smooth Days (DECISIONS.md 370) ----

/** How an event repeats, counted from its first day. */
export type EventRepeat = 'none' | 'daily' | 'weekly' | 'biweekly' | 'monthly' | 'yearly'

/** An event you add in Days. Times are local, with no offset; an all-day one ends on its last day's midnight. */
export type DayEvent = {
  id: string
  title: string
  start: string
  end: string
  allDay: boolean
  place: string | null
  notes: string | null
  repeat: EventRepeat
  repeatUntil: string | null
  /** You're away: pet care plans around it, like a trip. */
  away: boolean
  /** Never shared, even with someone who sees your calendar. */
  private: boolean
}
export type EventInput = Omit<DayEvent, 'id'>

/** Your own events. Everything else Days shows comes from the timeline (lifeApi.timeline). */
export const daysApi = {
  event: (id: string) => request<DayEvent>('GET', `/days/events/${id}`),
  add: (e: EventInput) => request<DayEvent>('POST', '/days/events', e),
  update: (id: string, e: EventInput) => request<DayEvent>('PUT', `/days/events/${id}`, e),
  remove: (id: string) => request<void>('DELETE', `/days/events/${id}`),
  /** The private calendar feed (DECISIONS.md 376). */
  feed: () => request<FeedStatus>('GET', '/days/feed'),
  /** A new link, replacing the old one. Shown once: only its hash is kept. */
  newFeed: () => request<FeedLink>('POST', '/days/feed'),
  feedOff: () => request<void>('DELETE', '/days/feed'),
}
export type FeedStatus = { on: boolean; createdUtc: string | null; lastReadUtc: string | null }
export type FeedLink = { url: string; createdUtc: string }

// ---- Smooth Flights (plan 5.4, L5; DECISIONS.md 390–393) ----

export type AirportInfo = { code: string; lat: number | null; lon: number | null; city: string | null; location?: string | null }
export type FlightLeg = {
  seq: number
  flight: string
  origin: string
  destination: string
  departure: string
  arrival: string
  blockMinutes: number
  deadhead: boolean
  tail: string | null
  turnMinutes: number | null
  aircraft: string | null
  miles: number | null
  /** Where live flight data followed this leg (L7): the plane and the times as flown. */
  flown?: LegFlown | null
  /** The scheduled times as instants: each is local at its own airport in the schedule. */
  departureUtc?: string | null
  arrivalUtc?: string | null
}
/** on: touchdown, before the gate; carrier: the airline it's sold as (DECISIONS.md 465). */
export type LegFlown = {
  id: string
  tail: string | null
  tailFrom: string | null
  out: string | null
  in: string | null
  ron: RonState | null
  aircraft?: string | null
  on?: string | null
  carrier?: string | null
}
export type RonState = 'yes' | 'no'
export type InboundInfo = {
  flight: string | null
  from: string | null
  /** When it lands where your flight leaves from, local there. */
  lands: string | null
  left: boolean
  landed: boolean
  lateMinutes: number | null
  /** From its landing to your posted departure; below zero, it lands after. */
  spareMinutes: number | null
}
export type RonInfo = { state: RonState; source: 'yours' | 'data' | 'guess'; nextFlight: string | null; nextOut: string | null; checklist: string[]; checked: string[] }
export type LegPhase = 'before' | 'out' | 'air' | 'landed' | 'in'
export type LegLive = {
  id: string
  date: string
  flight: string
  origin: string
  destination: string
  departure: string
  arrival: string
  deadhead: boolean
  tail: string | null
  tailSource: 'yours' | 'live' | 'schedule'
  plannedTail: string | null
  tailFrom: string | null
  aircraft: string | null
  expectedOut: string | null
  actualOut: string | null
  actualOff: string | null
  actualOn: string | null
  expectedIn: string | null
  actualIn: string | null
  delayMinutes: number | null
  status: string | null
  cancelled: boolean
  phase: LegPhase
  inbound: InboundInfo | null
  ron: RonInfo | null
  departureUtc: string
  arrivalUtc: string
  /** L8: the partner (UA unless you changed it), whether wifi is expected, the block and the four times. */
  carrier: string
  carrierName: string
  wifi: boolean | null
  blockMinutes: number | null
  times: LegTimes
  /** The gates and terminals at each end, as the flight data last had them (L13). */
  gate?: string | null
  terminal?: string | null
  arrivalGate?: string | null
  arrivalTerminal?: string | null
  /** Holding you entered (L13): unscheduled ground time over 30 minutes with passengers on board. */
  holdingMinutes?: number | null
  /** A personal flight you're riding on (L13). */
  personal?: boolean
  /** Each end's IANA time zone, for its local times, and the great-circle miles (L13). */
  originZone?: string | null
  destinationZone?: string | null
  miles?: number | null
  /** The scheduled arrival; arrivalUtc is the latest known one. */
  postedArrivalUtc?: string | null
  /** Not on your schedule: looked up, tracked or added from Flight Search. */
  watch?: LegWatchKind | null
}
export type TimeKind = 'actual' | 'expected' | 'posted'
export type LegTimes = { out: string; outKind: TimeKind; off: string | null; offKind: TimeKind | null; on: string | null; onKind: TimeKind | null; in: string; inKind: TimeKind }
export type Rating = 'smooth' | 'light' | 'moderate' | 'severe'
export type AirportWeather = {
  airport: string
  now: string | null
  category: string | null
  observedUtc: string | null
  raw: string | null
  forecast: string | null
  forecastForUtc: string | null
  rawForecast: string | null
  /** The flight rules now (L13); no longer shown (DECISIONS.md 474). */
  rules?: 'VFR' | 'MVFR' | 'IFR' | 'LIFR' | null
  /** The airport's operations now, from the FAA (DECISIONS.md 474). */
  ops?: AirportOps | null
}
/** "ok" (on time, green), "delay" (yellow) or "stop" (a ground stop or closed, red), in a few words, and why. */
export type AirportOps = { level: 'ok' | 'delay' | 'stop'; text: string; reason?: string | null }
export type WeatherAreaInfo = { id: string; kind: string; hazard: string; rating: Rating; levels: string | null; untilUtc: string | null; text: string; area: [number, number][]; onRoute: boolean }
export type RideReport = { lat: number; lon: number; rating: Rating; level: string | null; aircraft: string | null; seenUtc: string; raw: string; onRoute: boolean }
export type LegWeather = { airports: AirportWeather[]; turbulence: Rating; summary: string; areas: WeatherAreaInfo[]; reports: RideReport[]; fetchedUtc: string }
/** A leg's taxi, climb and descent minutes (DECISIONS.md 471), and where they come from in a sentence. */
export type Timing = { taxiOut: number; climb: number; descent: number; taxiIn: number; why?: string | null }
/**
 * The altitude graph (L13): the planned profile with the ride at each slice, turbulence areas and pilot reports at their
 * levels along the route (along is 0 at takeoff, 1 at landing), the ride estimate and what it's from, and the live line.
 */
export type RideProfile = {
  cruiseFeet: number
  cruiseFiled: boolean
  /** edr: the estimated turbulence there (DECISIONS.md 470). */
  slices: { along: number; feet: number; rating: Rating; edr?: number }[]
  bands: { from: number; to: number; lowFeet: number; highFeet: number; rating: Rating; text: string }[]
  points: { along: number; feet: number; rating: Rating; text: string; seenUtc?: string | null }[]
  rating: Rating
  why: string
  offUtc: string
  onUtc: string
  track: { utc: string; feet: number }[]
  /** The ride where the plane is right now, while it flies (DECISIONS.md 470). */
  now?: { along: number; feet: number; rating: Rating; edr: number } | null
}
/** route: the filed route's waypoints, [lat, lon] from takeoff to landing, once it's filed. */
export type Briefing = { flight: NextFlight; weather: LegWeather | null; timing: Timing; savedUtc: string; profile?: RideProfile | null; route?: [number, number][] | null }
export type PhaseSettings = {
  carriers: { flight: string; carrier: string; name: string }[]
  choices: { code: string; name: string }[]
  timing: Timing
}
export type AirportConditions = { airport: string; weather: string | null; wind: string | null; clouds: string | null; raw: string | null; observed: string | null; delay: string | null }
export type FlightDataStatus = { state: 'on' | 'off' | 'nocode' | 'capped'; note: string; usedCents: number; capDollars: number }
export type NextFlight = {
  leg: LegLive | null
  later: LegLive[]
  from: AirportInfo | null
  to: AirportInfo | null
  inboundFrom: AirportInfo | null
  conditions: AirportConditions[]
  data: FlightDataStatus
}
export type PlanePosition = {
  lat: number
  lon: number
  altitudeFeet: number | null
  speedKnots: number | null
  track: number | null
  seenUtc: string
  onGround: boolean
  /** trail: nothing sees it now, so where the trail last had it. */
  source: 'feed' | 'service' | 'trail'
  /** Feet a minute, up or (below zero) down. */
  climbFpm?: number | null
  /** The leg's phase after what the feed saw (L13): a takeoff or landing it saw shows here first. */
  phase?: LegLive['phase']
  /** Where your flight has flown (L13). */
  trail?: { utc: string; lat: number; lon: number; feet: number }[]
}
export type LiveSettings = { operatorCode: string | null; ronChecklist: string[]; ronAfterHour: number; data: FlightDataStatus }
/** night: the night it starts (a 24+ hour overnight runs on to the next report); vanUtc: the van time you typed. */
export type OvernightRef = { id: string; airport: string; city: string | null; hotel: string | null; layoverMinutes: number | null; night?: string | null; vanUtc?: string | null }
export type TripDay = {
  date: string
  report: string
  release: string
  dutyMinutes: number
  blockMinutes: number
  creditMinutes: number
  legs: FlightLeg[]
  overnight: OvernightRef | null
  /** A day at the hotel on a 24+ hour overnight, printed for its pay (DECISIONS.md 439): shown as part of the overnight. */
  hotelDay?: boolean
  /** Report where the first flight leaves and release where the last lands, as instants. */
  reportUtc?: string | null
  releaseUtc?: string | null
}
export type TripStatus = 'upcoming' | 'now' | 'done'
export type TripSummary = {
  year: number
  month: number
  key: string
  code: string
  report: string
  end: string
  firstDay: string
  lastDay: string
  days: number
  legs: number
  overnights: string[]
  creditMinutes: number
  status: TripStatus
  dropped: boolean
  /** The fleet codes you work on it, in order (L13 My Trips); deadheads left out. */
  aircraft?: string[]
}
/** A friend's trip as their "trips" share shows it (L13): its days, report and release. */
/** One of a friend's flights, when they share "Your flights" (L13): live status from their own flight data. */
export type FriendLeg = {
  date: string
  flight: string
  origin: string
  destination: string
  departure: string
  arrival: string
  deadhead: boolean
  phase: LegPhase | null
  delayMinutes: number | null
  expectedIn: string | null
  cancelled: boolean
  /** The airline it's sold as, for its code (DECISIONS.md 465). */
  carrier?: string
  /** Their watched leg, for its read-only page, when their live data follows it. */
  id?: string | null
}
export type FriendTrip = {
  key: string
  firstDay: string
  lastDay: string
  report: string
  end: string
  days: number
  status: 'upcoming' | 'now'
  legs?: FriendLeg[] | null
  /** The city they're in tonight, on a layover. */
  overnight?: string | null
}
/** solo: their flights that aren't part of a work trip, when they share their flights. */
export type FriendTrips = { friendId: string; name: string; trips: FriendTrip[]; flights?: boolean; following?: boolean; solo?: FriendLeg[] | null }
/** A personal flight (L13): never in pay or work stats. legId is its live row, the flight page a tap opens. */
export type PersonalFlight = {
  id: string
  date: string
  ident: string
  origin: string
  destination: string
  departure: string
  arrival: string
  note: string | null
  miles: number | null
  legId: string
}
export type FoundFlight = { id: string; flight: string; origin: string; destination: string; date: string; departure: string; arrival: string }
export type FlightSearchResult = { flights: FoundFlight[] }
/** A flight that isn't on your schedule: looked up ("search"), tracked ("track") or added to your flights from a search ("added"). */
export type LegWatchKind = 'search' | 'track' | 'added'
export type PersonalFlightInput = { date: string; ident: string; origin: string; destination: string; departure: string; arrival: string; note: string | null }
export type FlightLookup = { origin: string; destination: string; departure: string; arrival: string }
/** Your review of someone on one trip (L6). Tags and notes are sealed on the server; only you see them. */
export type CrewReview = {
  year: number
  month: number
  key: string
  code: string
  firstDay: string | null
  tags: string[]
  notes: string | null
  rating: number | null
  skipped: boolean
}
export type TripCrewMember = {
  id: string
  name: string
  position: string
  legs: string
  tripsTogether: number
  /** Your review of them on this trip. */
  review: CrewReview | null
  /** Your latest review of them from an earlier trip. */
  past: CrewReview | null
}
export type TripPayInfo = {
  creditCents: number
  overtimeCents: number
  boardingCents: number
  perDiemCents: number
  totalCents: number
  tafbMinutes: number
  perDiemCentsPerHour: number
  /** The trip's pay after taxes (DECISIONS.md 405). */
  afterTaxCents: number
  /** Set while there's no withholding model from pay stubs: after taxes is this percent of the total. */
  flatNetPercent: number | null
  /** Worked out from what flew (L13): scheduledTotalCents is what it was before. */
  live?: boolean
  scheduledTotalCents?: number
  holdingCents?: number
  creditMinutes?: number
}
export type TripInfo = {
  trip: TripSummary
  blockMinutes: number
  tafbMinutes: number
  days: TripDay[]
  crew: TripCrewMember[]
  pay: TripPayInfo | null
  airports: AirportInfo[]
}
export type TripMonth = { year: number; month: number; trips: TripSummary[] }
/**
 * The Now section (L13): off (no trip today), commute (a trip starts today, before report), work (on duty), layover
 * (released at an overnight) or done (the trip's last release, for 12 hours).
 */
export type NowState = 'off' | 'commute' | 'work' | 'layover' | 'done'
export type NowNight = {
  night: string
  overnightId: string
  airport: string
  city: string | null
  hotel: string | null
  /** What the hotel has, short: "Free breakfast", "Gym" (DECISIONS.md 462). */
  amenities: string[]
  rating: number | null
  notes: string | null
  hotelPhone: string | null
  /** hotel or third (DECISIONS.md 462). */
  shuttleBy: string | null
  shuttleName: string | null
  shuttlePhone: string | null
  lat: number | null
  lon: number | null
  where: AirportInfo
  report: string
  reportUtc: string
  vanUtc: string | null
  suggestedVanUtc: string
  suggestedFromLastStay: boolean
}
export type NowDone = { flights: number; blockMinutes: number; creditMinutes: number; tafbMinutes: number; nights: number; totalCents: number | null; afterTaxCents: number | null; flatNetPercent: number | null }
export type NowInfo = {
  state: NowState
  trip: TripSummary | null
  day: TripDay | null
  minutesToReport: number | null
  leaveBy: string | null
  commute: CommutePlan | null
  night: NowNight | null
  done: NowDone | null
  reportUtc: string | null
  /** The trip's progress line, left to right (DECISIONS.md 465). */
  steps?: TripStep[] | null
  /** With commute: out to the trip, or home after its last flight. */
  commuteLeg?: 'out' | 'home' | null
}
export type TripStep = { kind: 'commute' | 'flight' | 'overnight'; label: string; startUtc: string; endUtc: string; done: boolean }
/** A friend's card (DECISIONS.md 465): their trip now (flight, overnight, summary; "trip" without their flights) or a flight of theirs. */
export type FriendNow = {
  friendId: string
  name: string
  kind: 'trip' | 'flight'
  state: 'flight' | 'overnight' | 'summary' | 'trip'
  firstDay: string
  lastDay: string
  aircraft: string | null
  steps: TripStep[]
  leg: LegLive | null
  overnightCity: string | null
  nextFlightUtc: string | null
  nextFlight: string | null
  done: { flights: number; blockMinutes: number; tafbMinutes: number; nights: number } | null
  endUtc: string | null
}
export type NowCards = { flights: LegLive[]; friends: FriendNow[]; tracked: LegLive[] }
export type FlightsHome = {
  hasSchedule: boolean
  now: TripSummary | null
  today: TripDay | null
  next: TripSummary | null
  minutesToReport: number | null
  leaveBy: string | null
  leaveMinutes: number | null
  overnights: number
  crew: number
  /** With your station set, the train that gets you to the next trip (L10). */
  commute: CommutePlan | null
}
/** A train on your commute. status is "On time", "6 min late" or "2 min early" when the live feed has it. */
export type CommuteTrain = {
  route: string
  headsign: string | null
  from: string
  to: string
  departs: string
  arrives: string
  scheduledDeparts: string
  status: string | null
  live: boolean
}
export type CommuteOut = { date: string; leaveBy: string; train: CommuteTrain; backup: CommuteTrain | null; arriveBy: string; report: string; change: string | null }
export type CommuteHome = { date: string; release: string; train: CommuteTrain; home: string }
export type CommutePlan = { station: string; airport: string; out: CommuteOut | null; home: CommuteHome | null; note: string | null }
export type CommuteSettings = {
  stationId: string | null
  stationName: string | null
  /** Leave home this long before the train. */
  minutesToStation: number
  /** The train gets to the airport this long before report. */
  minutesBeforeReport: number
  /** From release to the train home. */
  minutesAfterRelease: number
  showBackup: boolean
  stations: { id: string; name: string }[]
  agency: string
  airportName: string | null
  scheduleFetchedUtc: string | null
  scheduleUntil: string | null
}
export type CommuteSettingsRequest = Pick<CommuteSettings, 'stationId' | 'minutesToStation' | 'minutesBeforeReport' | 'minutesAfterRelease' | 'showBackup'>
export type CrewListItem = { id: string; name: string; positions: string; trips: number; last: string | null; next: string | null; tags: string[]; rating: number | null }
export type CrewTrip = { year: number; month: number; key: string; code: string; firstDay: string; lastDay: string; position: string; legs: string; review: CrewReview | null }
export type CrewReviewPage = { trip: TripSummary; people: TripCrewMember[]; done: number; quickTags: string[] }
export type CrewReviewInput = { tags: string[]; notes: string | null; rating: number | null; skipped: boolean }
export type CrewDetail = { id: string; name: string; trips: CrewTrip[] }
export type OvernightListItem = { id: string; airport: string; city: string | null; hotel: string | null; nights: number; last: string | null; next: string | null; places: number }
export type OvernightPlace = { id: string; name: string; notes: string | null; lat: number | null; lon: number | null }
/**
 * What you keep about a hotel (DECISIONS.md 462), every field optional. breakfast: free, paid or none (with its times
 * and rating); shuttleBy: hotel or third (a company, with shuttleName and shuttlePhone); microwave: room, hotel
 * (microwaveWhere says where) or none; fridge: room or none; gym (with gymEquipment) and pool: yes or none.
 */
export type HotelFields = {
  rating: number | null
  hotelPhone: string | null
  breakfast: string | null
  breakfastTimes: string | null
  breakfastRating: number | null
  shuttleBy: string | null
  shuttleName: string | null
  shuttlePhone: string | null
  microwave: string | null
  microwaveWhere: string | null
  fridge: string | null
  gym: string | null
  gymEquipment: string | null
  pool: string | null
  notes: string | null
  lat: number | null
  lon: number | null
}
export type OvernightInfo = HotelFields & {
  id: string
  airport: string
  city: string | null
  hotel: string | null
  where: AirportInfo
  places: OvernightPlace[]
}
/** The whole hotel: a field left null is cleared. */
export type OvernightInput = HotelFields
export type PlaceInput = { name: string; notes: string | null; lat: number | null; lon: number | null }
export type StatsRange = 'month' | 'year' | '12m' | 'all'
export type StatCount = { label: string; count: number }
export type AirportVisit = { code: string; city: string | null; lat: number | null; lon: number | null; visits: number; first: string; last: string }
export type RouteStat = { from: string; to: string; times: number; miles: number | null }
export type MonthStat = { year: number; month: number; flights: number; blockMinutes: number; creditMinutes: number; dutyDays: number; daysAway: number }
export type FlightRef = { flight: string; origin: string; destination: string; date: string; blockMinutes: number; miles: number }
export type FlightStats = {
  range: StatsRange
  from: string | null
  to: string
  trips: number
  flights: number
  deadheads: number
  blockMinutes: number
  creditMinutes: number
  dutyDays: number
  daysAway: number
  miles: number
  months: MonthStat[]
  aircraft: StatCount[]
  tails: StatCount[]
  airports: AirportVisit[]
  overnightCities: StatCount[]
  overnightHotels: StatCount[]
  routes: RouteStat[]
  longest: FlightRef | null
  shortest: FlightRef | null
  longestDuty: { date: string; dutyMinutes: number; code: string } | null
  crew: StatCount[]
  /** Your personal flights in the range (L13), kept apart from work. */
  personal?: { flights: number; miles: number } | null
}

/** A trip's crew review page (L6). */
export const reviewHref = (t: { year: number; month: number; key: string }) =>
  `#/flights/review/${t.year}-${String(t.month).padStart(2, '0')}/${encodeURIComponent(t.key)}`

/** A trip's page: its month and its key (which has spaces and a slash, so it's encoded). */
export const tripHref = (t: { year: number; month: number; key: string }) =>
  `#/flights/trip/${t.year}-${String(t.month).padStart(2, '0')}/${encodeURIComponent(t.key)}`

export const flightsApi = {
  home: () => request<FlightsHome>('GET', '/flights'),
  settings: (leaveMinutes: number | null) => request<void>('PUT', '/flights/settings', { leaveMinutes }),
  trips: () => request<TripMonth[]>('GET', '/flights/trips'),
  /** Flight Search (DECISIONS.md 455): any flight by its airline code, number and date. */
  searchFlights: (carrier: string, number: string, date: string) => request<FlightSearchResult>('POST', '/flights/search', { carrier, number, date }),
  /** Add a looked-up flight to your flights ("add"), take it out ("remove"), "track" or "untrack" it. */
  watchFlight: (id: string, action: 'add' | 'remove' | 'track' | 'untrack') => request<void>('PUT', `/flights/legs/${id}/watch`, { action }),
  /** The flight a leg's plane is on now, else its next one. */
  planeFlight: (id: string) => request<{ id: string | null }>('GET', `/flights/legs/${id}/plane`),
  tracked: () => request<LegLive[]>('GET', '/flights/tracked'),
  pinOvernight: (id: string, lat: number, lon: number) => request<void>('PUT', `/flights/overnights/${id}/pin`, { lat, lon }),
  friends: () => request<FriendTrips[]>('GET', '/flights/friends'),
  follow: (friendId: string, on: boolean) => request<void>('PUT', `/flights/friends/${friendId}/follow`, { on }),
  personal: () => request<PersonalFlight[]>('GET', '/flights/personal'),
  lookupFlight: (flight: string, date: string) => request<FlightLookup[]>('GET', `/flights/personal/lookup?flight=${encodeURIComponent(flight)}&date=${date}`),
  addPersonal: (f: PersonalFlightInput) => request<PersonalFlight>('POST', '/flights/personal', f),
  now: () => request<NowInfo>('GET', '/flights/now'),
  /** Tonight's van time (L13); null clears it. */
  saveVan: (night: string, vanUtc: string | null) => request<void>('PUT', '/flights/van', { night, vanUtc }),
  commute: () => request<CommuteSettings>('GET', '/flights/commute'),
  saveCommute: (s: CommuteSettingsRequest) => request<void>('PUT', '/flights/commute', s),
  /** A trip's commute; nothing when you haven't picked a station or the trip doesn't start or end at the airport. */
  tripCommute: (year: number, month: number, key: string) =>
    request<CommutePlan | undefined>('GET', `/flights/commute/trip?year=${year}&month=${month}&key=${encodeURIComponent(key)}`),
  trip: (year: number, month: number, key: string) => request<TripInfo>('GET', `/flights/trip?year=${year}&month=${month}&key=${encodeURIComponent(key)}`),
  /** Sets the trip's aircraft on every leg you work (L13), in place of the schedule's or the CSV's. */
  tripAircraft: (year: number, month: number, key: string, type: string) =>
    request<void>('PUT', `/flights/trip/aircraft?year=${year}&month=${month}&key=${encodeURIComponent(key)}`, { type }),
  crew: () => request<CrewListItem[]>('GET', '/flights/crew'),
  crewMember: (id: string) => request<CrewDetail>('GET', `/flights/crew/${id}`),
  mergeCrew: (id: string, otherId: string) => request<CrewDetail>('POST', `/flights/crew/${id}/merge`, { otherId }),
  review: (year: number, month: number, key: string) => request<CrewReviewPage>('GET', `/flights/review?year=${year}&month=${month}&key=${encodeURIComponent(key)}`),
  /** Saves a review; an empty one clears it (no content back). */
  saveReview: (t: { year: number; month: number; key: string }, crewMemberId: string, r: CrewReviewInput) =>
    request<CrewReview | undefined>('PUT', '/flights/reviews', { year: t.year, month: t.month, key: t.key, crewMemberId, ...r }),
  skipRest: (t: { year: number; month: number; key: string }) => request<void>('POST', '/flights/review/skip', { year: t.year, month: t.month, key: t.key }),
  overnights: () => request<OvernightListItem[]>('GET', '/flights/overnights'),
  overnight: (id: string) => request<OvernightInfo>('GET', `/flights/overnights/${id}`),
  updateOvernight: (id: string, o: OvernightInput) => request<OvernightInfo>('PUT', `/flights/overnights/${id}`, o),
  addPlace: (overnightId: string, p: PlaceInput) => request<OvernightPlace>('POST', `/flights/overnights/${overnightId}/places`, p),
  updatePlace: (id: string, p: PlaceInput) => request<OvernightPlace>('PUT', `/flights/places/${id}`, p),
  removePlace: (id: string) => request<void>('DELETE', `/flights/places/${id}`),
  stats: (range: StatsRange) => request<FlightStats>('GET', `/flights/stats?range=${range}`),
  next: () => request<NextFlight>('GET', '/flights/next'),
  leg: (id: string) => request<NextFlight>('GET', `/flights/legs/${id}`),
  /** Undefined when nothing can see the plane right now. */
  position: (id: string) => request<PlanePosition | undefined>('GET', `/flights/legs/${id}/position`),
  setTail: (id: string, tail: string | null) => request<void>('PUT', `/flights/legs/${id}/tail`, { tail }),
  setRon: (id: string, mark: 'yes' | 'no' | null) => request<void>('PUT', `/flights/legs/${id}/ron`, { mark }),
  setHolding: (id: string, minutes: number | null) => request<void>('PUT', `/flights/legs/${id}/holding`, { minutes }),
  setChecked: (id: string, checked: string[]) => request<void>('PUT', `/flights/legs/${id}/checklist`, { checked }),
  liveSettings: () => request<LiveSettings>('GET', '/flights/live-settings'),
  saveLiveSettings: (s: { operatorCode: string | null; ronChecklist: string[] }) => request<void>('PUT', '/flights/live-settings', s),
  briefing: (id: string) => request<Briefing>('GET', `/flights/legs/${id}/briefing`),
  friendBriefing: (friendId: string, id: string) => request<Briefing>('GET', `/flights/friends/${friendId}/legs/${id}/briefing`),
  friendPosition: (friendId: string, id: string) => request<PlanePosition | undefined>('GET', `/flights/friends/${friendId}/legs/${id}/position`),
  nowCards: () => request<NowCards>('GET', '/flights/now-cards'),
  weather: (id: string) => request<LegWeather>('GET', `/flights/legs/${id}/weather`),
  setCarrier: (flight: string, carrier: string | null) => request<void>('PUT', '/flights/carriers', { flight, carrier }),
  phaseSettings: () => request<PhaseSettings>('GET', '/flights/phase-settings'),
  savePhaseSettings: (t: { taxiOut: number; taxiIn: number }) => request<void>('PUT', '/flights/phase-settings', t),
}
