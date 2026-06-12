import { defineStore } from 'pinia'
import { ref, computed } from 'vue'
import { apiPost } from '@/api'
import type { ApiResult, LoginVo } from '@/types'

function parseUserIdFromToken(token: string): string {
  try {
    const payload = token.split('.')[1]
    return JSON.parse(atob(payload)).uid || ''
  } catch {
    return ''
  }
}

export const useAuthStore = defineStore('auth', () => {
  const token = ref(localStorage.getItem('token') || '')
  const username = ref(localStorage.getItem('username') || '')
  const userId = ref(localStorage.getItem('userId') || parseUserIdFromToken(token.value))

  const isLoggedIn = computed(() => !!token.value)

  async function login(name: string, password: string): Promise<boolean> {
    const res = await apiPost<LoginVo>('/api/user/login', { name, password })
    if (res.code === 1) {
      token.value = res.data.token
      username.value = name
      userId.value = res.data.userId
      localStorage.setItem('token', token.value)
      localStorage.setItem('username', name)
      localStorage.setItem('userId', userId.value)
      return true
    }
    return false
  }

  function logout() {
    token.value = ''
    username.value = ''
    userId.value = ''
    localStorage.removeItem('token')
    localStorage.removeItem('username')
    localStorage.removeItem('userId')
  }

  return { token, username, userId, isLoggedIn, login, logout }
})
