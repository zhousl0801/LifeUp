import Decimal from 'decimal.js'
import { computed, reactive, ref, shallowRef, type Ref } from 'vue'
import { ApiError } from '../api/client'
import { arriveGoldSell, buyGold, saveGoldHolding, sellGold } from '../api/gold'
import type {
  BuyGoldInput, GoldMutationResult, GoldOverview, GoldSellArrivalInput,
  PendingGoldArrival, SaveGoldHoldingInput, SellGoldInput
} from '../types/gold'
import {
  MaximumAmount, formatQuantity, parseAmount, parseNonNegativeQuantity, parsePrice, parseQuantity, parseUnitPrice
} from '../utils/format'
import {
  effectiveGoldQuote, goldHoldingCost, goldHoldingSnapshot, goldSellProfit, type GoldHoldingSnapshot
} from '../utils/goldPresentation'
import { createRequestId } from '../utils/request'
import { toast } from './useMessage'
import { useUnsavedSheet } from './useUnsavedSheet'

export type GoldSheetKind = 'buy' | 'sell' | 'sellArrival' | 'holding' | 'detail'

type SaveAttempt =
  | { kind: 'buy'; payload: BuyGoldInput }
  | { kind: 'sell'; payload: SellGoldInput }
  | { kind: 'sellArrival'; pendingTransactionId: string; payload: GoldSellArrivalInput }
  | { kind: 'holding'; payload: SaveGoldHoldingInput }

type InputField = 'grams' | 'costPrice' | 'quote' | 'netAmount' | 'note' | 'amount'
type SaveGate = 'reloadHolding' | 'reviewHolding' | 'requestConflict'

function sendAttempt(attempt: SaveAttempt): Promise<GoldMutationResult> {
  switch (attempt.kind) {
    case 'buy': return buyGold(attempt.payload)
    case 'sell': return sellGold(attempt.payload)
    case 'sellArrival': return arriveGoldSell(attempt.pendingTransactionId, attempt.payload)
    case 'holding': return saveGoldHolding(attempt.payload)
  }
}

export function useGoldTrade(
  overview: Readonly<Ref<GoldOverview | null>>,
  amountsMasked: Readonly<Ref<boolean>>,
  today: string,
  readFreshOverview: () => Promise<GoldOverview>,
  onSaved: (kind: SaveAttempt['kind']) => Promise<void>
) {
  const sheet = ref<GoldSheetKind | null>(null)
  const isSaving = ref(false)
  const session = ref(0)
  const pendingAttempt = shallowRef<SaveAttempt | null>(null)
  const hasPendingAttempt = computed(() => pendingAttempt.value !== null)
  const saveGate = ref<SaveGate | null>(null)
  const serverError = ref('')
  const holdingSnapshot = shallowRef<GoldHoldingSnapshot | null>(null)
  const arrivalSnapshot = shallowRef<PendingGoldArrival | null>(null)
  const sellQuoteWasPublic = ref(false)
  const form = reactive({
    grams: '', amount: '', netAmount: '', costPrice: '', quote: '', note: '', businessDate: today
  })
  const autoPrefilled = reactive(new Set<InputField>())

  const { discardOpen, requestClose, resolveDiscard, updateDefault } = useUnsavedSheet(
    () => String(session.value),
    () => sheet.value !== null && sheet.value !== 'detail',
    () => isSaving.value,
    () => ({ ...form, pendingAttempt: pendingAttempt.value !== null }),
    () => { sheet.value = null }
  )

  const quote = computed(() => effectiveGoldQuote(overview.value))
  const selectedPendingArrival = computed(() =>
    overview.value?.pendingArrivals.find(pending => pending.transactionId === arrivalSnapshot.value?.transactionId) ?? null
  )
  const confirmationRequired = computed(() =>
    selectedPendingArrival.value !== null && selectedPendingArrival.value.amount !== arrivalSnapshot.value?.amount
  )
  const fieldsDisabled = computed(() =>
    isSaving.value || pendingAttempt.value !== null || saveGate.value === 'requestConflict'
  )

  const tradeGrams = computed(() => parseQuantity(form.grams))
  const buyAmount = computed(() => parseAmount(form.amount))
  const buyUnitPrice = computed(() => tradeGrams.value && buyAmount.value
    ? new Decimal(buyAmount.value).div(tradeGrams.value).toDecimalPlaces(4, Decimal.ROUND_HALF_UP).toNumber()
    : null
  )
  const affordableGrams = computed(() => overview.value && quote.value && !amountsMasked.value
    ? new Decimal(overview.value.cashBalance).div(quote.value.price).toDecimalPlaces(4, Decimal.ROUND_DOWN).toNumber()
    : null
  )
  const sellQuote = computed(() => parsePrice(visibleInput('quote')))
  const sellProceeds = computed(() => tradeGrams.value !== null && sellQuote.value !== null
    ? new Decimal(tradeGrams.value).times(sellQuote.value).toDecimalPlaces(2, Decimal.ROUND_HALF_UP).toNumber()
    : null
  )
  const sellProfit = computed(() => {
    const data = overview.value
    const grams = tradeGrams.value
    const proceeds = sellProceeds.value
    if (!data || grams === null || grams > data.grams || proceeds === null || proceeds <= 0 || proceeds > MaximumAmount) {
      return null
    }
    return goldSellProfit(proceeds, grams, data)
  })
  const holdingGrams = computed(() => parseNonNegativeQuantity(form.grams))
  const holdingCost = computed(() => {
    const grams = holdingGrams.value
    const unitCost = parseUnitPrice(form.costPrice)
    const snapshot = holdingSnapshot.value
    if (grams === null || !snapshot) return null
    if (grams === 0) return 0
    return unitCost === null ? null : goldHoldingCost(grams, unitCost, snapshot)
  })

  const validationError = computed(() => {
    const data = overview.value
    if (!data) return '请先加载贵金属数据。'

    switch (sheet.value) {
      case 'buy':
        if (tradeGrams.value === null) return '请输入大于 0 且不超过 100 万的买入克数，最多四位小数。'
        if (!buyAmount.value) return '请输入大于 0 且不超过 10 亿元的实际扣款金额，最多两位小数。'
        if (buyAmount.value > data.cashBalance) return '实际扣款金额超过可用现金。'
        if (!quote.value && (!buyUnitPrice.value || buyUnitPrice.value > MaximumAmount)) {
          return '折合单价须大于 0 且不超过 10 亿元。'
        }
        return ''
      case 'sell':
        if (tradeGrams.value === null) return '请输入有效的卖出克数。'
        if (tradeGrams.value > data.grams) {
          return amountsMasked.value
            ? '卖出克数超过当前可卖持仓'
            : `卖出克数超过当前可卖持仓，最多 ${formatQuantity(data.grams)} 克。`
        }
        if (sellProceeds.value === null) return '请输入有效的金估值报价。'
        if (sellProceeds.value <= 0 || sellProceeds.value > MaximumAmount) {
          return '预计到账金额须大于 0 且不超过 10 亿元。'
        }
        return ''
      case 'sellArrival': {
        const pending = selectedPendingArrival.value
        if (!pending) return '卖出待到账记录已不存在，请核对交易记录。'
        if (confirmationRequired.value) return '待到账金额已变化，请确认最新金额。'
        if (pending.amount <= 0 || parseAmount(form.netAmount) !== pending.amount) return '到账金额必须与待到账金额一致。'
        if (form.businessDate < pending.businessDate) return '到账日期不能早于卖出日期。'
        return ''
      }
      case 'holding':
        if (holdingCost.value === null) return '请填写有效的克数和成本均价。'
        if (holdingCost.value > MaximumAmount) return '持仓成本合计不能超过 10 亿元。'
        return quote.value ? '' : '行情暂不可用，请获取报价后再保存。'
      default:
        return '请先选择交易操作。'
    }
  })
  const canSubmit = computed(() => !isSaving.value && saveGate.value === null
    && (pendingAttempt.value !== null || validationError.value === ''))

  const displayedError = computed(() => {
    if (saveGate.value === 'requestConflict') return '该请求已有关联记录，请核对原记录。'
    if (saveGate.value === 'reloadHolding') return '持仓已变化，最新数据加载失败，请重新加载。'
    if (saveGate.value === 'reviewHolding') return '已加载最新持仓，请重新核对后保存。'
    if (pendingAttempt.value) return '暂时无法确认保存结果，请重试原请求。'
    if (serverError.value) {
      return amountsMasked.value ? '保存失败，请检查填写内容并核对交易记录。' : serverError.value
    }
    switch (sheet.value) {
      case 'buy': return form.grams && form.amount ? validationError.value : ''
      case 'sell': return form.grams && (form.quote || (tradeGrams.value ?? 0) > (overview.value?.grams ?? 0))
        ? validationError.value : ''
      case 'holding': {
        if (!quote.value) return validationError.value
        const invalidGrams = form.grams !== '' && holdingGrams.value === null
        const invalidCostPrice = form.costPrice !== '' && parseUnitPrice(form.costPrice) === null
        const bothEntered = form.grams !== '' && form.costPrice !== ''
        return invalidGrams || invalidCostPrice || bothEntered ? validationError.value : ''
      }
      default: return validationError.value
    }
  })

  function isHiddenPrefill(field: InputField): boolean {
    return amountsMasked.value && form[field] !== '' && autoPrefilled.has(field) && (field !== 'quote' || !sellQuoteWasPublic.value)
  }

  function visibleInput(field: InputField): string {
    return isHiddenPrefill(field) ? '' : form[field]
  }

  function editField(field: InputField, value: string): void {
    if (fieldsDisabled.value || (field === 'netAmount' && isHiddenPrefill(field))) return
    autoPrefilled.delete(field)
    form[field] = value
    serverError.value = ''
  }

  function prefill(field: InputField, value: string): void {
    form[field] = value
    autoPrefilled.add(field)
  }

  function setHoldingSnapshot(data: GoldOverview, rebase = false): void {
    const snapshot = goldHoldingSnapshot(data)
    holdingSnapshot.value = snapshot
    const values = { grams: String(snapshot.grams), costPrice: snapshot.unitCost }
    for (const field of ['grams', 'costPrice'] as const) {
      if (rebase && !autoPrefilled.has(field)) continue
      prefill(field, values[field])
      if (rebase) updateDefault(field, values[field])
    }
  }

  function openSheet(kind: GoldSheetKind, pending?: PendingGoldArrival): void {
    Object.assign(form, { grams: '', amount: '', netAmount: '', costPrice: '', quote: '', note: '', businessDate: today })
    autoPrefilled.clear()
    pendingAttempt.value = null
    saveGate.value = null
    serverError.value = ''
    arrivalSnapshot.value = pending ? { ...pending } : null
    holdingSnapshot.value = null
    const data = overview.value
    const currentQuote = quote.value
    if (kind === 'sell' && currentQuote) {
      sellQuoteWasPublic.value = currentQuote.isPublic
      prefill('quote', String(currentQuote.price))
    }
    if (kind === 'holding' && data) {
      if (data.isConfigured) {
        setHoldingSnapshot(data)
      } else {
        holdingSnapshot.value = goldHoldingSnapshot(data)
        autoPrefilled.add('grams')
        autoPrefilled.add('costPrice')
      }
    }
    if (pending) {
      prefill('netAmount', String(pending.amount))
      prefill('note', pending.note ?? '')
    }
    sheet.value = kind
    session.value++
  }

  function confirmArrival(): void {
    const latest = selectedPendingArrival.value
    if (!latest || fieldsDisabled.value) return
    arrivalSnapshot.value = { ...latest }
    if (autoPrefilled.has('netAmount')) {
      prefill('netAmount', String(latest.amount))
      updateDefault('netAmount', form.netAmount)
    }
  }

  async function rebaseHolding(): Promise<void> {
    try {
      setHoldingSnapshot(await readFreshOverview(), true)
      saveGate.value = 'reviewHolding'
    } catch {
      saveGate.value = 'reloadHolding'
    }
  }

  async function reloadHolding(): Promise<void> {
    if (isSaving.value || saveGate.value !== 'reloadHolding') return
    isSaving.value = true
    try {
      await rebaseHolding()
    } finally {
      isSaving.value = false
    }
  }

  function confirmHolding(): void {
    if (saveGate.value === 'reviewHolding') saveGate.value = null
  }

  function newAttempt(): SaveAttempt | null {
    const common = { note: form.note.trim(), requestId: createRequestId() }
    const business = { ...common, businessDate: form.businessDate }
    switch (sheet.value) {
      case 'buy':
        return {
          kind: 'buy',
          payload: {
            ...business, grams: tradeGrams.value!, amount: buyAmount.value!,
            quote: quote.value?.price ?? buyUnitPrice.value!, quoteDate: quote.value?.date ?? form.businessDate
          }
        }
      case 'sell':
        return { kind: 'sell', payload: { ...business, grams: tradeGrams.value!, netAmount: sellProceeds.value! } }
      case 'sellArrival':
        return {
          kind: 'sellArrival',
          pendingTransactionId: selectedPendingArrival.value!.transactionId,
          payload: { ...business, amount: selectedPendingArrival.value!.amount }
        }
      case 'holding':
        return {
          kind: 'holding',
          payload: {
            ...common, holdingDate: form.businessDate, expectedVersion: holdingSnapshot.value!.version,
            grams: holdingGrams.value!, cost: holdingCost.value!, quote: quote.value!.price, quoteDate: quote.value!.date
          }
        }
      default:
        return null
    }
  }

  async function submit(): Promise<void> {
    if (isSaving.value || !canSubmit.value) return

    const attempt = pendingAttempt.value ?? newAttempt()
    if (!attempt) return
    isSaving.value = true
    pendingAttempt.value = attempt
    serverError.value = ''
    try {
      try {
        await sendAttempt(attempt)
      } catch (error) {
        if (!(error instanceof ApiError) || error.status < 400 || error.status === 408 || error.status >= 500) return

        pendingAttempt.value = null
        if (error.status === 409 && /该请求标识已用于其他内容|历史请求已入账/.test(error.message)) {
          saveGate.value = 'requestConflict'
        } else if (error.status === 409 && attempt.kind === 'holding'
          && /持仓已变化|数据已被其他操作修改/.test(error.message)) {
          await rebaseHolding()
        } else {
          serverError.value = error.message
        }
        return
      }
      pendingAttempt.value = null
      if (attempt.kind === 'buy' || attempt.kind === 'sell') {
        const isBuy = attempt.kind === 'buy'
        const generic = isBuy ? '已记录买入' : '已记录卖出'
        const exact = `${isBuy ? '已买入' : '已卖出'} ${formatQuantity(attempt.payload.grams)} 克`
        let redacted = amountsMasked.value
        toast.success(() => {
          // 标题在 Toast 的离场动画期间仍会随隐私状态更新。
          redacted ||= amountsMasked.value
          return redacted ? generic : exact
        })
      } else {
        toast.success(attempt.kind === 'holding'
          ? (amountsMasked.value ? '已更新持仓' : '持仓已保存')
          : '卖出已到账')
      }
      await onSaved(attempt.kind)
    } finally {
      isSaving.value = false
    }
  }

  return {
    sheet, isSaving, discardOpen, requestClose, resolveDiscard,
    quote, sellProceeds, sellProfit, holdingCost, buyUnitPrice, affordableGrams,
    selectedPendingArrival, confirmationRequired, confirmArrival,
    fieldsDisabled, saveGate, hasPendingAttempt, displayedError, canSubmit,
    visibleInput, isHiddenPrefill, editField, openSheet, submit, reloadHolding, confirmHolding
  }
}
