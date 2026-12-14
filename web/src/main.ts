import { createPinia } from 'pinia'
import { createApp } from 'vue'
import './styles/color-tokens.css'
import './styles/tokens.css'
import './style.css'
import './styles/investment-hero.css'
import App from './App.vue'
import router from './router'
import { scheduleChunkRecovery } from './utils/chunkRecovery'
import { initializeTheme } from './utils/theme'

window.addEventListener('vite:preloadError', (event) => {
  // Vite only rethrows the original import error if this event stays uncancelled.
  scheduleChunkRecovery((event as Event & { payload?: unknown }).payload)
})

initializeTheme()

const app = createApp(App)

app.use(createPinia())
app.use(router)
app.mount('#app')
