import { mount, flushPromises } from '@vue/test-utils'
import { beforeEach, expect, test, vi } from 'vitest'
import MineView from './MineView.vue'

vi.mock('vue-router', () => ({
  RouterLink: { props: ['to'], template: '<a :href="to"><slot /></a>' },
  useRoute: () => ({ name: 'mine', query: {} }),
  useRouter: () => ({ push: vi.fn(), replace: vi.fn() })
}))
import { profileStorageKey } from '../utils/profile'
import { initializeTheme, setThemeMode } from '../utils/theme'

beforeEach(() => {
  localStorage.clear()
  initializeTheme()
  setThemeMode('system')
})

const mountOptions = {
  global: {
    stubs: {
      RouterLink: { props: ['to'], template: '<a :href="to"><slot /></a>' }
    }
  }
}

test('salary profile entry opens the detail page', () => {
  const view = mount(MineView, mountOptions)

  const rows = view.findAll('.list-box .list-row')
  expect(rows[0]!.text()).toContain('头像与昵称')
  expect(rows[1]!.text()).toContain('工资档案')

  const link = view.findAll('a').find(item => item.text().includes('工资档案'))!
  expect(link.attributes('href')).toBe('/salary')
  expect(link.text()).toContain('查看')
  expect(view.find('.salary-card').exists()).toBe(false)
  view.unmount()
})

test('shortcuts auto-entry link appears above backup in data management', () => {
  const view = mount(MineView, mountOptions)

  const links = view.findAll('.list-box a.list-row')
  const shortcutsIndex = links.findIndex(item => item.text().includes('快捷指令自动记账'))
  const backupIndex = links.findIndex(item => item.text().includes('数据导出与备份'))
  expect(shortcutsIndex).toBeGreaterThanOrEqual(0)
  expect(backupIndex).toBeGreaterThan(shortcutsIndex)
  expect(links[shortcutsIndex]!.attributes('href')).toBe('/shortcuts')
  view.unmount()
})

test('theme setting provides independent native radio groups and updates the row', async () => {
  const view = mount(MineView, mountOptions)
  try {
    const themeRow = view.findAll('button').find((button) => button.text().startsWith('主题配色'))!
    expect(themeRow.text()).toContain('币安金 · 跟随系统')
    await themeRow.trigger('click')
    await flushPromises()

    function options(groupName: string) {
      const group = [...document.querySelectorAll('.sheet fieldset')]
        .find((fieldset) => fieldset.querySelector('legend')?.textContent === groupName)!
      return [...group.querySelectorAll<HTMLInputElement>('input[type="radio"]')]
    }

    function option(radios: HTMLInputElement[], label: string) {
      return radios.find((radio) => radio.labels?.[0]?.textContent?.includes(label))!
    }

    const modes = options('外观模式')
    const presets = options('主题风格')
    expect(modes).toHaveLength(3)
    expect(presets).toHaveLength(6)
    expect(option(modes, '跟随系统').checked).toBe(true)
    expect(option(presets, '币安金').checked).toBe(true)

    option(modes, '暗色').click()
    const wise = option(presets, '北欧青柠')
    wise.click()
    await flushPromises()

    expect(option(modes, '暗色').checked).toBe(true)
    expect(wise.checked).toBe(true)
    expect(document.documentElement.dataset.colorScheme).toBe('dark')
    expect(document.documentElement.dataset.theme).toBe('wise')
    expect(themeRow.text()).toContain('北欧青柠 · 暗色')

    option(modes, '亮色').click()
    await flushPromises()

    expect(wise.checked).toBe(true)
    expect(document.documentElement.dataset.colorScheme).toBe('light')
    expect(document.documentElement.dataset.theme).toBe('wise')
    expect(themeRow.text()).toContain('北欧青柠 · 亮色')
  } finally {
    view.unmount()
  }
})

test('profile name is saved locally and shown in the settings row', async () => {
  const view = mount(MineView, mountOptions)
  await flushPromises()

  const profileRow = view.findAll('button').find((button) => button.text().includes('头像与昵称'))!
  expect(profileRow.text()).toContain('LifeUp')
  expect(profileRow.find('.default-avatar').exists()).toBe(true)

  await profileRow.trigger('click')
  await flushPromises()

  const input = document.querySelector<HTMLInputElement>('.sheet .profile-field input')!
  input.value = ' 小明 '
  input.dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()

  document.querySelector<HTMLButtonElement>('.sheet .profile-save')!.click()
  await flushPromises()

  expect(JSON.parse(localStorage.getItem(profileStorageKey)!) as { name: string }).toMatchObject({ name: '小明' })
  expect(view.text()).toContain('小明')

  await view.findAll('button').find((button) => button.text().includes('头像与昵称'))!.trigger('click')
  await flushPromises()
  expect(document.querySelector<HTMLInputElement>('.sheet .profile-field input')!.value).toBe('小明')

  view.unmount()
})

test('tabbing from the selected final radio group wraps focus to the sheet close button', async () => {
  const view = mount(MineView, mountOptions)
  const visible = vi.spyOn(HTMLElement.prototype, 'offsetWidth', 'get').mockReturnValue(20)
  try {
    await view.findAll('button').find((button) => button.text().startsWith('主题配色'))!.trigger('click')
    await flushPromises()
    const selected = document.querySelector<HTMLInputElement>('input[name="theme-preset"]:checked')!
    const close = document.querySelector<HTMLButtonElement>('.sheet .sheet-close')!

    selected.focus()
    const tab = new KeyboardEvent('keydown', { key: 'Tab', bubbles: true, cancelable: true })
    selected.dispatchEvent(tab)
    expect(tab.defaultPrevented).toBe(true)
    expect(document.activeElement).toBe(close)

    close.dispatchEvent(new KeyboardEvent('keydown', { key: 'Tab', shiftKey: true, bubbles: true, cancelable: true }))
    expect(document.activeElement).toBe(selected)
  } finally {
    visible.mockRestore()
    view.unmount()
  }
})
