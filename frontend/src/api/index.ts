import axios from 'axios'
import { useAuthStore } from '@/stores/auth'
import type { ApiResult } from '@/types'

const http = axios.create({ baseURL: '' })

http.interceptors.request.use(config => {
  const auth = useAuthStore()
  if (auth.token) {
    config.headers.Authorization = `Bearer ${auth.token}`
  }
  return config
})

http.interceptors.response.use(
  res => res,
  err => {
    if (err.response?.status === 401) {
      const auth = useAuthStore()
      auth.logout()
      window.location.hash = '#/login'
    }
    return Promise.reject(err)
  }
)

export async function apiGet<T>(url: string, params?: Record<string, unknown>): Promise<ApiResult<T>> {
  const res = await http.get<ApiResult<T>>(url, { params })
  return res.data
}

export async function apiPost<T>(url: string, data?: unknown, params?: Record<string, unknown>): Promise<ApiResult<T>> {
  const res = await http.post<ApiResult<T>>(url, data, { params })
  return res.data
}

export async function apiPut<T>(url: string, data?: unknown, params?: Record<string, unknown>): Promise<ApiResult<T>> {
  const res = await http.put<ApiResult<T>>(url, data, { params })
  return res.data
}

export async function apiDelete<T>(url: string, params?: Record<string, unknown>): Promise<ApiResult<T>> {
  const res = await http.delete<ApiResult<T>>(url, { params })
  return res.data
}

export async function apiUpload<T>(url: string, formData: FormData, params?: Record<string, unknown>): Promise<ApiResult<T>> {
  const res = await http.post<ApiResult<T>>(url, formData, { params })
  return res.data
}

export default http
