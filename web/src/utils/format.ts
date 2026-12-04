import Decimal from 'decimal.js'

export const MaximumAmount = 1_000_000_000

const moneyFormatter = new Intl.NumberFormat('en-US', {
  minimumFractionDigits: 2,
  maximumFractionDigits: 2
})
const centAmountPattern = /^-?\d+(?:\.\d{1,2})?$/

function isCentAmount(value: unknown): value is number {
  // Values with more than two decimal places use Decimal for exact rounding.
  return typeof value === 'number' && centAmountPattern.test(String(value))
    && Math.abs(value) <= MaximumAmount
}

export const MaskedMoney = '¥••••'

const shanghaiTimeFormatter = new Intl.DateTimeFormat('en-US', {
  timeZone: 'Asia/Shanghai',
  hour: '2-digit',
  minute: '2-digit',
  second: '2-digit',
  hour12: false
})

const shanghaiDateFormatter = new Intl.DateTimeFormat('en-US', {
  timeZone: 'Asia/Shanghai',
  year: 'numeric',
  month: '2-digit',
  day: '2-digit'
})

const decimalPatterns = new Map<number, RegExp>()

function getDecimalPattern(maximumFractionDigits: number): RegExp {
  let pattern = decimalPatterns.get(maximumFractionDigits)
  if (!pattern) {
    pattern = new RegExp(`^\\d+(?:\\.\\d{1,${maximumFractionDigits}})?$`)
    decimalPatterns.set(maximumFractionDigits, pattern)
  }
  return pattern
}

function toFiniteDecimal(value: Decimal.Value | null | undefined): Decimal | null {
  if (value === null || value === undefined || value === '') {
    return null
  }

  try {
    const decimal = new Decimal(value)
    return decimal.isFinite() ? decimal : null
  } catch {
    return null
  }
}

export function formatMoney(value: Decimal.Value | null | undefined): string {
  if (value === null || value === undefined) {
    return '—'
  }

  if (isCentAmount(value)) {
    return moneyFormatter.format(value === 0 ? 0 : value)
  }

  return formatFixedDecimal(value, 2)
}

// 单价：至少两位，最多三位小数（ETF / LOF 报价到 0.001），A 股多出的尾零会去掉。
export function formatUnitPrice(value: Decimal.Value | null | undefined): string {
  const decimal = toFiniteDecimal(value)
  if (decimal === null) {
    return '—'
  }

  const fixed = decimal.toFixed(3)
  const trimmed = fixed.replace(/(\.\d{2})0$/, '$1')

  return formatFixedDecimal(trimmed, trimmed.split('.')[1]?.length ?? 2)
}

export function formatQuantity(value: Decimal.Value | null | undefined): string {
  if (value === null || value === undefined) {
    return '—'
  }

  return formatFixedDecimal(value, 4)
}

export function formatSignedMoney(value: Decimal.Value | null | undefined): string {
  if (isCentAmount(value)) {
    const sign = value > 0 ? '+' : value < 0 ? '−' : ''
    return sign + moneyFormatter.format(Math.abs(value))
  }

  const amount = toFiniteDecimal(value)
  if (amount === null) {
    return '—'
  }

  if (amount.isZero()) {
    return formatMoney(0)
  }

  return `${amount.isPositive() ? '+' : '−'}${formatMoney(amount.abs())}`
}

export type AmountTone = 'amount-gain' | 'amount-loss' | ''

/** 金额方向统一为“红增绿减”；0 和缺失值不着色。 */
export function amountTone(value: Decimal.Value | null | undefined): AmountTone {
  if (typeof value === 'number') {
    if (!Number.isFinite(value) || value === 0) return ''
    return value > 0 ? 'amount-gain' : 'amount-loss'
  }

  const amount = toFiniteDecimal(value)
  if (amount === null || amount.isZero()) {
    return ''
  }

  return amount.isPositive() ? 'amount-gain' : 'amount-loss'
}

export function formatBusinessDate(value: string): string {
  const parts = value.split('-')

  if (parts.length !== 3) {
    return value
  }

  const year = Number(parts[0])
  const month = Number(parts[1])
  const day = Number(parts[2])

  if (!Number.isInteger(year) || !Number.isInteger(month) || !Number.isInteger(day)) {
    return value
  }

  return `${year}年${month}月${day}日`
}

export function formatBusinessDateWithWeekday(value: string): string {
  const date = new Date(`${value}T00:00:00Z`)
  const label = formatBusinessDate(value)

  if (Number.isNaN(date.getTime())) {
    return label
  }

  const weekdays = ['日', '一', '二', '三', '四', '五', '六']
  return `${label} 星期${weekdays[date.getUTCDay()]}`
}

export function formatBusinessTime(value: string | null | undefined): string {
  if (!value) {
    return ''
  }

  const date = new Date(value)

  if (Number.isNaN(date.getTime())) {
    return ''
  }

  const parts = shanghaiTimeFormatter.formatToParts(date)
  const get = (type: string) => parts.find((part) => part.type === type)?.value ?? ''

  return `${get('hour')}:${get('minute')}:${get('second')}`
}

export function todayInBusinessTimeZone(): string {
  const parts = shanghaiDateFormatter.formatToParts(new Date())
  const year = parts.find((part) => part.type === 'year')?.value
  const month = parts.find((part) => part.type === 'month')?.value
  const day = parts.find((part) => part.type === 'day')?.value

  if (!year || !month || !day) {
    return ''
  }

  return `${year}-${month}-${day}`
}

export function parseAmount(value: string): number | null {
  return toNumber(parseDecimal(value, 2))
}

// 带符号金额（如建账前已实现收益，可能为负）：允许前导负号，最多两位小数。
export function parseSignedAmount(value: string): number | null {
  const normalized = value.trim().replaceAll(',', '')
  const negative = normalized.startsWith('-')
  const amount = parseDecimal(negative ? normalized.slice(1) : normalized, 2)

  if (amount === null) {
    return null
  }

  return (negative ? amount.negated() : amount).toNumber()
}

export function parseQuantity(value: string): number | null {
  const quantity = parseDecimal(value, 4)

  if (quantity === null || quantity.isZero() || quantity.isNegative() || quantity.greaterThan(1_000_000)) {
    return null
  }

  return quantity.toNumber()
}

// 单价（元 / 股、元 / 克）：允许 0 与最多 4 位小数，不受金额两位小数的限制。
export function parseUnitPrice(value: string): number | null {
  const price = parseDecimal(value, 4)

  if (price === null || price.isNegative()) {
    return null
  }

  return price.toNumber()
}

export function parseNonNegativeQuantity(value: string): number | null {
  const quantity = parseDecimal(value, 4)

  if (quantity === null || quantity.isNegative() || quantity.greaterThan(1_000_000)) {
    return null
  }

  return quantity.toNumber()
}

export function parsePrice(value: string): number | null {
  const price = parseDecimal(value, 4)

  if (price === null || price.isZero() || price.isNegative()) {
    return null
  }

  return price.toNumber()
}

function parseDecimal(value: string, maximumFractionDigits: number): Decimal | null {
  const normalized = value.trim().replaceAll(',', '')
  const pattern = getDecimalPattern(maximumFractionDigits)

  if (!pattern.test(normalized)) {
    return null
  }

  const amount = new Decimal(normalized)

  if (!amount.isFinite() || amount.greaterThan(MaximumAmount)) {
    return null
  }

  return amount
}

function toNumber(value: Decimal | null): number | null {
  return value?.toNumber() ?? null
}

export function sumAmounts(values: readonly (Decimal.Value | null | undefined)[]): number {
  return values.reduce<Decimal>((sum, value) => sum.plus(value ?? 0), new Decimal(0)).toNumber()
}

export function addAmounts(...values: Decimal.Value[]): number {
  return sumAmounts(values)
}

export function subtractAmounts(left: Decimal.Value, right: Decimal.Value): number {
  return new Decimal(left).minus(right).toNumber()
}

export function calculatePercent(
  numerator: Decimal.Value | null | undefined,
  denominator: Decimal.Value | null | undefined
): number | null {
  const num = toFiniteDecimal(numerator)
  const den = toFiniteDecimal(denominator)

  if (num === null || den === null || den.lte(0)) {
    return null
  }

  return num.div(den).times(100).toNumber()
}

export function formatPercent(value: Decimal.Value | null | undefined, emptyText = ''): string {
  const decimal = toFiniteDecimal(value)

  if (decimal === null) {
    return emptyText
  }

  const sign = decimal.greaterThan(0) ? '+' : decimal.lessThan(0) ? '−' : ''
  return `${sign}${decimal.abs().toFixed(2)}%`
}

export function divideUnitPrice(
  totalCost: Decimal.Value | null | undefined,
  quantity: Decimal.Value | null | undefined
): string {
  const cost = toFiniteDecimal(totalCost)
  const qty = toFiniteDecimal(quantity)

  if (cost === null || qty === null || qty.lte(0)) {
    return ''
  }

  return cost.div(qty).toDecimalPlaces(4, Decimal.ROUND_HALF_UP).toString()
}

function formatFixedDecimal(value: Decimal.Value, fractionDigits: number): string {
  const decimal = toFiniteDecimal(value)
  if (decimal === null) {
    return '—'
  }

  const fixed = decimal.toFixed(fractionDigits)
  const [integer, fraction] = fixed.split('.')
  const groupedInteger = integer!.replace(/\B(?=(\d{3})+(?!\d))/g, ',')

  return `${groupedInteger}.${fraction}`
}
