import type { CashOverview, CashReconcileResult, ReconcileCashInput } from '../types/cash'
import { apiRequest } from './client'

export function fetchCashOverview(month?: string): Promise<CashOverview> {
  const query = month ? `?month=${encodeURIComponent(month)}` : ''
  return apiRequest<CashOverview>(`/api/ledger/cash${query}`)
}

export function reconcileCash(input: ReconcileCashInput): Promise<CashReconcileResult> {
  return apiRequest<CashReconcileResult>('/api/ledger/cash/reconcile', {
    method: 'POST',
    body: JSON.stringify(input)
  })
}
