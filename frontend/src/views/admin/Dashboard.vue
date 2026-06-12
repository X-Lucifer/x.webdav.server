<template>
  <div :style="{ '--highlight-color': highlightColor }">
    <h2 style="margin-bottom: 24px;">仪表盘</h2>
    <n-grid :cols="cols" :x-gap="16" :y-gap="16" responsive="screen">
      <n-grid-item v-for="item in cards" :key="item.title">
        <n-card :title="item.title" hoverable @click="$router.push(item.link)">
          <n-statistic>
            <template #label>{{ item.desc }}</template>
          </n-statistic>
          <n-icon size="48" :depth="3" style="margin-top: 12px; opacity: 0.3;"><component :is="item.icon" /></n-icon>
        </n-card>
      </n-grid-item>
    </n-grid>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, onMounted, onUnmounted } from 'vue'
import { useThemeVars } from 'naive-ui'
import { ServerOutline, CalendarOutline, CardOutline, PeopleOutline } from '@vicons/ionicons5'
import type { Component } from 'vue'

interface CardItem { title: string; desc: string; icon: Component; link: string }

const cards: CardItem[] = [
  { title: 'WebDAV', desc: '管理文件存储', icon: ServerOutline, link: '/files/webdav' },
  { title: 'CalDAV', desc: '管理日历事件', icon: CalendarOutline, link: '/files/caldav' },
  { title: 'CardDAV', desc: '管理联系人', icon: CardOutline, link: '/files/carddav' },
  { title: '用户管理', desc: '管理系统账户', icon: PeopleOutline, link: '/users' },
]

const cols = ref(getCols())
function getCols() {
  if (window.innerWidth < 480) return 1
  if (window.innerWidth < 768) return 2
  return 3
}
function onResize() { cols.value = getCols() }
onMounted(() => window.addEventListener('resize', onResize))
onUnmounted(() => window.removeEventListener('resize', onResize))

const themeVars = useThemeVars()
const highlightColor = computed(() => themeVars.value.primaryColor || '#18a058')
</script>

<style scoped>
:deep(.n-card) {
  cursor: pointer;
  transition: transform 0.25s ease, box-shadow 0.25s ease;
}
:deep(.n-card:hover) {
  transform: translateY(-4px);
}
:deep(.n-card:hover .n-card-header__main) {
  color: var(--highlight-color);
}
:deep(.n-card:hover .n-statistic__label) {
  color: var(--highlight-color);
}
:deep(.n-card:hover .n-icon) {
  color: var(--highlight-color) !important;
  opacity: 0.7 !important;
}
</style>
