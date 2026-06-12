<template>
  <div class="login-page">
    <!-- animated background elements -->
    <div class="bg-shapes">
      <div class="shape shape-1"></div>
      <div class="shape shape-2"></div>
      <div class="shape shape-3"></div>
      <div class="shape shape-5"></div>
      <div class="shape shape-6"></div>
      <div class="shape shape-7"></div>
      <div class="shape shape-8"></div>
      <div class="shape shape-9"></div>
      <div class="shape shape-10"></div>
      <div class="shape shape-11"></div>
      <div class="shape shape-12"></div>
    </div>

    <div class="login-container">
      <!-- left brand panel -->
      <div class="brand-panel">
        <div class="brand-content">
          <div class="brand-icon">
            <div class="logo-wrapper">
              <svg viewBox="0 0 1024 1024" class="logo" xmlns="http://www.w3.org/2000/svg"><path d="M632.32 209.6s6.72 32 0 35.2-12.48 8-32 3.2a29.12 29.12 0 0 0 35.2 21.76 28.48 28.48 0 0 0 16-9.6c27.2-24.96-24.32-58.56-24.32-58.56z m176.64 150.72s-33.92-32-49.28 0a93.12 93.12 0 0 0 24.64 89.28 193.92 193.92 0 0 1-5.12-42.88s25.92-1.6 35.2 12.16a51.52 51.52 0 0 0-28.48-50.56c-29.12-19.2 23.04-8 23.04-8zM290.88 1018.88c-53.12 5.12-94.4 8.32-96 0A326.4 326.4 0 0 1 192 957.76a109.76 109.76 0 0 1 98.88 61.12z m362.56-736l59.2-51.52 72.32 59.84c-22.4 36.8-40.64 64-44.48 71.04-23.04-4.16-87.04-80.64-87.04-80.64z m141.12-5.12l-68.8-58.56 53.44-46.08L832 218.24zM672 925.76a143.68 143.68 0 0 0-117.76 64A142.4 142.4 0 0 0 313.6 992a143.04 143.04 0 0 0-119.36-67.2c2.24-23.36 5.44-51.52 11.2-86.4a111.04 111.04 0 0 1 86.72 64h39.68a110.4 110.4 0 0 1 202.56 0h36.8a111.68 111.68 0 0 1 53.44-55.04c16.96 28.8 33.28 55.04 47.36 78.4z m-144 83.52c-30.4 0-59.84-1.92-84.8-1.6-32 0-69.12 3.52-104.64 6.72a110.08 110.08 0 0 1 189.44-5.12zM832 128l40 32-29.76 44.8-50.88-42.24z m-139.84 832a171.84 171.84 0 0 1 26.56 54.72 739.52 739.52 0 0 1-139.2-2.24A108.8 108.8 0 0 1 692.16 960z m221.76-903.36l17.6 14.72-18.56 27.84-24.64-20.48zM979.52 0l-42.56 64-15.68-13.12z m-240.96 496.96a602.56 602.56 0 0 1-6.72-118.4S650.24 330.24 640 285.12a224 224 0 0 1-54.72 0c-20.48-3.84-64-91.52-154.88-108.8 32 40 46.08 55.04 42.56 75.52s-99.2-22.08-119.36-14.72a72.64 72.64 0 0 1 26.88 26.56 408 408 0 0 0-102.72 30.4c26.24 8.32 38.4 4.8 55.68 22.4-32 0-130.56 21.12-173.44 75.84 0 0 61.12-8 70.4 0a274.56 274.56 0 0 0-118.4 68.16c38.72 0 48.96 5.76 57.28 13.44-7.68 16.64-70.4 26.56-99.52 103.36 56.96-27.52 64-33.92 84.16-27.84-7.36 20.8-103.04 92.16-109.76 180.16C96 679.36 103.68 688 115.2 688.32c-16.96 51.52-60.8 82.88-58.56 241.28 15.04-32 84.8-111.36 128-220.48a1719.04 1719.04 0 0 1 83.84-183.04c-27.52 123.52-44.48 213.76-57.92 281.6a143.04 143.04 0 0 1 101.44 65.92 142.72 142.72 0 0 1 240.96-1.92A144.96 144.96 0 0 1 608 822.4a1399.68 1399.68 0 0 1-91.52-154.56 496.32 496.32 0 0 0 119.04 11.84c29.76 0 112.96 108.16 133.76 108.8s97.6-46.08 80.64-84.48c-22.4-46.08-102.08-183.68-111.36-207.04z m-106.88-20.48h33.6l14.72 46.08z m246.72-388.8l27.52 22.4-24.96 36.8-36.48-30.08z"/></svg>
            </div>
          </div>
          <h1 class="brand-title">X WebDAV Server</h1>
          <p class="brand-desc">高性能 · 轻量级 · 跨平台文件管理</p>
          <div class="brand-features">
            <span class="feat"><i class="feat-dot"></i><a href="https://www.rfc-editor.org/rfc/rfc4918" target="_blank" rel="noopener" class="feat-link">WebDAV</a> 文件存储</span>
            <span class="feat"><i class="feat-dot"></i><a href="https://www.rfc-editor.org/rfc/rfc4791" target="_blank" rel="noopener" class="feat-link">CalDAV</a> 日历同步</span>
            <span class="feat"><i class="feat-dot"></i><a href="https://www.rfc-editor.org/rfc/rfc6352" target="_blank" rel="noopener" class="feat-link">CardDAV</a> 通讯录管理</span>
          </div>
        </div>
      </div>

      <!-- right form panel -->
      <div class="form-panel">
        <div class="form-shape"></div>
        <div class="form-wrapper">
          <h2 class="form-title">欢迎回来</h2>
          <p class="form-subtitle">请使用您的账号登录管理后台</p>

          <n-form ref="formRef" :model="form" :rules="rules" size="large" class="login-form">
            <n-form-item path="username">
              <n-input v-model:value="form.username" placeholder="账号" :input-props="{ autocomplete: 'username' }" @keyup.enter="handleLogin">
                <template #prefix><n-icon><PersonOutline /></n-icon></template>
              </n-input>
            </n-form-item>
            <n-form-item path="password">
              <n-input v-model:value="form.password" type="password" show-password-on="click" placeholder="密码" :input-props="{ autocomplete: 'current-password' }" @keyup.enter="handleLogin">
                <template #prefix><n-icon><LockClosedOutline /></n-icon></template>
              </n-input>
            </n-form-item>
            <div style="display: flex; align-items: center; justify-content: space-between; margin-bottom: 16px;">
              <n-checkbox v-model:checked="rememberPassword">记住密码</n-checkbox>
            </div>
            <n-button type="primary" block :loading="loading" :disabled="!canLogin" class="login-btn" title="登录" @click="handleLogin">
              <span v-if="!loading">登 录</span>
              <span v-else>验证中...</span>
            </n-button>
          </n-form>
        </div>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { ref, reactive, computed } from 'vue'
import { useRouter } from 'vue-router'
import { useMessage, NIcon, NCheckbox } from 'naive-ui'
import { PersonOutline, LockClosedOutline } from '@vicons/ionicons5'
import { useAuthStore } from '@/stores/auth'

const router = useRouter()
const message = useMessage()
const auth = useAuthStore()

const loading = ref(false)
const formRef = ref<any>(null)
const form = reactive({ username: '', password: '' })
const rememberPassword = ref(false)

const saved = localStorage.getItem('remembered')
if (saved) {
  try {
    const data = JSON.parse(saved)
    form.username = data.username || ''
    form.password = data.password || ''
    rememberPassword.value = data.remember || false
  } catch {}
}
const canLogin = computed(() => form.username.trim() !== '' && form.password.trim() !== '')
const rules = {
  username: { required: true, message: '请输入账号', trigger: 'blur' as const },
  password: { required: true, message: '请输入密码', trigger: 'blur' as const }
}

async function handleLogin() {
  try {
    await formRef.value?.validate()
  } catch {
    return
  }
  loading.value = true
  try {
    const ok = await auth.login(form.username, form.password)
    if (ok) {
      if (rememberPassword.value) {
        localStorage.setItem('remembered', JSON.stringify({ username: form.username, password: form.password, remember: true }))
      } else {
        localStorage.removeItem('remembered')
      }
      message.success('登录成功')
      await router.push('/dashboard')
    } else {
      message.error('账号或密码错误')
    }
  } catch {
    message.error('登录失败')
  } finally {
    loading.value = false
  }
}
</script>

<style scoped>
.login-page {
  min-height: 100vh; min-height: 100dvh;
  background: linear-gradient(135deg, #0f172a 0%, #1e293b 40%, #334155 100%);
  display: flex; align-items: center; justify-content: center;
  padding: 24px 24px 66px 24px; position: relative; overflow: hidden;
}
/* animated shapes */
.bg-shapes { position: absolute; inset: 0; pointer-events: none; }
.shape {
  position: absolute; border-radius: 50%; filter: blur(80px); opacity: 0.15;
}
.shape-1 { width: 500px; height: 500px; background: #6366f1; top: -12%; right: -8%; animation: float1 6s ease-in-out infinite; }
.shape-2 { width: 400px; height: 400px; background: #8b5cf6; bottom: -10%; left: -6%; animation: float2 5s ease-in-out infinite; }
.shape-3 { width: 300px; height: 300px; background: #06b6d4; top: 35%; left: 25%; animation: float3 7s ease-in-out infinite; }
.shape-5 { width: 250px; height: 250px; background: #ec4899; top: 5%; left: 45%; animation: float5 6s ease-in-out infinite; }
.shape-6 { width: 280px; height: 280px; background: #10b981; bottom: 5%; right: 25%; animation: float6 7s ease-in-out infinite; }
.shape-7 { width: 220px; height: 220px; background: #f472b6; top: 55%; right: 5%; animation: float7 8s ease-in-out infinite; }
.shape-8 { width: 320px; height: 320px; background: #a78bfa; top: 20%; left: 3%; animation: float8 7s ease-in-out infinite; }
.shape-9 { width: 200px; height: 200px; background: #38bdf8; top: 70%; right: 30%; animation: float9 8s ease-in-out infinite; }
.shape-10 { width: 180px; height: 180px; background: #fb923c; bottom: 30%; left: 20%; animation: float10 6s ease-in-out infinite; }
.shape-11 { width: 260px; height: 260px; background: #a3e635; top: 10%; right: 12%; animation: float11 7s ease-in-out infinite; }
.shape-12 { width: 240px; height: 240px; background: #c084fc; bottom: 15%; left: 55%; animation: float12 9s ease-in-out infinite; }
@keyframes float1 { 0%,100% { transform: translate(0,0) scale(1); } 50% { transform: translate(-60px,40px) scale(1.15); } }
@keyframes float2 { 0%,100% { transform: translate(0,0) scale(1); } 50% { transform: translate(50px,-30px) scale(1.1); } }
@keyframes float3 { 0%,100% { transform: translate(0,0) scale(1); } 50% { transform: translate(30px,-50px) scale(1.2); } }
@keyframes float5 { 0%,100% { transform: translate(0,0) scale(1); } 50% { transform: translate(40px,30px) scale(1.12); } }
@keyframes float6 { 0%,100% { transform: translate(0,0) scale(1); } 50% { transform: translate(-50px,-30px) scale(1.16); } }
@keyframes float7 { 0%,100% { transform: translate(0,0) scale(1); } 50% { transform: translate(-30px,50px) scale(1.14); } }
@keyframes float8 { 0%,100% { transform: translate(0,0) scale(1); } 50% { transform: translate(50px,40px) scale(1.13); } }
@keyframes float9 { 0%,100% { transform: translate(0,0) scale(1); } 50% { transform: translate(35px,-40px) scale(1.17); } }
@keyframes float10 { 0%,100% { transform: translate(0,0) scale(1); } 50% { transform: translate(-45px,25px) scale(1.11); } }
@keyframes float11 { 0%,100% { transform: translate(0,0) scale(1); } 50% { transform: translate(55px,-20px) scale(1.15); } }
@keyframes float12 { 0%,100% { transform: translate(0,0) scale(1); } 50% { transform: translate(-35px,-45px) scale(1.19); } }

/* container */
.login-container {
  display: flex; width: 100%; max-width: 960px; min-height: 560px;
  border-radius: 24px; overflow: hidden;
  background: rgba(255,255,255,0.03);
  border: 1px solid rgba(255,255,255,0.08);
  backdrop-filter: blur(20px);
  box-shadow: 0 25px 80px rgba(0,0,0,0.4);
  z-index: 1;
}

/* brand panel */
.brand-panel {
  flex: 1; display: flex; align-items: center; justify-content: center;
  padding: 48px;
  background: linear-gradient(160deg, rgba(99,102,241,0.25) 0%, rgba(139,92,246,0.15) 60%, transparent 100%);
}
.brand-content { text-align: center; }
.brand-icon { margin-bottom: 24px; }
.logo-wrapper { position: relative; width: 120px; height: 120px; margin: 0 auto; }
.logo {
  width: 100%; height: 100%;
  transition: filter 0.25s ease;
}
.logo path {
  fill: #e6e6e6;
  transition: fill 0.25s ease;
}
.logo-wrapper:hover .logo {
  filter: drop-shadow(0 0 20px rgba(99,102,241,0.6)) drop-shadow(0 0 40px rgba(139,92,246,0.3));
}
.logo-wrapper:hover .logo path {
  fill: #2c2c2c;
}
.brand-title { font-size: 28px; font-weight: 700; color: #fff; margin: 0 0 12px; letter-spacing: 1px; }
.brand-desc { font-size: 14px; color: rgba(255,255,255,0.55); margin: 0 0 32px; }
.brand-features { display: flex; flex-direction: column; gap: 10px; align-items: center; }
.feat { font-size: 13px; color: rgba(255,255,255,0.45); display: flex; align-items: center; gap: 8px; }
.feat-link { color: rgba(255,255,255,0.45); text-decoration: none; transition: color 0.2s; cursor: pointer; }
.feat-link:hover { color: #6366f1; }
.feat-dot { width: 6px; height: 6px; border-radius: 50%; background: rgba(99,102,241,0.6); flex-shrink: 0; }

/* form panel */
.form-panel {
  flex: 1; display: flex; align-items: center; justify-content: center;
  padding: 48px; background: rgba(255,255,255,0.02);
  position: relative; overflow: hidden;
}
.form-shape {
  position: absolute; width: 350px; height: 350px; border-radius: 50%;
  background: #f59e0b; filter: blur(80px); opacity: 0.12;
  bottom: -10%; right: -10%;
  animation: formFloat 8s ease-in-out infinite;
}
@keyframes formFloat {
  0%,100% { transform: translate(0,0) scale(1); }
  50% { transform: translate(-50px,40px) scale(1.15); }
}
.form-wrapper { width: 100%; max-width: 360px; }
.form-title { font-size: 26px; font-weight: 700; color: #fff; margin: 0 0 8px; }
.form-subtitle { font-size: 14px; color: rgba(255,255,255,0.45); margin: 0 0 32px; }
.login-form { --n-input-bg: rgba(255,255,255,0.06); }
.login-form :deep(.n-form-item) { --n-blank-height: 42px; }
.login-btn { height: 46px; font-size: 16px; font-weight: 600; letter-spacing: 4px; border-radius: 10px; margin-top: 8px;
  background: linear-gradient(135deg, #6366f1, #8b5cf6); border: none;
}
.login-btn:hover { box-shadow: 0 6px 24px rgba(99,102,241,0.4); transform: translateY(-1px); }
.login-btn :deep(.n-button__border) { border: none; }
.login-btn :deep(.n-button__state-border) { border: none; }

/* responsive */
@media (max-width: 720px) {
  .login-container { flex-direction: column; max-width: 420px; min-height: auto; }
  .brand-panel { padding: 32px 24px; }
  .brand-title { font-size: 22px; }
  .brand-features { display: none; }
  .form-panel { padding: 24px; }
  .login-page { padding: 16px 16px 50px 16px; }
}
</style>
