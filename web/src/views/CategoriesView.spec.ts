// @vitest-environment jsdom
import { flushPromises, mount } from '@vue/test-utils'
import { nextTick } from 'vue'
import { afterEach, describe, expect, it, vi } from 'vitest'
import CategoriesView from './CategoriesView.vue'
import { deleteCategory, fetchCategories, reorderCategories, updateCategory } from '../api/categories'
import type { EntryCategory } from '../types/category'

vi.mock('../api/categories')
vi.mock('vue-router', () => ({ useRouter: () => ({}) }))

const categories: EntryCategory[] = [
  { id: 'fixed', name: '固定', isGroup: true, sortOrder: 0, kind: 'expense', isActive: true, systemKey: null },
  { id: 'necessary', name: '必要', isGroup: true, sortOrder: 1, kind: 'expense', isActive: true, systemKey: null },
  { id: 'rent', name: '房租', parentId: 'fixed', sortOrder: 0, kind: 'expense', isActive: true, systemKey: null, entryCount: 0 },
  { id: 'dining', name: '餐饮', parentId: 'necessary', sortOrder: 0, kind: 'expense', isActive: true, systemKey: null, entryCount: 3 },
  { id: 'transport', name: '交通', parentId: 'necessary', sortOrder: 1, kind: 'expense', isActive: false, systemKey: null, entryCount: 2 },
  { id: 'earnings', name: '工作', isGroup: true, sortOrder: 0, kind: 'income', isActive: true, systemKey: null },
  { id: 'salary', name: '工资', parentId: 'earnings', sortOrder: 0, kind: 'income', isActive: true, systemKey: 'salary' }
]

function mountPage() {
  vi.mocked(fetchCategories).mockResolvedValue(categories)
  vi.mocked(deleteCategory).mockResolvedValue()
  vi.mocked(reorderCategories).mockResolvedValue()
  vi.mocked(updateCategory).mockImplementation(async (id, input) => ({
    ...categories.find(category => category.id === id)!,
    ...input
  }))
  return mount(CategoriesView, { attachTo: document.body, global: { stubs: { Teleport: true } } })
}

async function pointer(element: Element, type: string, x: number, y: number) {
  const event = new MouseEvent(type, { bubbles: true, button: 0, clientX: x, clientY: y })
  Object.defineProperty(event, 'pointerId', { value: 1 })
  element.dispatchEvent(event)
  await nextTick()
}

afterEach(() => {
  vi.clearAllMocks()
  vi.restoreAllMocks()
  vi.useRealTimers()
})

describe('分类管理', () => {
  it('保存所选图标，并在改名时保留图标', async () => {
    const wrapper = mountPage()
    try {
      await flushPromises()
      await wrapper.get('button[aria-label="更换 房租 的图标"]').trigger('click')
      let finishSave!: (value: EntryCategory) => void
      vi.mocked(updateCategory).mockReturnValueOnce(new Promise(resolve => { finishSave = resolve }))
      await wrapper.get('button[aria-label="礼物"]').trigger('click')
      expect(wrapper.get('.category-icon-grid + [role="status"]').text()).toBe('正在保存图标…')
      expect(wrapper.get('button[aria-label="礼物"]').attributes('disabled')).toBeDefined()
      finishSave({ ...categories[2]!, iconKey: '1f381' })
      await flushPromises()
      expect(updateCategory).toHaveBeenLastCalledWith('rent', { name: '房租', isActive: true, iconKey: '1f381' })

      await wrapper.get('[data-category-id="rent"] .category-name').trigger('click')
      await wrapper.get('input[type="text"]').setValue('住房')
      await wrapper.get('form').trigger('submit')
      await flushPromises()
      expect(updateCategory).toHaveBeenLastCalledWith('rent', {
        name: '住房', isActive: true, parentId: undefined, iconKey: '1f381'
      })
    } finally {
      wrapper.unmount()
    }
  })

  it('确认后物理删除暂无记录的二级分类', async () => {
    const wrapper = mountPage()
    try {
      await flushPromises()
      await wrapper.get('[data-category-id="rent"] .category-name').trigger('click')
      await wrapper.get('.category-delete').trigger('click')
      expect(wrapper.text()).toContain('删除「房租」？')
      expect(wrapper.text()).toContain('该分类下暂无记账记录，删除后将永久移除。')
      expect(deleteCategory).not.toHaveBeenCalled()
      await wrapper.get('.confirm-button.danger').trigger('click')
      await flushPromises()
      expect(deleteCategory).toHaveBeenCalledWith('rent')
      expect(wrapper.find('[data-category-id="rent"]').exists()).toBe(false)
      expect(wrapper.text()).toContain('已删除「房租」')
      expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
    } finally {
      wrapper.unmount()
    }
  })

  it('有历史记录时引导一键停用并保留笔数', async () => {
    const wrapper = mountPage()
    try {
      await flushPromises()
      await wrapper.get('[data-category-id="dining"] .category-name').trigger('click')
      await wrapper.get('.category-delete').trigger('click')
      expect(wrapper.text()).toContain('无法直接删除「餐饮」')
      expect(wrapper.text()).toContain('该分类下有 3 笔历史记录。')
      expect(wrapper.get('.confirm-button').text()).toBe('改为停用')
      await wrapper.get('.confirm-button').trigger('click')
      await flushPromises()
      expect(updateCategory).toHaveBeenCalledWith('dining', { name: '餐饮', isActive: false })
      expect(deleteCategory).not.toHaveBeenCalled()
      expect(wrapper.text()).toContain('已停用「餐饮」')
      await wrapper.get('[data-category-id="dining"] .category-name').trigger('click')
      expect(wrapper.text()).toContain('该分类下有 3 笔历史记录，已停用且不能删除')
    } finally {
      wrapper.unmount()
    }
  })

  it('已停用且有记录时直接说明删除限制', async () => {
    const wrapper = mountPage()
    try {
      await flushPromises()
      await wrapper.get('[data-category-id="transport"] .category-name').trigger('click')
      expect(wrapper.text()).toContain('该分类下有 2 笔历史记录，已停用且不能删除')
      expect(wrapper.find('.category-delete').exists()).toBe(false)
    } finally {
      wrapper.unmount()
    }
  })

  it('工资分类仅显示系统分类提示', async () => {
    const wrapper = mountPage()
    try {
      await flushPromises()
      await wrapper.get('button[aria-pressed="false"]').trigger('click')
      await wrapper.get('[data-category-id="salary"] .category-name').trigger('click')
      expect(wrapper.text()).toContain('系统自动记账分类，不支持停用或删除')
      expect(wrapper.find('.category-delete').exists()).toBe(false)
    } finally {
      wrapper.unmount()
    }
  })

  it('删除冲突后读取最新笔数并保留编辑内容', async () => {
    const wrapper = mountPage()
    try {
      await flushPromises()
      await wrapper.get('[data-category-id="rent"] .category-name').trigger('click')
      await wrapper.get('input[type="text"]').setValue('住房')
      vi.mocked(deleteCategory).mockRejectedValueOnce(new Error('该分类下有 1 笔历史记录，不能直接删除，请改为停用。'))
      vi.mocked(fetchCategories).mockResolvedValueOnce(categories.map(category =>
        category.id === 'rent' ? { ...category, entryCount: 1 } : category))
      await wrapper.get('.category-delete').trigger('click')
      await wrapper.get('.confirm-button').trigger('click')
      await flushPromises()
      expect(fetchCategories).toHaveBeenCalledTimes(2)
      expect(fetchCategories).toHaveBeenLastCalledWith({ fresh: true })
      expect(wrapper.get<HTMLInputElement>('input[type="text"]').element.value).toBe('住房')
      await wrapper.get('.category-delete').trigger('click')
      expect(wrapper.text()).toContain('该分类下有 1 笔历史记录。')
    } finally {
      wrapper.unmount()
    }
  })

  it('长按后将二级分类插入目标卡片的指示线位置', async () => {
    const wrapper = mountPage()
    try {
      await flushPromises()
      vi.useFakeTimers()
      const handle = wrapper.get('button[aria-label="移动 房租"]')
      const target = wrapper.get('[data-category-id="transport"]')
      vi.spyOn(target.element, 'getBoundingClientRect').mockReturnValue({ top: 100, height: 44 } as DOMRect)
      vi.stubGlobal('requestAnimationFrame', () => 1)
      Object.defineProperty(document, 'elementFromPoint', { configurable: true, value: () => target.element })
      await pointer(handle.element, 'pointerdown', 40, 20)
      await vi.advanceTimersByTimeAsync(350)
      await pointer(handle.element, 'pointermove', 40, 110)
      expect(target.classes()).toContain('insert-before')
      await pointer(handle.element, 'pointerup', 40, 110)
      await flushPromises()
      expect(reorderCategories).toHaveBeenLastCalledWith('expense', ['dining', 'rent', 'transport'], {
        isGroup: false, parentId: 'necessary', movingId: 'rent', sourceParentId: 'fixed'
      })
    } finally {
      Reflect.deleteProperty(document, 'elementFromPoint')
      vi.unstubAllGlobals()
      wrapper.unmount()
    }
  })
})
