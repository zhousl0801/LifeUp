import { mount } from '@vue/test-utils'
import { defineComponent, nextTick, ref } from 'vue'
import { expect, test } from 'vitest'
import SignedDecimalInput from './SignedDecimalInput.vue'

function mountInput(initial = '') {
  const value = ref(initial)
  const Host = defineComponent({
    components: { SignedDecimalInput },
    setup: () => ({ value }),
    template: `
      <div>
        <label for="rate-field">收入年增长率</label>
        <SignedDecimalInput id="rate-field" v-model="value" label="收入年增长率" />
      </div>
    `
  })

  const view = mount(Host, { attachTo: document.body })
  return { view, value }
}

test('preserves negative sign when toggling before typing or editing an existing negative value', async () => {
  const { view, value } = mountInput('')
  try {
    const toggle = view.get<HTMLButtonElement>('button.sign-toggle')
    const input = view.get<HTMLInputElement>('input')

    // Empty toggle does not emit bare "-"
    await toggle.trigger('click')
    expect(value.value).toBe('')
    expect(toggle.attributes('aria-pressed')).toBe('true')

    // Typing digits on decimal keyboard keeps the negative sign
    input.element.value = '2.5'
    await input.trigger('input')
    expect(value.value).toBe('-2.5')
    expect(input.element.value).toBe('2.5')

    // Editing an existing negative value keeps the negative sign
    input.element.value = '3.75'
    await input.trigger('input')
    expect(value.value).toBe('-3.75')
    expect(toggle.attributes('aria-pressed')).toBe('true')
  } finally {
    view.unmount()
  }
})

test('parses pasted sign prefixes and strips redundant signs from the visible input', async () => {
  const { view, value } = mountInput('-2.5')
  try {
    const toggle = view.get<HTMLButtonElement>('button.sign-toggle')
    const input = view.get<HTMLInputElement>('input')

    // Re-pasting the same signed value still strips "-" from the DOM input
    input.element.value = '-2.5'
    await input.trigger('input')
    expect(value.value).toBe('-2.5')
    expect(input.element.value).toBe('2.5')

    // Pasting a "+" prefix switches back to positive
    input.element.value = '+4.2'
    await input.trigger('input')
    expect(value.value).toBe('4.2')
    expect(input.element.value).toBe('4.2')
    expect(toggle.attributes('aria-pressed')).toBe('false')
  } finally {
    view.unmount()
  }
})

test('associates external label with the text input instead of triggering sign toggle', async () => {
  const { view, value } = mountInput('2.5')
  try {
    const label = view.get<HTMLLabelElement>('label')
    const toggle = view.get<HTMLButtonElement>('button.sign-toggle')
    const input = view.get<HTMLInputElement>('input')

    expect(label.element.control).toBe(input.element)
    label.element.click()
    await nextTick()

    expect(toggle.attributes('aria-pressed')).toBe('false')
    expect(value.value).toBe('2.5')
  } finally {
    view.unmount()
  }
})
