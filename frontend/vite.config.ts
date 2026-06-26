import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { resolve } from 'path'
import compression from 'vite-plugin-compression'

export default defineConfig({
  base: '/admin/',
  plugins: [
    vue(),
    compression({ algorithm: 'gzip', ext: '.gz', threshold: 10240, deleteOriginalAssets: false }),
    compression({ algorithm: 'brotliCompress', ext: '.br', threshold: 10240, deleteOriginalAssets: false })
  ],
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
    outDir: 'dist',
    emptyOutDir: true,
    rollupOptions: {
      output: {
        manualChunks: {
          'naive-ui': ['naive-ui', '@vicons/ionicons5'],
          'vue-vendor': ['vue', 'vue-router', 'pinia'],
          'utils': ['axios']
        }
      }
    }
  }
})