<template>
  <n-layout has-sider class="layout">
    <div class="bg-shapes">
      <div class="shape shape-1"></div>
      <div class="shape shape-2"></div>
      <div class="shape shape-3"></div>
      <div class="shape shape-4"></div>
      <div class="shape shape-5"></div>
      <div class="shape shape-6"></div>
    </div>
    <n-layout-sider bordered collapse-mode="transform" :collapsed-width="0" :width="220" :collapsed="collapsed" :native-scrollbar="false" @collapse="collapsed = true" @expand="collapsed = false">
      <n-menu :collapsed-width="64" :collapsed-icon-size="22" :value="activeKey" :expanded-keys="expandedKeys" :options="menuOptions" @update:value="onMenuSelect" @update:expanded-keys="expandedKeys = $event" />
    </n-layout-sider>
    <n-layout>
      <n-layout-header bordered class="header">
        <div class="header-left">
          <n-button text class="menu-btn" title="展开/收起菜单" @click="collapsed = !collapsed">
            <n-icon size="20"><MenuOutline /></n-icon>
          </n-button>
          <span class="title" v-if="!mobile">X WebDAV 管理后台</span>
        </div>
        <div class="header-right">
          <n-dropdown trigger="click" :options="userMenuOptions" @select="onUserMenuSelect">
            <n-button text class="user-btn">
              <span class="user-name">{{ auth.username }}</span>
              <n-icon size="14"><ChevronDownOutline /></n-icon>
            </n-button>
          </n-dropdown>
          <n-divider vertical />
          <n-button text class="theme-btn" title="切换主题" @click="theme.toggle()">
            <template #icon><n-icon size="18"><MoonOutline v-if="theme.isDark" /><SunnyOutline v-else /></n-icon></template>
          </n-button>
        </div>
      </n-layout-header>
      <n-layout-content class="content">
        <div class="content-overlay">
        <div class="hero-orb"></div>
        <div class="hero-orb-2"></div>
        <router-view />
        </div>
      </n-layout-content>
    </n-layout>
  </n-layout>

  <n-modal v-model:show="showResetPwd" preset="dialog" title="重置密码" positive-text="确认" negative-text="取消" @positive-click="doResetPassword">
    <n-form ref="resetPwdFormRef" :model="resetPwdForm" :rules="resetPwdRules" label-placement="top">
      <n-form-item label="新密码" path="password">
        <n-input v-model:value="resetPwdForm.password" type="password" placeholder="请输入新密码" />
      </n-form-item>
      <n-form-item label="确认密码" path="confirmPassword">
        <n-input v-model:value="resetPwdForm.confirmPassword" type="password" placeholder="请再次输入新密码" />
      </n-form-item>
    </n-form>
  </n-modal>
</template>

<script setup lang="ts">
import { ref, computed, watch, h, onMounted, onUnmounted } from 'vue'
import { useRouter, useRoute } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { useMessage, NIcon, NDropdown, NModal, NForm, NFormItem, NInput } from 'naive-ui'
import type { Component } from 'vue'
import { ServerOutline, FolderOpenOutline, PeopleOutline, GridOutline, CalendarOutline, CardOutline, MenuOutline, MoonOutline, SunnyOutline, ChevronDownOutline } from '@vicons/ionicons5'
import { useThemeStore } from '@/stores/theme'
import { apiPut } from '@/api'

const router = useRouter()
const route = useRoute()
const auth = useAuthStore()
const theme = useThemeStore()

const message = useMessage()
const collapsed = ref(window.innerWidth < 768)
const mobile = ref(window.innerWidth < 768)
const showResetPwd = ref(false)
const resetPwdFormRef = ref<any>(null)
const resetPwdForm = ref({ password: '', confirmPassword: '' })
const resetPwdRules = {
  password: { required: true, message: '请输入新密码', trigger: 'blur' as const, min: 6 },
  confirmPassword: {
    required: true, message: '请再次输入新密码', trigger: 'blur' as const,
    validator: (_rule: any, value: string) => value === resetPwdForm.value.password || new Error('两次输入的密码不一致')
  }
}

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

const userMenuOptions = [
  { label: '重置密码', key: 'resetPassword' },
  { label: '退出登录', key: 'logout' }
]

function onUserMenuSelect(key: string) {
  if (key === 'logout') {
    handleLogout()
  } else if (key === 'resetPassword') {
    resetPwdForm.value = { password: '', confirmPassword: '' }
    showResetPwd.value = true
  }
}

async function doResetPassword() {
  try {
    await resetPwdFormRef.value?.validate()
  } catch {
    return false
  }
  try {
    const res = await apiPut('/api/manage/users/' + auth.userId + '/password', { newPassword: resetPwdForm.value.password })
    if (res.code === 1) {
      message.success('密码已重置，请重新登录')
      showResetPwd.value = false
      localStorage.removeItem('remembered')
      handleLogout()
    } else {
      message.error(res.message || '重置失败')
    }
  } catch {
    message.error('重置失败')
  }
  return false
}

const activeKey = computed(() => {
  if (route.path.startsWith('/files')) return route.path
  return route.path
})
const expandedKeys = ref<string[]>(route.path.startsWith('/files') ? ['files'] : [])
watch(() => route.path, (path) => {
  if (path.startsWith('/files') && !expandedKeys.value.includes('files')) {
    expandedKeys.value = [...expandedKeys.value, 'files']
  }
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
.menu-btn { display: inline-flex; }
.title { font-size: 16px; font-weight: 600; white-space: nowrap; }
.user-name { font-size: 15px; font-weight: 600; color: var(--n-text-color-3); white-space: nowrap; }
.user-btn { display: inline-flex; align-items: center; gap: 2px; }
.layout :deep(.n-layout) { background: transparent !important; }
.layout :deep(.n-layout-scroll-container) { background: transparent !important; }
.layout :deep(.n-layout-content) { background: transparent !important; }
.layout :deep(.n-layout-sider) { background: var(--n-color) !important; }
.content { padding: 12px 20px 62px 20px !important; overflow: auto; }
.content-overlay { position: relative; z-index: 1; padding-left: 8px; }
.hero-orb {
  position: absolute; width: 320px; height: 320px; border-radius: 50%;
  background: linear-gradient(135deg, #059669 0%, #10b981 50%, #14b8a6 100%);
  filter: blur(50px); opacity: 0.2;
  top: -80px; left: -50px;
  animation: heroFloat 6s ease-in-out infinite;
  pointer-events: none; z-index: 0;
}
.hero-orb-2 {
  position: absolute; width: 180px; height: 180px; border-radius: 50%;
  background: linear-gradient(135deg, #10b981 0%, #34d399 50%, #14b8a6 100%);
  filter: blur(40px); opacity: 0.14;
  top: 20px; right: -30px;
  animation: heroFloat2 7s ease-in-out infinite;
  pointer-events: none; z-index: 0;
}
.content :deep(h2) {
  background: linear-gradient(135deg, #059669 0%, #10b981 33%, #14b8a6 66%, #059669 100%);
  background-size: 300% 300%;
  -webkit-background-clip: text; background-clip: text;
  -webkit-text-fill-color: transparent;
  filter: drop-shadow(0 0 12px rgba(5,150,105,0.25));
  animation: heroShimmer 3s ease-in-out infinite;
}
@keyframes heroFloat {
  0%,100% { transform: translate(0,0) scale(1); opacity: 0.2; }
  25% { transform: translate(30px,-20px) scale(1.15); opacity: 0.26; }
  50% { transform: translate(-20px,-40px) scale(1.25); opacity: 0.3; }
  75% { transform: translate(-40px,-10px) scale(1.08); opacity: 0.22; }
}
@keyframes heroFloat2 {
  0%,100% { transform: translate(0,0) scale(1); opacity: 0.14; }
  50% { transform: translate(-30px,20px) scale(1.2); opacity: 0.22; }
}
@keyframes heroShimmer {
  0%,100% { background-position: 0% 50%; }
  50% { background-position: 100% 50%; }
}

.layout { position: relative; overflow: hidden; }
.bg-shapes { position: absolute; inset: 0; pointer-events: none; z-index: 0; }
.shape {
  position: absolute; border-radius: 50%; filter: blur(80px); opacity: 0.09;
  --tx: 0; --ty: 0; --s: 1; --dur: 8s;
  animation: adminFloat var(--dur) ease-in-out infinite;
  will-change: transform;
}
.shape-1 { --tx: -50px; --ty: 35px; --s: 1.12; --dur: 8s; width: 400px; height: 400px; background: #059669; top: -10%; right: -5%; }
.shape-2 { --tx: 40px; --ty: -25px; --s: 1.08; --dur: 7s; width: 320px; height: 320px; background: #10b981; bottom: -8%; left: -3%; }
.shape-3 { --tx: 25px; --ty: -40px; --s: 1.14; --dur: 9s; width: 240px; height: 240px; background: #14b8a6; top: 40%; left: 30%; }
.shape-4 { --tx: -35px; --ty: 25px; --s: 1.10; --dur: 10s; width: 200px; height: 200px; background: #10b981; top: 15%; right: 20%; }
.shape-5 { --tx: 30px; --ty: 30px; --s: 1.13; --dur: 9s; width: 260px; height: 260px; background: #34d399; bottom: 20%; right: 10%; }
.shape-6 { --tx: -40px; --ty: -20px; --s: 1.11; --dur: 11s; width: 180px; height: 180px; background: #0ea5e9; top: 55%; left: 10%; }
@keyframes adminFloat {
  0%,100% { transform: translate(0,0) scale(1); }
  50% { transform: translate(var(--tx), var(--ty)) scale(var(--s)); }
}

@media (max-width: 767px) {
  .title { font-size: 14px; }
  .content { padding: 8px 12px 50px 12px; }
}
</style>
