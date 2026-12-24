import { createPinia } from 'pinia'
import { useHomePreferencesStore } from '../stores/homePreferences'
import { ApiError } from '../api/client'
import { toast } from '../composables/useMessage'
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import EntryView from './EntryView.vue'
import type { EntryCategory } from '../types/category'
import type { LedgerEntry } from '../types/entry'

const mocks = vi.hoisted(() => ({
  create: vi.fn(),
  fetchEntry: vi.fn(),
  query: {} as { id?: string },
  push: vi.fn(),
  replace: vi.fn(),
  categories: vi.fn(),
  createCategory: vi.fn(),
  deleteCategory: vi.fn(),
  reorder: vi.fn()
}))
vi.mock('vue-router', () => ({
  onBeforeRouteLeave: vi.fn(),
  useRoute: () => ({ query: mocks.query }),
  useRouter: () => ({ push: mocks.push, replace: mocks.replace, options: { history: { state: {} } } })
}))
vi.mock('../api/categories', () => ({
  fetchCategories: mocks.categories,
  createCategory: mocks.createCategory,
  deleteCategory: mocks.deleteCategory,
  reorderCategories: mocks.reorder
}))
vi.mock('../api/entries', () => ({
  createEntry: mocks.create, fetchEntry: mocks.fetchEntry, reverseEntry: vi.fn(), updateEntry: vi.fn()
}))

beforeEach(() => {
  vi.clearAllMocks()
  delete mocks.query.id
  mocks.categories.mockResolvedValue([])
})

afterEach(() => {
  vi.useRealTimers()
  vi.restoreAllMocks()
  document.body.innerHTML = ''
})

test('shows distinct color artwork for group, leaf and custom categories', async () => {
  mocks.categories.mockResolvedValue([
    { id: 'g1', kind: 'expense', name: '必要', sortOrder: 0, isActive: true, isGroup: true, systemKey: null },
    { id: 'g2', kind: 'expense', name: '自定义组', sortOrder: 1, isActive: true, isGroup: true, systemKey: null },
    { id: 'c1', kind: 'expense', name: '餐饮', sortOrder: 0, isActive: true, parentId: 'g1', systemKey: null },
    { id: 'c2', kind: 'expense', name: '自定义项', sortOrder: 1, isActive: true, parentId: 'g1', systemKey: null }
  ] satisfies EntryCategory[])

  const view = mount(EntryView)
  await flushPromises()
  await view.get('.category-groups button').trigger('click')

  const groups = view.findAll('.category-groups img')
  const leaves = view.findAll('.category-tile img')
  expect(groups).toHaveLength(2)
  expect(leaves).toHaveLength(2)
  const icons = [...groups, ...leaves]
  expect(new Set(icons.map(icon => icon.attributes('src'))).size).toBe(4)
  expect(icons.every(icon => icon.attributes('alt') === '')).toBe(true)
  view.unmount()
})

test('starts reading the existing entry while categories load and selects its saved group', async () => {
  mocks.query.id = 'entry-1'
  let respondWithCategories!: (categories: EntryCategory[]) => void
  mocks.categories.mockReturnValueOnce(new Promise<EntryCategory[]>(resolve => { respondWithCategories = resolve }))
  mocks.fetchEntry.mockResolvedValueOnce({
    id: 'entry-1', kind: 'expense', category: '交通', amount: 10, businessDate: '2026-11-29',
    note: null, source: 'manual', status: 'active', createdAt: '', updatedAt: '', reversedAt: null, reversalReason: null
  } satisfies LedgerEntry)

  const view = mount(EntryView)
  try {
    await flushPromises()
    expect(mocks.fetchEntry).toHaveBeenCalledWith('entry-1')
    respondWithCategories([
      { id: 'g1', kind: 'expense', name: '固定', sortOrder: 0, isActive: true, isGroup: true, systemKey: null },
      { id: 'g2', kind: 'expense', name: '必要', sortOrder: 1, isActive: true, isGroup: true, systemKey: null },
      { id: 'c1', kind: 'expense', name: '订阅', sortOrder: 0, isActive: true, parentId: 'g1', systemKey: null },
      { id: 'c2', kind: 'expense', name: '交通', sortOrder: 0, isActive: true, parentId: 'g2', systemKey: null }
    ])
    await flushPromises()
    expect(view.get('.category-groups [aria-pressed="true"]').text()).toBe('必要')
    expect(view.get('.category-tile.active').text()).toBe('交通')
  } finally {
    view.unmount()
  }
})

test('Enter on a focused control does not submit an entered amount', async () => {
  const view = mount(EntryView, { attachTo: document.body })
  await flushPromises()
  await view.get('.keypad button').trigger('click')
  expect(view.get('output[aria-label="输入金额"]').text()).toBe('7')

  const categoryEvent = new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true })
  view.get('.category-tile').element.dispatchEvent(categoryEvent)
  await flushPromises()
  expect(mocks.create).not.toHaveBeenCalled()
  expect(categoryEvent.defaultPrevented).toBe(false)
  view.unmount()
})

test('switching to income requires a category and restores the selected expense category', async () => {
  const view = mount(EntryView, { attachTo: document.body })
  await flushPromises()

  await view.get('.category-tile').trigger('click')
  await view.findAll('.kind-tabs button')[1]!.trigger('click')

  const tiles = view.findAll('.category-tile')
  expect(tiles).toHaveLength(3)
  expect(tiles[0]!.text()).toBe('工资')
  expect(tiles[0]!.classes()).not.toContain('active')
  await view.findAll('.kind-tabs button')[0]!.trigger('click')
  expect(view.get('.category-tile').classes()).toContain('active')
  view.unmount()
})

test('long press then drag reorders categories', async () => {
  const categories: EntryCategory[] = [
    { id: 'c1', kind: 'expense', name: '餐饮', sortOrder: 0, isActive: true, systemKey: null },
    { id: 'c2', kind: 'expense', name: '购物', sortOrder: 1, isActive: true, systemKey: null },
    { id: 'c3', kind: 'expense', name: '日用', sortOrder: 2, isActive: true, systemKey: null }
  ]
  mocks.categories.mockResolvedValue(categories)
  mocks.reorder.mockResolvedValue(undefined)
  vi.useFakeTimers()

  const view = mount(EntryView, { attachTo: document.body })
  await flushPromises()

  const tiles = view.findAll('.category-tile')
  const first = tiles[0]!
  const third = tiles[2]!

  first.element.dispatchEvent(new MouseEvent('pointerdown', {
    bubbles: true,
    clientX: 10,
    clientY: 10
  }))
  vi.advanceTimersByTime(500)
  await flushPromises()

  expect(first.classes()).toContain('editing')
  expect(view.find('.category-hint').text()).toContain('拖动分类可调整顺序')

  Object.defineProperty(document, 'elementFromPoint', {
    configurable: true,
    value: vi.fn(() => third.element)
  })
  first.element.dispatchEvent(new MouseEvent('pointermove', {
    bubbles: true,
    clientX: 120,
    clientY: 120
  }))
  await flushPromises()

  const reordered = view.findAll('.category-tile')
  expect(reordered[0]!.find('.category-name').text()).toBe('购物')
  expect(reordered[2]!.find('.category-name').text()).toBe('餐饮')

  first.element.dispatchEvent(new MouseEvent('pointerup', {
    bubbles: true,
    clientX: 120,
    clientY: 120
  }))
  await flushPromises()

  expect(mocks.reorder).toHaveBeenCalledWith('expense', ['c2', 'c3', 'c1'])
  expect(mocks.deleteCategory).not.toHaveBeenCalled()
  view.unmount()
})

test('Escape in the category sheet preserves the entry draft', async () => {
  mocks.categories.mockResolvedValue([{ id: 'c1', kind: 'expense', name: '餐饮', sortOrder: 0, isActive: true, systemKey: null }])
  vi.useFakeTimers()
  const view = mount(EntryView, { attachTo: document.body })
  await flushPromises()
  await view.get('.keypad button').trigger('click')
  view.get('.category-tile').element.dispatchEvent(new MouseEvent('pointerdown', { clientX: 10, clientY: 10, bubbles: true }))
  await vi.advanceTimersByTimeAsync(500)
  await view.get('.category-add').trigger('click')
  await flushPromises()
  expect(document.querySelector('[role="dialog"]')).not.toBeNull()
  document.querySelector('[role="dialog"]')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }))
  await flushPromises()
  expect(mocks.push).not.toHaveBeenCalled()
  expect(view.get('output[aria-label="输入金额"]').text()).toBe('7')
  view.unmount()
})

test('requires explicit category selection and opens the saved business date', async () => {
  vi.useFakeTimers()
  let finishSave!: (value: unknown) => void
  mocks.create.mockReturnValueOnce(new Promise(resolve => { finishSave = resolve }))
  const view = mount(EntryView, { attachTo: document.body })
  await flushPromises()
  await view.get('.keypad button').trigger('click')
  expect(view.find('[aria-pressed="true"].category-tile').exists()).toBe(false)
  await view.get('.category-tile').trigger('click')
  await view.get('input[type="date"]').setValue('2026-10-31')
  await view.get('button.entry-save').trigger('click')
  expect(view.get('button.entry-save').text()).toBe('保存中…')
  expect(view.get('button.entry-save').attributes('aria-busy')).toBe('true')
  expect(view.get('button.entry-save').attributes('disabled')).toBeDefined()
  finishSave({ entry: { id: 'past-entry', businessDate: '2026-10-31' } })
  await flushPromises()
  expect(view.get('button.entry-save').text()).toBe('已保存')
  expect(view.get('button.entry-save').attributes('aria-busy')).toBeUndefined()
  expect(mocks.replace).not.toHaveBeenCalled()
  await vi.advanceTimersByTimeAsync(300)
  await flushPromises()

  expect(mocks.create).toHaveBeenCalledWith(expect.objectContaining({
    businessDate: '2026-10-31', amount: 7, category: '餐饮'
  }))
  expect(mocks.replace).toHaveBeenCalledWith({
    name: 'ledger', query: { date: '2026-10-31', focus: 'past-entry' }
  })
  view.unmount()
})

test('save and add another keeps the batch date, clears the draft and uses a fresh request ID', async () => {
  vi.useFakeTimers()
  mocks.create.mockResolvedValue({ entry: { id: 'saved', businessDate: '2026-11-07' } })
  const view = mount(EntryView, { attachTo: document.body })
  await flushPromises()

  const date = view.get<HTMLInputElement>('input[type="date"]')
  const note = view.get<HTMLInputElement>('input[aria-label="备注"]')
  await date.setValue('2026-11-07')
  await note.setValue('第一笔')
  await view.get('.category-tile').trigger('click')
  await view.get('.keypad button').trigger('click')
  await view.get('button.entry-save-again').trigger('click')
  await flushPromises()
  expect(view.get('button.entry-save-again').text()).toBe('已保存')
  expect(view.get('output').text()).toBe('7')
  await vi.advanceTimersByTimeAsync(300)
  await flushPromises()

  expect(mocks.replace).not.toHaveBeenCalled()
  expect(view.get('[role="status"]').text()).toBe('已保存，可以记下一笔。')
  expect(view.get('output').text()).toBe('0')
  expect(note.element.value).toBe('')
  expect(date.element.value).toBe('2026-11-07')
  expect(view.get('.entry-date').text()).toBe('2026年11月7日 星期六')
  expect(view.find('.category-tile[aria-pressed="true"]').exists()).toBe(false)

  await view.get('.category-tile').trigger('click')
  await view.get('.keypad button').trigger('click')
  await view.get('button.entry-save').trigger('click')
  await flushPromises()
  await vi.advanceTimersByTimeAsync(300)
  await flushPromises()

  expect(mocks.create).toHaveBeenCalledTimes(2)
  expect(mocks.create.mock.calls[0]![0].requestId).not.toBe(mocks.create.mock.calls[1]![0].requestId)
  expect(mocks.create.mock.calls[1]![0]).toMatchObject({ businessDate: '2026-11-07', note: '' })
  view.unmount()
})

test('shows one network toast and retains the entry and request ID for retry', async () => {
  vi.useFakeTimers()
  const message = '网络异常，请检查网络后重试。'
  const errorToast = vi.spyOn(toast, 'error').mockReturnValue(0)
  mocks.create.mockRejectedValueOnce(new ApiError(0, message)).mockResolvedValueOnce({})
  const view = mount(EntryView, { attachTo: document.body })
  await flushPromises()

  await view.get('.category-tile').trigger('click')
  await view.get('.keypad button').trigger('click')
  const note = view.get<HTMLInputElement>('input[aria-label="备注"]')
  await note.setValue('午餐')
  const save = view.get('.entry-save-again')
  await save.trigger('click')
  await flushPromises()

  expect(errorToast).toHaveBeenCalledExactlyOnceWith(message)
  expect(note.element.value).toBe('午餐')
  expect(view.get('output[aria-label="输入金额"]').text()).toBe('7')
  const firstInput = mocks.create.mock.calls[0]?.[0]
  expect(firstInput).toMatchObject({ requestId: expect.any(String), note: '午餐', amount: 7 })

  await save.trigger('click')
  await flushPromises()
  expect(view.get('.entry-save-again').text()).toBe('已保存')
  await vi.advanceTimersByTimeAsync(300)
  await flushPromises()
  expect(mocks.create).toHaveBeenCalledTimes(2)
  expect(mocks.create.mock.calls[1]?.[0]).toEqual(firstInput)
  view.unmount()
})

test('entry privacy toggles the calculation without changing the draft', async () => {
  const pinia = createPinia()
  const view = mount(EntryView, { global: { plugins: [pinia] } })
  try {
    await flushPromises()
    await view.get('.category-tile').trigger('click')
    const selected = view.get('.category-tile.active').text()
    await view.get('.keypad button').trigger('click')
    expect(view.get('.amount-expression').text()).toBe('••••')
    await view.get('[aria-label="显示所有页面金额"]').trigger('click')
    expect(view.get('.amount-expression').text()).toBe('7')
    expect(useHomePreferencesStore(pinia).amountsMasked).toBe(false)
    await view.get('[aria-label="隐藏所有页面金额"]').trigger('click')
    expect(view.get('.amount-display').text()).not.toContain('7')
    expect(view.get('.category-tile.active').text()).toBe(selected)
    expect(mocks.create).not.toHaveBeenCalled()
  } finally {
    view.unmount()
  }
})

test('note input blurs on Enter and delays keypad restoration on blur so save stays steady', async () => {
  vi.useFakeTimers()
  const view = mount(EntryView, { attachTo: document.body })
  try {
    await flushPromises()
    const note = view.get<HTMLInputElement>('input[aria-label="备注"]')
    expect(view.find('.keypad').exists()).toBe(true)

    note.element.focus()
    await note.trigger('focus')
    expect(view.find('.keypad').exists()).toBe(false)

    await note.trigger('keydown', { key: 'Enter' })
    expect(document.activeElement).not.toBe(note.element)

    await note.trigger('blur')
    expect(view.find('.keypad').exists()).toBe(false)

    vi.advanceTimersByTime(120)
    await flushPromises()
    expect(view.find('.keypad').exists()).toBe(true)
  } finally {
    view.unmount()
  }
})
