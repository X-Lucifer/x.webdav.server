import { defineStore } from 'pinia'
import { ref, computed } from 'vue'
import { apiPost } from '@/api'
import type { ApiResult, LoginVo } from '@/types'

export const useAuthStore = defineStore('auth', () => {
  const token = ref(localStorage.getItem('token') || '')
  const username = ref(localStorage.getItem('username') || '')

  const isLoggedIn = computed(() => !!token.value)

  async function login(name: string, password: string): Promise<boolean> {
    const res = await apiPost<LoginVo>('/api/user/login', { name, password })
    if (res.code === 1) {
      token.value = res.data.token
      username.value = name
      localStorage.setItem('token', token.value)
      localStorage.setItem('username', name)
      return true
    }
    return false
  }

  function logout() {
    token.value = ''
    username.value = ''
    localStorage.removeItem('token')
    localStorage.removeItem('username')
  }

  return { token, username, isLoggedIn, login, logout }
})
