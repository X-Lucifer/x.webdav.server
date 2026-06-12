<template>
  <footer class="global-footer" :style="footerStyle">
    <span class="copyright">Copyright &copy; Lucifer. All rights reserved.</span>
    <a href="https://github.com/X-Lucifer" target="_blank" rel="noopener" class="github-link" title="GitHub">
      <n-icon size="20"><LogoGithub /></n-icon>
    </a>
  </footer>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useRoute } from 'vue-router'
import { NIcon, useThemeVars } from 'naive-ui'
import { LogoGithub } from '@vicons/ionicons5'

const route = useRoute()
const themeVars = useThemeVars()

const sidebarWidth = 220
const topLevelRoutes = ['/login']
const isFullWidth = computed(() => topLevelRoutes.includes(route.path))

const footerStyle = computed(() => ({
  color: themeVars.value.textColor3,
  left: isFullWidth.value ? '0' : `${sidebarWidth}px`
}))
</script>

<style>
.global-footer {
  position: fixed; bottom: 20px; left: 0; right: 0; z-index: 100;
  display: flex; align-items: center; justify-content: center; gap: 10px;
  height: 36px; font-size: 13px;
}
.github-link {
  display: flex; align-items: center; transition: color 0.2s;
  color: var(--n-text-color-3);
}
.github-link:hover {
  color: var(--n-text-color);
}

@media (max-width: 767px) {
  .global-footer { left: 0 !important; height: 32px; font-size: 11px; gap: 8px; bottom: 12px; }
  .copyright { white-space: nowrap; }
}
</style>
