import { mount } from '@vue/test-utils'
import { expect, test } from 'vitest'
import { fireFixture } from '../test/fireFixture'
import FireInsightsCard from './FireInsightsCard.vue'

test('keeps card lightweight and shows stage details, covered categories and all suggestions in drawer', async () => {
  const insights = {
    stage: '加速期',
    headline: '按当前假设，预计再过 1 年 10 个月达到半退休。',
    coveredCategories: ['房租', '交通'],
    suggestions: [
      { badge: '支出试算', text: '若每月少支出 ¥500（同时调低当前和退休目标支出），目标本金减少 ¥15 万，预计可提前 9 个月实现财务自由。' },
      { badge: 'Lean 假设', text: '若按 Lean 支出假设（¥3,900/月），预计 2031 年 1 月达成。' },
      { badge: 'Coast 假设', text: '按当前收益率与支出假设，预计 2029 年 1 月达成 Coast FIRE。' },
      { badge: '收益试算', text: '若投资年化按 5% 假设试算（较当前 +1 个百分点），预计可提前 14 个月实现财务自由。' }
    ]
  }
  const view = mount(FireInsightsCard, {
    attachTo: document.body,
    props: { insights, expenseWindowMonths: 12, amountsMasked: false }
  })
  try {
    expect(view.text()).toContain('加速期')
    expect(view.text()).toContain('¥500')
    expect(view.text()).toContain('¥15 万')
    expect(view.get('.more-btn').text()).toBe('更多建议 ›')
    expect(view.text()).not.toContain('房租')
    expect(view.text()).not.toContain('近 12 月账单')
    expect(view.text()).not.toContain('收益试算')

    await view.get('.more-btn').trigger('click')
    const dialog = document.body.querySelector('[role="dialog"]')!
    expect(dialog.textContent).toContain('自由加速建议')
    expect(dialog.textContent).toContain('近 12 月账单')
    expect(dialog.textContent).toContain('达到半退休')
    expect(dialog.textContent).toContain('估算可覆盖：')
    expect(dialog.textContent).toContain('房租')
    expect(dialog.textContent).toContain('交通')
    expect(dialog.querySelectorAll('.suggestions li')).toHaveLength(4)
    expect(dialog.textContent).toContain('收益试算')

    await view.setProps({ amountsMasked: true })
    expect(view.text()).toContain('若每月少支出 ••••（同时调低当前和退休目标支出），目标本金减少 ••••，预计可提前 9 个月实现财务自由。')
    expect(view.text()).not.toContain('¥500')
    expect(view.text()).not.toContain('¥15 万')
    expect(dialog.textContent).toContain('••••/月')
    expect(dialog.textContent).not.toContain('¥3,900')
  } finally {
    view.unmount()
  }
})

test('uses 阶段详情 when only stage info exists and hides more button when there is no extra drawer content', async () => {
  const onlySuggestion = mount(FireInsightsCard, {
    props: {
      insights: {
        stage: '起步期',
        headline: '',
        coveredCategories: [],
        suggestions: [{ badge: '支出试算', text: '目标本金减少 ¥10 万。' }]
      },
      expenseWindowMonths: 0,
      amountsMasked: false
    }
  })
  expect(onlySuggestion.find('.more-btn').exists()).toBe(false)
  expect(onlySuggestion.text()).toContain('目标本金减少 ¥10 万。')
  onlySuggestion.unmount()

  const headlineWithCovered = mount(FireInsightsCard, {
    attachTo: document.body,
    props: {
      insights: {
        stage: '半自由期',
        headline: '已跨过半退休线，按当前提取率估算已超过半数目标开销。',
        coveredCategories: ['餐饮'],
        suggestions: []
      },
      expenseWindowMonths: 3,
      amountsMasked: false
    }
  })
  try {
    expect(headlineWithCovered.text()).toContain('已跨过半退休线')
    expect(headlineWithCovered.get('.more-btn').text()).toBe('阶段详情 ›')
    await headlineWithCovered.get('.more-btn').trigger('click')
    const dialog = document.body.querySelector('[role="dialog"]')!
    expect(dialog.textContent).toContain('阶段详情')
    expect(dialog.textContent).toContain('餐饮')
  } finally {
    headlineWithCovered.unmount()
  }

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
