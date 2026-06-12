<template>
  <n-config-provider :theme="theme.naiveTheme">
    <n-message-provider>
      <n-dialog-provider>
        <n-notification-provider>
          <router-view />
          <GlobalFooter />
        </n-notification-provider>
      </n-dialog-provider>
    </n-message-provider>
  </n-config-provider>
</template>

<script setup lang="ts">
import GlobalFooter from './components/GlobalFooter.vue'
import { useThemeStore } from './stores/theme'
const theme = useThemeStore()
</script>
