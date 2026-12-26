import { defineConfig } from 'vite'
export default defineConfig({
  build: {
    target: 'es2023',
    license: { fileName: 'third-party-licenses/web-dependencies.md' },
    rolldownOptions: {
      onLog(level, log, handler) {
        if (log.code === 'MODULE_LEVEL_DIRECTIVE' && log.message.includes('use client')) return
        handler(level, log)
      },
    },
  },
})
