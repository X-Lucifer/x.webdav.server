import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { resolve } from 'path'

export default defineConfig({
  base: '/admin/',
  plugins: [vue()],
  resolve: {
    alias: { '@': resolve(__dirname, 'src') }
  },
  server: {
    port: 5173,
    proxy: {
      '/api': {
        target: 'https://localhost:19090',
        changeOrigin: true,
        secure: false
      }
    }
  },
  build: {
    outDir: '../X.WebDAV.Server/wwwroot/admin',
    emptyOutDir: true
  }
})
