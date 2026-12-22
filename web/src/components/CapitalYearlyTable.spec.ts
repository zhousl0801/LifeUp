import { mount } from '@vue/test-utils'
import { expect, test } from 'vitest'
import type { CapitalYearRow } from '../types/capital'
import CapitalYearlyTable from './CapitalYearlyTable.vue'

const years: CapitalYearRow[] = [
  {
    year: 2026,
    yearEndCapital: 384_050,
    netSavings: 9_000,
    providentDeposit: 4_000,
    return: 0,
    total: 13_000,
    isGoalYear: false
  },
  {
    year: 2033,
    yearEndCapital: 1_000_000,
    netSavings: 100_000,
    providentDeposit: 20_000,
    return: 50_000,
    total: 170_000,
    isGoalYear: true
  }
]

test('collapses by default, omits repeated notes, and expands year rows with bonus note', async () => {
  const view = mount(CapitalYearlyTable, {
    props: { years, etaMonth: '2033-06', targetAmount: 1_000_000, amountsMasked: false }
  })

  expect(view.find('.table-toggle').text()).toContain('查看年度明细')
  expect(view.findAll('.row-main')).toHaveLength(0)
  expect(view.text()).not.toContain('预计 2033 年 6 月达成')
  expect(view.text()).not.toContain('四舍五入')
  expect(view.text()).not.toContain('每年积累')

  await view.get('.table-toggle').trigger('click')
  expect(view.find('.table-toggle').text()).toContain('收起年度明细')
  expect(view.findAll('.row-main')).toHaveLength(2)
  expect(view.find('.goal').text()).toContain('达成')
  expect(view.text()).not.toContain('净储蓄含年终奖')

  await view.findAll('.row-main')[0]!.trigger('click')

  expect(view.find('.details').text()).toContain('净储蓄')
  expect(view.find('.details').text()).toContain('9,000.00')
  expect(view.find('.details').text()).toContain('4,000.00')
  expect(view.find('.details').text()).toContain('净储蓄含年终奖')
})

test('appends a goal row when the goal is beyond the visible years', async () => {
  const view = mount(CapitalYearlyTable, {
    props: {
      years: years.filter((row) => !row.isGoalYear),
      etaMonth: '2033-06',
      targetAmount: 1_000_000,
      amountsMasked: false
    }
  })

  await view.get('.table-toggle').trigger('click')
  const rows = view.findAll('.row-main')
  expect(rows).toHaveLength(2)
  expect(rows[1]!.text()).toContain('2033')
  expect(rows[1]!.text()).toContain('达成')
})

test('masks amounts when requested', async () => {
  const view = mount(CapitalYearlyTable, {
    props: { years, etaMonth: '2033-06', targetAmount: 1_000_000, amountsMasked: true }
  })

  await view.get('.table-toggle').trigger('click')
  expect(view.text()).not.toContain('384,050.00')
  expect(view.text()).toContain('¥••••')
})

test('shows FIRE cashflow and freedom in expanded years and masks only the amount', async () => {
  const view = mount(CapitalYearlyTable, {
    props: {
      years: [{ ...years[0]!, passiveMonthlyCashflow: 2300, freedomPercent: 38.3 }],
      etaMonth: null, targetAmount: 1800000, amountsMasked: true, isFireMode: true
    }
  })
  await view.get('.table-toggle').trigger('click')
  await view.get('.row-main').trigger('click')
  expect(view.get('.details').text()).toContain('年末每月可提取 ••••')
  expect(view.get('.details').text()).toContain('38.3%')
  expect(view.text()).not.toContain('2,300.00')
})
