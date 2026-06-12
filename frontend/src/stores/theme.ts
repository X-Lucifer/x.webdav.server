import { defineStore } from 'pinia'
import { ref, computed, watch } from 'vue'
import { useOsTheme, darkTheme, lightTheme } from 'naive-ui'
import type { GlobalTheme } from 'naive-ui'

const mutedLight: GlobalTheme = {
  ...lightTheme,
  common: {
    ...lightTheme.common,
    bodyColor: '#f0f2f5',
    cardColor: '#f6f7f9',
    baseColor: '#e8eaed',
    tableColor: '#f6f7f9',
    tableColorHover: '#eff1f4',
    tableHeaderColor: '#f0f2f5',
    inputColor: '#e8eaed',
    modalColor: '#f6f7f9',
    popoverColor: '#f6f7f9'
  }
}

export const useThemeStore = defineStore('theme', () => {
  const osTheme = useOsTheme()
  const stored = localStorage.getItem('theme') as 'light' | 'dark' | 'auto' | null
  const mode = ref<'light' | 'dark' | 'auto'>(stored || 'auto')

  const naiveTheme = computed<GlobalTheme | null>(() => {
    if (mode.value === 'dark') return darkTheme
    if (mode.value === 'auto') return osTheme.value === 'dark' ? darkTheme : mutedLight
    return mutedLight
  })

  const isDark = computed(() => mode.value === 'dark' || (mode.value === 'auto' && osTheme.value === 'dark'))

  watch(mode, v => localStorage.setItem('theme', v))

  function toggle() {
    mode.value = mode.value === 'dark' ? 'light' : 'dark'
  }

  return { mode, naiveTheme, isDark, toggle }
})
