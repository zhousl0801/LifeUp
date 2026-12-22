import { mount } from '@vue/test-utils'
import { expect, test } from 'vitest'
import { fireFixture } from '../test/fireFixture'
import FireInsightsCard from './FireInsightsCard.vue'

test('keeps card lightweight and shows stage details, covered categories and all suggestions in drawer', async () => {
  const insights = {
    stage: '加速期',
    headline: '被动月薪 ¥2,310，已覆盖房租。',
    coveredCategories: ['房租', '交通'],
    suggestions: [
      { badge: '支出杠杆', text: '目标本金减少 ¥15 万，自由时间提前 9 个月。' },
      { badge: '阶段捷径', text: '先达成 Lean FIRE 需 ¥117 万。' },
      { badge: 'Coast 捷径', text: '保持复利无需追加本金。' },
      { badge: '收益试算', text: '年化提升 1% 可提前 14 个月。' }
    ]
  }
  const view = mount(FireInsightsCard, {
    attachTo: document.body,
    props: { insights, expenseWindowMonths: 12, amountsMasked: false }
  })
  try {
    expect(view.text()).toContain('加速期')
    expect(view.text()).toContain('¥15 万')
    expect(view.text()).not.toContain('房租')
    expect(view.text()).not.toContain('近 12 月账单')
    expect(view.text()).not.toContain('收益试算')

    await view.get('.more-btn').trigger('click')
    const dialog = document.body.querySelector('[role="dialog"]')!
    expect(dialog.textContent).toContain('近 12 月账单')
    expect(dialog.textContent).toContain('被动月薪 ¥2,310')
    expect(dialog.textContent).toContain('房租')
    expect(dialog.textContent).toContain('交通')
    expect(dialog.querySelectorAll('.suggestions li')).toHaveLength(4)
    expect(dialog.textContent).toContain('年化提升 1%')

    await view.setProps({ amountsMasked: true })
    expect(view.text()).toContain('目标本金减少 ••••，自由时间提前 9 个月')
    expect(view.text()).not.toContain('¥15 万')
    expect(dialog.textContent).toContain('被动月薪 ••••')
    expect(dialog.textContent).not.toContain('¥2,310')
    expect(dialog.textContent).not.toContain('¥117 万')
  } finally {
    view.unmount()
  }
})

test('hides more button when there is no extra drawer content and falls back to headline', async () => {
  const onlySuggestion = mount(FireInsightsCard, {
    props: {
      insights: {
        stage: '起步期',
        headline: '',
        coveredCategories: [],
        suggestions: [{ badge: '支出杠杆', text: '目标本金减少 ¥10 万。' }]
      },
      expenseWindowMonths: 0,
      amountsMasked: false
    }
  })
  expect(onlySuggestion.find('.more-btn').exists()).toBe(false)
  expect(onlySuggestion.text()).toContain('目标本金减少 ¥10 万。')
  onlySuggestion.unmount()

  const headlineWithCovered = mount(FireInsightsCard, {
    props: {
      insights: {
        stage: '已自由',
        headline: '被动月薪已覆盖全部支出。',
        coveredCategories: ['餐饮'],
        suggestions: []
      },
      expenseWindowMonths: 3,
      amountsMasked: false
    }
  })
  expect(headlineWithCovered.text()).toContain('被动月薪已覆盖全部支出。')
  expect(headlineWithCovered.find('.more-btn').exists()).toBe(true)
  headlineWithCovered.unmount()

  const headlineOnly = mount(FireInsightsCard, {
    props: {
      insights: { ...fireFixture.insights, coveredCategories: [], suggestions: [] },
      expenseWindowMonths: 3,
      amountsMasked: false
    }
  })
  expect(headlineOnly.find('.more-btn').exists()).toBe(false)
  headlineOnly.unmount()
})
