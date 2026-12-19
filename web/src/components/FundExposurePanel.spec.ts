import { mount } from '@vue/test-utils'
import { expect, test, vi } from 'vitest'
import FundExposurePanel from './FundExposurePanel.vue'
import { fetchFundExposure } from '../api/funds'

vi.mock('../api/funds', () => ({ fetchFundExposure: vi.fn() }))

test('keeps portfolio weights when filtering shared positions', async () => {
  const source = { fund: '主动基金', code: '100001', date: '2026-03-31', percent: 5, amount: 10 }
  vi.mocked(fetchFundExposure).mockResolvedValue({
    mode: 'full', reports: [], total: 500, uncovered: 380, warnings: [],
    items: [
      { kind: 'index', key: 'QQQ', name: '纳指组合 · QQQ', amount: 100,
        sources: [{ ...source, date: null, code: '159509', benchmark: '纳斯达克科技市值加权指数', percent: 100, amount: 100 }] },
      { kind: 'stock', key: '116.00700', name: '腾讯控股', amount: 20,
        sources: [source, { ...source, code: '100002' }] }
    ]
  })
  vi.useFakeTimers()
  const wrapper = mount(FundExposurePanel, { props: { positionIds: new Set(['a']) } })
  try {
    await vi.advanceTimersByTimeAsync(210)
    expect(wrapper.text()).toContain('24.00%')
    expect(wrapper.text()).toContain('QQQ')
    expect(wrapper.get('.source').text()).toContain('纳斯达克科技市值加权指数')
    await wrapper.get('nav button:last-child').trigger('click')
    expect(wrapper.text()).not.toContain('QQQ')
    expect(wrapper.get('summary').text()).toContain('4.00%')
    expect(wrapper.findAll('.source')).toHaveLength(2)
  } finally {
    wrapper.unmount()
    vi.useRealTimers()
  }
})

test('defaults to full reports and clears them when switching to latest holdings', async () => {
  vi.mocked(fetchFundExposure).mockReset().mockResolvedValueOnce({
    mode: 'full', total: 100, uncovered: 100, items: [], warnings: [],
    reports: [{ code: '018147', fund: '建信新兴市场', date: '2026-06-30', count: 22, percent: 81.62,
      documentId: 'AN123', fromPdf: false }]
  }).mockResolvedValueOnce({
    mode: 'latest', total: 100, uncovered: 100, warnings: [], reports: [], items: []
  })
  vi.useFakeTimers()
  const wrapper = mount(FundExposurePanel, { props: { positionIds: new Set(['p']) } })
  try {
    await vi.advanceTimersByTimeAsync(210)
    expect(vi.mocked(fetchFundExposure).mock.calls[0]?.[2]).toBe('full')
    expect(wrapper.text()).toContain('2026 年半年报')
    expect(wrapper.get('.periods a').attributes('href')).toContain('H2_AN123_1.pdf')
    await wrapper.get('.modes button').trigger('click')
    expect(wrapper.find('.periods').exists()).toBe(false)
    await vi.advanceTimersByTimeAsync(210)
    expect(vi.mocked(fetchFundExposure).mock.calls[1]?.[2]).toBe('latest')
    expect(wrapper.text()).toContain('前十大股票')
  } finally {
    wrapper.unmount()
    vi.useRealTimers()
  }
})
