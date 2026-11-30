import { defineStore, getActivePinia } from 'pinia'
import { computed, reactive, ref, watch } from 'vue'
import { ApiError, getApiErrorMessage } from '../api/client'
import { pausePlan, resumePlan, savePlan } from '../api/plans'
import { depositProvident, setProvidentOpening, withdrawProvident } from '../api/provident'
import type { AutoPlan, SavePlanInput } from '../types/plan'
import type { ProvidentRecordInput } from '../types/provident'
import { parseAmount } from '../utils/format'
import { exceedsProvidentBalance } from '../utils/providentPresentation'
import { createRequestId } from '../utils/request'

export type ProvidentSheet = 'opening' | 'record'
export type PlanStatus = 'loading' | 'loaded' | 'error'

type StepStatus = 'pending' | 'done' | 'uncertain' | 'rejected'
type Step = {
  status: StepStatus
  label: string
  success: string
} & (
  | { kind: 'savePlan'; input: SavePlanInput }
  | { kind: 'pausePlan' | 'resumePlan'; input: { planId: string; requestId: string; expectedVersion?: number } }
  | { kind: 'deposit' | 'withdraw'; input: ProvidentRecordInput }
  | { kind: 'opening'; input: Parameters<typeof setProvidentOpening>[0] }
)

function createDraft(plan: AutoPlan | null = null) {
  return {
    amount: '',
    depositAmount: '',
    withdrawalAmount: '',
    note: '',
    relatedCashAdjustmentId: null as string | null,
    monthlyEnabled: plan?.isActive ?? false,
    monthlyAmount: plan ? String(plan.amount) : '',
    monthlyDay: plan?.dayOfMonth ? String(plan.dayOfMonth) : '15',
    monthlyTime: plan?.time.slice(0, 5) || '09:00'
  }
}

interface Submission {
  draft: ReturnType<typeof createDraft>
  plan: AutoPlan | null
  planTouched: boolean
  planNeedsRefresh: boolean
  steps: Step[]
  blocked: boolean
  error: string
  sensitiveError: boolean
}

function createSubmission(plan: AutoPlan | null = null): Submission {
  return {
    draft: createDraft(plan), plan, planTouched: false, planNeedsRefresh: false,
    steps: [], blocked: false, error: '', sensitiveError: false
  }
}

function createSubmissions() {
  return reactive({ opening: createSubmission(), record: createSubmission() })
}

// Keep receipts and drafts during route changes within the same app session.
const useProvidentSubmissions = defineStore('providentSubmissions', () => ({ submissions: createSubmissions() }))

function hasProgress(submission: Submission): boolean {
  return submission.blocked || submission.steps.some((step) => step.status === 'done' || step.status === 'uncertain')
}

interface FormOptions {
  today: string
  balance: () => number
  setBalance: (balance: number) => void
  plan: () => AutoPlan | null
  planStatus: () => PlanStatus
  refresh: () => Promise<unknown>
  onSuccess: (message: string) => void
  onError: (message: string) => void
}

export function useProvidentForm(options: FormOptions) {
  const submissions = getActivePinia() ? useProvidentSubmissions().submissions : createSubmissions()
  const sheet = ref<ProvidentSheet | null>(null)
  const sessionId = ref('')
  const isSaving = ref(false)
  const submission = computed(() => submissions[sheet.value ?? 'record'])
  const form = computed(() => submission.value.draft)
  const formError = computed(() => submission.value.error)
  const sensitiveError = computed(() => submission.value.sensitiveError)
  const locked = computed(() => isSaving.value || submission.value.blocked
    || submission.value.steps.some((step) => step.status === 'uncertain'))
  const depositAmount = computed(() => parseAmount(form.value.depositAmount))
  const withdrawalAmount = computed(() => parseAmount(form.value.withdrawalAmount))
  const done = (kind: Step['kind']) => submission.value.steps.some((step) => step.kind === kind && step.status === 'done')
  const depositDone = computed(() => done('deposit'))
  const withdrawalDone = computed(() => done('withdraw'))
  const planSaved = computed(() => done('savePlan'))
  const planTransitionDone = computed(() => done('resumePlan') || done('pausePlan'))

  const monthlyAmount = computed(() => parseAmount(form.value.monthlyAmount))
  const monthlyDay = computed(() => Number(form.value.monthlyDay))
  const shouldSavePlan = computed(() => {
    const { plan, planTouched } = submission.value
    return planTouched && form.value.monthlyEnabled && !planSaved.value && (
      !plan || monthlyAmount.value !== plan.amount || monthlyDay.value !== plan.dayOfMonth
      || form.value.monthlyTime !== plan.time.slice(0, 5)
    )
  })
  const planTransition = computed(() => {
    const { plan, planTouched } = submission.value
    if (!planTouched || !plan || planTransitionDone.value || plan.isActive === form.value.monthlyEnabled) return null
    return form.value.monthlyEnabled ? 'resumePlan' : 'pausePlan'
  })

  const amountExceeded = computed(() => sheet.value === 'record' && !locked.value && !withdrawalDone.value
    && (withdrawalAmount.value ?? 0) > 0
    && exceedsProvidentBalance(withdrawalAmount.value!, options.balance(), depositDone.value ? 0 : depositAmount.value ?? 0))
  const hasWork = computed(() => {
    if (sheet.value === 'opening') return form.value.amount.trim() !== ''
    return (!depositDone.value && form.value.depositAmount.trim() !== '')
      || (!withdrawalDone.value && form.value.withdrawalAmount.trim() !== '')
      || shouldSavePlan.value || planTransition.value !== null
  })
  const canSubmit = computed(() => {
    if (!sheet.value || isSaving.value || submission.value.blocked || submission.value.planNeedsRefresh) return false
    return locked.value || hasWork.value || hasProgress(submission.value)
  })

  const progress = computed(() => {
    const steps = submission.value.steps
    return [
      ...steps.filter((step) => step.status === 'done').map((step) => step.success),
      ...steps.filter((step) => step.status === 'uncertain').map((step) => `${step.label}结果待确认`)
    ]
  })

  watch(() => form.value.withdrawalAmount, () => {
    const value = form.value.withdrawalAmount
    if (!locked.value && (value.trim() === '' || parseAmount(value) === 0)) {
      form.value.relatedCashAdjustmentId = null
    }
  }, { flush: 'sync' })

  function openSheet(kind: ProvidentSheet): void {
    if (isSaving.value) return
    if (!hasProgress(submissions[kind]) && !submissions[kind].planNeedsRefresh) {
      submissions[kind] = createSubmission(kind === 'record' ? options.plan() : null)
    }
    sheet.value = kind
    sessionId.value = createRequestId()
  }

  function closeSheet(): void {
    sheet.value = null
  }

  function syncPlan(): Record<string, unknown> | undefined {
    const record = submissions.record
    if (record.planNeedsRefresh) {
      const previous = createDraft(record.plan)
      const latest = createDraft(options.plan())
      const saved = record.steps.some((step) => step.kind === 'savePlan' && step.status === 'done')
      for (const field of ['monthlyAmount', 'monthlyDay', 'monthlyTime'] as const) {
        if (saved || record.draft[field] === previous[field]) record.draft[field] = latest[field]
      }
      record.plan = options.plan()
      record.planNeedsRefresh = false
    } else if (!record.planTouched && !hasProgress(record)) {
      record.plan = options.plan()
      const { monthlyEnabled, monthlyAmount, monthlyDay, monthlyTime } = createDraft(record.plan)
      const defaults = { monthlyEnabled, monthlyAmount, monthlyDay, monthlyTime }
      Object.assign(record.draft, defaults)
      return defaults
    }
  }

  function clearError(): void {
    submission.value.error = ''
    submission.value.sensitiveError = false
  }

  function touchPlan(): void {
    submission.value.planTouched = true
    clearError()
  }

  function togglePlan(): void {
    touchPlan()
    if (form.value.monthlyEnabled && !form.value.monthlyAmount.trim() && (depositAmount.value ?? 0) > 0) {
      form.value.monthlyAmount = form.value.depositAmount
    }
  }

  function validationError(): string {
    if (sheet.value === 'opening') {
      return parseAmount(form.value.amount) === null ? '请输入有效的余额，最多两位小数。' : ''
    }
    if (!depositDone.value && form.value.depositAmount.trim() && depositAmount.value === null) {
      return '缴存金额格式不正确，最多两位小数。'
    }
    if (!withdrawalDone.value && form.value.withdrawalAmount.trim() && withdrawalAmount.value === null) {
      return '提取金额格式不正确，最多两位小数。'
    }
    if (amountExceeded.value) return '提取金额超过可用公积金余额。'
    if (submission.value.planTouched && options.planStatus() !== 'loaded') return '请先重新读取每月缴存状态。'
    if (!shouldSavePlan.value) return ''
    if ((monthlyAmount.value ?? 0) <= 0) return '请填写有效的每月缴存金额。'
    if (!Number.isInteger(monthlyDay.value) || monthlyDay.value < 1 || monthlyDay.value > 31) {
      return '每月缴存日期须为 1 至 31。'
    }
    return form.value.monthlyTime ? '' : '请选择每月缴存的执行时间。'
  }

  function buildSteps(): Step[] {
    const note = form.value.note.trim()
    const steps = submission.value.steps.filter((step) => step.status === 'done')
    if (sheet.value === 'opening') {
      steps.push({
        kind: 'opening', status: 'pending', label: '起始余额', success: '起始公积金已录入',
        input: { balance: parseAmount(form.value.amount)!, businessDate: options.today, note, requestId: createRequestId() }
      })
      return steps
    }

    const plan = submission.value.plan
    if (shouldSavePlan.value) {
      const time = form.value.monthlyTime
      steps.push({
        kind: 'savePlan', status: 'pending', label: '每月缴存计划', success: plan ? '每月缴存已更新' : '每月缴存已设置',
        input: {
          id: plan?.id ?? null, type: 'providentDeposit', name: plan?.name ?? '',
          amount: monthlyAmount.value!, cycle: 'monthly', dayOfMonth: monthlyDay.value, dayOfWeek: null,
          time: time.length === 5 ? `${time}:00` : time,
          startDate: plan?.startDate ?? options.today, fundPositionId: null,
          requestId: createRequestId(), expectedVersion: plan?.version ?? null
        }
      })
    }
    if (plan && planTransition.value) {
      const resume = planTransition.value === 'resumePlan'
      steps.push({
        kind: planTransition.value, status: 'pending', label: resume ? '恢复每月缴存' : '暂停每月缴存',
        success: resume ? '已恢复每月缴存' : '每月缴存已暂停',
        input: { planId: plan.id, requestId: createRequestId(), expectedVersion: plan.version }
      })
    }
    const record = { businessDate: options.today, note }
    if (!depositDone.value && (depositAmount.value ?? 0) > 0) {
      steps.push({
        kind: 'deposit', status: 'pending', label: '缴存', success: '缴存已记录',
        input: { ...record, amount: depositAmount.value!, relatedCashAdjustmentId: null, requestId: createRequestId() }
      })
    }
    if (!withdrawalDone.value && (withdrawalAmount.value ?? 0) > 0) {
      steps.push({
        kind: 'withdraw', status: 'pending', label: '提取', success: '提取已记录',
        input: {
          ...record, amount: withdrawalAmount.value!,
          relatedCashAdjustmentId: form.value.relatedCashAdjustmentId, requestId: createRequestId()
        }
      })
    }
    return steps
  }

  async function runStep(step: Step): Promise<void> {
    switch (step.kind) {
      case 'savePlan': {
        const saved = await savePlan(step.input)
        if (saved && typeof saved === 'object' && 'version' in saved && typeof saved.version === 'number') {
          const current = submission.value
          if (current.plan) current.plan = { ...current.plan, version: saved.version }
          const resume = current.steps.find((item) => item.kind === 'resumePlan' && item.status === 'pending')
          if (resume?.kind === 'resumePlan') resume.input.expectedVersion = saved.version
        }
        return
      }
      case 'pausePlan':
        await pausePlan(step.input.planId, step.input.requestId, step.input.expectedVersion)
        return
      case 'resumePlan':
        await resumePlan(step.input.planId, step.input.requestId, step.input.expectedVersion)
        return
      case 'deposit':
      case 'withdraw':
      case 'opening': {
        const result = step.kind === 'opening'
          ? await setProvidentOpening(step.input)
          : await (step.kind === 'deposit' ? depositProvident : withdrawProvident)(step.input)
        if (typeof result?.balance !== 'number' || !Number.isFinite(result.balance)) {
          throw new Error('公积金写入响应缺少余额。')
        }
        options.setBalance(result.balance)
      }
    }
  }

  function recordFailure(step: Step, cause: unknown): void {
    const current = submission.value
    const reason = getApiErrorMessage(cause, '保存失败，请重试。')
    const rejected = cause instanceof ApiError && cause.status >= 400 && cause.status < 500 && cause.status !== 408
    step.status = rejected ? 'rejected' : 'uncertain'
    current.blocked = rejected && cause.status === 409 && /该请求标识已用于其他内容|历史请求已入账/.test(reason)
    current.planNeedsRefresh = rejected && cause.status === 409 && !current.blocked
      && (step.kind === 'savePlan' || step.kind === 'resumePlan' || step.kind === 'pausePlan')
      && /计划已变化|数据已被其他操作修改/.test(reason)

    if (current.blocked) {
      current.error = `${step.label}的请求标识发生冲突，请核对原记录。`
    } else if (current.planNeedsRefresh) {
      current.error = '计划已变化。请核对最新计划后重新确认。'
    } else if (!rejected) {
      current.error = `${step.label}结果待确认。重试将继续使用原请求。`
    } else {
      current.error = reason
      current.sensitiveError = true
    }
    options.onError(current.error)
  }

  async function submit(): Promise<void> {
    const kind = sheet.value
    if (!kind || !canSubmit.value) return
    const current = submission.value
    if (!locked.value) {
      current.sensitiveError = false
      current.error = validationError()
      if (current.error) return
      current.steps = buildSteps()
      if (!current.steps.length) {
        current.error = '请填写缴存或提取金额，或调整每月缴存计划。'
        return
      }
    }

    clearError()
    isSaving.value = true
    try {
      for (const step of current.steps) {
        if (step.status === 'done') continue
        try {
          await runStep(step)
          step.status = 'done'
        } catch (cause) {
          recordFailure(step, cause)
          await options.refresh()
          return
        }
      }

      const message = current.steps.length === 1 ? current.steps[0]!.success : '公积金设置已保存'
      closeSheet()
      submissions[kind] = createSubmission()
      await options.refresh()
      options.onSuccess(message)
    } finally {
      isSaving.value = false
    }
  }

  return {
    sheet, sessionId, form, formError, sensitiveError, isSaving, locked, canSubmit, progress,
    blocked: computed(() => submission.value.blocked),
    currentHasProgress: computed(() => hasProgress(submission.value)),
    openingNeedsAttention: computed(() => hasProgress(submissions.opening)),
    depositDone, withdrawalDone, planSaved, planTransitionDone, withdrawalAmount, amountExceeded,
    openSheet, closeSheet, syncPlan, togglePlan, touchPlan, clearError, submit
  }
}
