import vue from '@vitejs/plugin-vue'
import { VitePWA } from 'vite-plugin-pwa'
import { defineConfig } from 'vitest/config'

export default defineConfig({
  plugins: [vue(), VitePWA({ injectRegister: null })],
  test: {
    environment: 'jsdom',
    passWithNoTests: true
  }
})
