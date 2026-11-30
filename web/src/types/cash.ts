import type { EntrySource } from './entry'

export type CashActivityType = 'daily' | 'assetTransfer' | 'adjustment'
export type LinkedAssetType = 'providentFund' | 'fund' | 'gold' | 'stock'

export interface CashActivity {
  id: string
  type: CashActivityType
  title: string
  note: string | null
  amount: number
  businessDate: string
  source: EntrySource | null
  assetType: LinkedAssetType | null
  previousBalance?: number | null
  newBalance?: number | null
}

export interface CashPlannedOutflow {
  activePlanCount: number
  next7DaysAmount: number
  next7DaysCount: number
  monthRemainingAmount: number
  monthRemainingCount: number
  manualActionAmount?: number
  manualActionCount?: number
  overduePendingAmount?: number
  overduePendingCount?: number
}

export interface CashOverview {
  version: number
  balance: number
  asOfDate: string
  from: string
  to: string
  openingBalance?: number | null
  inflow: number
  outflow: number
  adjustmentTotal: number
  netChange?: number | null
  activities: CashActivity[]
  ledgerStartDate?: string
  cashCoverageStartDate?: string | null
  hasOpeningCoverage?: boolean
  dailyInflow?: number
  dailyOutflow?: number
  dailyNet?: number
  assetTransferInflow?: number
  assetTransferOutflow?: number
  assetTransferNet?: number
  upcomingSip?: CashPlannedOutflow | null
}

export interface CashAdjustment {
  id: string
  businessDate: string
  previousBalance: number
  newBalance: number
  difference: number
  reason: string
  createdAt: string
}

export interface CashReconcileResult {
  isBalanced: boolean
  difference: number
  cashBalance: number
  adjustment: CashAdjustment | null
}

export interface ReconcileCashInput {
  requestId: string
  expectedVersion: number
  actualBalance: number
  reason: string
}
