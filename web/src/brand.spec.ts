import { describe, expect, it } from 'vitest'
import page from '../index.html?raw'
import manifestText from '../public/site.webmanifest?raw'

const publicFiles = Object.keys(import.meta.glob('../public/*', { query: '?url' })).map((path) =>
  path.replace('../public', ''),
)

describe('favicon set', () => {
  const links = [...page.matchAll(/<link [^>]*href="([^"]+)"/g)].map((m) => m[1])

  it.each(['/favicon.svg', '/favicon.ico', '/apple-touch-icon.png', '/site.webmanifest'])(
    'the page links %s and it is published',
    (href) => {
      expect(links).toContain(href)
      expect(publicFiles).toContain(href)
    },
  )

  it('lists only icons that are published in the web manifest', () => {
    const manifest = JSON.parse(manifestText) as { icons: { src: string }[] }

    expect(manifest.icons.length).toBeGreaterThan(0)
    for (const icon of manifest.icons) expect(publicFiles).toContain(icon.src)
  })
})
