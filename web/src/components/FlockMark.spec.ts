import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import FlockMark from './FlockMark.vue'

describe('flock mark', () => {
  it('is one image named flock, so screen readers hear the name once', () => {
    const wrapper = mount(FlockMark)

    const logo = wrapper.get('svg')
    expect(logo.attributes('role')).toBe('img')
    expect(logo.attributes('aria-label')).toBe('flock')
    expect(wrapper.text()).toBe('')
  })

  it('draws the herd walking in a tick beside the wordmark', () => {
    const wrapper = mount(FlockMark)

    expect(wrapper.find('[data-part=herd]').exists()).toBe(true)
    expect(wrapper.find('[data-part=wordmark]').exists()).toBe(true)
  })
})
