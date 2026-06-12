<template>
  <n-layout has-sider class="layout">
    <n-layout-sider bordered collapse-mode="transform" :collapsed-width="0" :width="220" :collapsed="collapsed" :native-scrollbar="false" @collapse="collapsed = true" @expand="collapsed = false">
      <n-menu :collapsed-width="64" :collapsed-icon-size="22" :value="activeKey" :options="menuOptions" @update:value="onMenuSelect" />
    </n-layout-sider>
    <n-layout>
      <n-layout-header bordered class="header">
        <div class="header-left">
          <n-button text class="menu-btn" @click="collapsed = !collapsed">
            <n-icon size="20"><MenuOutline /></n-icon>
          </n-button>
          <span class="title" v-if="!mobile">X WebDAV 管理后台</span>
        </div>
        <div class="header-right">
          <span class="user-name">{{ auth.username }}</span>
          <n-divider vertical />
          <n-button text class="theme-btn" @click="theme.toggle()">
            <template #icon><n-icon size="18"><MoonOutline v-if="theme.isDark" /><SunnyOutline v-else /></n-icon></template>
          </n-button>
          <n-divider vertical />
          <n-button text type="error" class="logout-btn" @click="handleLogout">退出</n-button>
        </div>
      </n-layout-header>
      <n-layout-content class="content">
        <router-view />
      </n-layout-content>
    </n-layout>
  </n-layout>
</template>

<script setup lang="ts">
import { ref, computed, h, onMounted, onUnmounted } from 'vue'
import { useRouter, useRoute } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { NIcon } from 'naive-ui'
import type { Component } from 'vue'
import { ServerOutline, FolderOpenOutline, PeopleOutline, GridOutline, CalendarOutline, CardOutline, MenuOutline, MoonOutline, SunnyOutline } from '@vicons/ionicons5'
import { useThemeStore } from '@/stores/theme'

const router = useRouter()
const route = useRoute()
const auth = useAuthStore()
const theme = useThemeStore()

const collapsed = ref(window.innerWidth < 768)
const mobile = ref(window.innerWidth < 768)

function onResize() {
  collapsed.value = window.innerWidth < 768
  mobile.value = window.innerWidth < 768
}
onMounted(() => window.addEventListener('resize', onResize))
onUnmounted(() => window.removeEventListener('resize', onResize))

interface MenuOption {
  label: string
  key: string
  icon: () => Component
  children?: MenuOption[]
}

const menuOptions: MenuOption[] = [
  { label: '仪表盘', key: '/dashboard', icon: () => h(NIcon, null, () => h(GridOutline)) },
  {
    label: '文件管理', key: 'files', icon: () => h(NIcon, null, () => h(FolderOpenOutline)),
    children: [
      { label: 'WebDAV', key: '/files/webdav', icon: () => h(NIcon, null, () => h(ServerOutline)) },
      { label: 'CalDAV', key: '/files/caldav', icon: () => h(NIcon, null, () => h(CalendarOutline)) },
      { label: 'CardDAV', key: '/files/carddav', icon: () => h(NIcon, null, () => h(CardOutline)) }
    ]
  },
  { label: '用户管理', key: '/users', icon: () => h(NIcon, null, () => h(PeopleOutline)) }
]

const activeKey = computed(() => {
  if (route.path.startsWith('/files')) return route.path
  return route.path
})

function onMenuSelect(key: string) {
  if (window.innerWidth < 768) collapsed.value = true
  router.push(key)
}

function handleLogout() {
  auth.logout()
  router.push('/login')
}
</script>

<style scoped>
.layout { height: 100vh; height: 100dvh; }
.header {
  display: flex; align-items: center; justify-content: space-between;
  padding: 0 16px; height: 56px;
}
.header-left { display: flex; align-items: center; gap: 8px; min-width: 0; }
.header-right { display: flex; align-items: center; gap: 4px; flex-shrink: 0; }
.menu-btn { display: none; }
.title { font-size: 16px; font-weight: 600; white-space: nowrap; }
.user-name { font-size: 13px; color: var(--n-text-color-3); white-space: nowrap; }
.logout-btn { font-size: 13px; }
.content { padding: 12px 12px 62px 12px; overflow: auto; }

@media (max-width: 767px) {
  .menu-btn { display: inline-flex; }
  .title { font-size: 14px; }
  .content { padding: 8px 8px 50px 8px; }
}
</style>
