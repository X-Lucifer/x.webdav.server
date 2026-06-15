<template>
  <div>
    <h2 style="margin-bottom: 16px;">用户管理</h2>
    <n-space vertical size="large">
      <n-card size="small"><n-button type="primary" title="创建用户" @click="showCreate = true"><template #icon><n-icon><AddOutline /></n-icon></template> 创建用户</n-button></n-card>

      <n-card size="small">
        <n-data-table :columns="columns" :data="users" :loading="loading" :row-key="rowKey" size="small" :scroll-x="400" />
      </n-card>
    </n-space>

    <n-modal v-model:show="showCreate" preset="dialog" title="创建用户" positive-text="创建" negative-text="取消" @positive-click="doCreate">
      <n-form :model="createForm" :rules="createRules" ref="createFormRef" label-placement="left" label-width="80">
        <n-form-item label="账号" path="userName"><n-input v-model:value="createForm.userName" placeholder="请输入账号" /></n-form-item>
        <n-form-item label="密码" path="password"><n-input v-model:value="createForm.password" type="password" placeholder="请输入密码" /></n-form-item>
      </n-form>
    </n-modal>

    <n-modal v-model:show="showReset" preset="dialog" title="重置密码" positive-text="确认" negative-text="取消" @positive-click="doResetPassword">
      <n-form :model="resetForm" :rules="resetRules" ref="resetFormRef">
        <n-form-item path="password">
          <n-input v-model:value="resetForm.password" type="password" placeholder="请输入新密码" />
        </n-form-item>
        <n-form-item path="confirmPassword">
          <n-input v-model:value="resetForm.confirmPassword" type="password" placeholder="请再次输入新密码" @keyup.enter="doResetPassword" />
        </n-form-item>
      </n-form>
    </n-modal>

    <n-modal
        v-model:show="showDeleteUser"
        preset="dialog"
        :title="deleteForce ? '危险操作' : '删除用户'"
        type="error"
        style="width: 520px;"
        :mask-closable="false"
    >
      <div style="word-break: break-all;">
        <p style="margin: 4px 0;">
          确认删除用户 <strong>{{ deleteUserTarget?.userName }}</strong>？
        </p>

        <template v-if="deleteImpact?.hasData">
          <p style="margin: 8px 0; color: #d03050; font-weight: 600;">
            该用户存在租户数据。删除后会同时删除 webdav、carddav、caldav 下该用户的所有数据，且不可恢复。
          </p>

          <div style="margin-top: 8px; white-space: pre-line;">
            <div
                v-for="item in deleteImpact.roots.filter(x => x.exists && !x.isEmpty)"
                :key="item.type"
            >
              {{ item.type }}：{{ item.directoryCount }} 个目录，{{ item.fileCount }} 个文件，{{ formatBytes(item.totalBytes) }}
            </div>
          </div>
        </template>

        <template v-else>
          <p style="margin: 8px 0;">
            该用户当前没有文件数据。
          </p>
        </template>
      </div>

      <template #action>
        <n-space justify="end">
          <n-button @click="showDeleteUser = false" autofocus>取消</n-button>
          <n-button type="error" @click="confirmDeleteUser">
            {{ deleteForce ? '确认删除用户及全部数据' : '删除' }}
          </n-button>
        </n-space>
      </template>
    </n-modal>
  </div>
</template>

<script setup lang="ts">
import { ref, onMounted, h } from 'vue'
import { useMessage, NButton, NIcon, NSpace, type DataTableColumns } from 'naive-ui'
import { AddOutline, TrashOutline, KeyOutline } from '@vicons/ionicons5'
import { useAuthStore } from '@/stores/auth'
import type { UserVo, UserDeleteImpactVo } from '@/types'
import { apiGet, apiPost, apiPut, apiDelete } from '@/api'

const message = useMessage()
const auth = useAuthStore()
const users = ref<UserVo[]>([])
const loading = ref(false)
const showCreate = ref(false)
const showReset = ref(false)
const showDeleteUser = ref(false)
const deleteUserTarget = ref<UserVo | null>(null)
const deleteImpact = ref<UserDeleteImpactVo | null>(null)
const deleteForce = ref(false)
const resetTarget = ref<UserVo | null>(null)
const resetFormRef = ref<any>(null)
const resetForm = ref({ password: '', confirmPassword: '' })
const resetRules = {
  password: { required: true, message: '请输入新密码', trigger: 'blur' as const, min: 6 },
  confirmPassword: {
    required: true, message: '请再次输入新密码', trigger: 'blur' as const, min: 6,
    validator(_rule: any, value: string) {
      if (value !== resetForm.value.password) return new Error('两次输入的密码不一致')
      return true
    }
  }
}
const createFormRef = ref<any>(null)
const createForm = ref({ userName: '', password: '' })
const createRules = {
  userName: { required: true, message: '请输入账号', trigger: 'blur' as const },
  password: { required: true, message: '请输入密码', trigger: 'blur' as const, min: 6 }
}

const rowKey = (row: UserVo) => row.id

const columns: DataTableColumns<UserVo> = [
  { title: 'Id', key: 'id', minWidth: 120, ellipsis: { tooltip: true } },
  { title: '账号', key: 'userName', minWidth: 100, ellipsis: { tooltip: true } },
  { title: '创建时间', key: 'createTime', minWidth: 160, ellipsis: true, render(row) { return new Date(row.createTime).toLocaleString() } },
  {
    title: '操作', key: 'actions', width: 130,
    render(row) {
      const btns: any[] = []

      if (row.userName !== auth.username) {
        btns.push(h(NButton, {
          size: 'tiny', quaternary: true, title: '重置密码', onClick: () => {
            resetTarget.value = row;
            resetForm.value.password = '';
            resetForm.value.confirmPassword = '';
            showReset.value = true
          }
        }, {icon: () => h(NIcon, null, () => h(KeyOutline))}))
      }

      if (row.userName !== auth.username) {
        btns.push(h(NButton, {
          size: 'tiny',
          quaternary: true,
          type: 'error',
          title: '删除',
          onClick: () => handleDeleteUser(row)
        }, {icon: () => h(NIcon, null, () => h(TrashOutline))}))
      }

      return btns.length ? h(NSpace, {size: 'small', wrap: false}, {default: () => btns}) : '-'
    }
  }
]

async function handleDeleteUser(row: UserVo) {
  if (row.userName === auth.username || row.id === auth.userId) {
    message.warning('不能删除当前正在登录的用户')
    return
  }

  try {
    const res = await apiGet<UserDeleteImpactVo>(`/api/manage/users/${row.id}/delete-impact`)

    if (res.code !== 1) {
      message.error(res.message || '检查用户数据失败')
      return
    }

    deleteUserTarget.value = row
    deleteImpact.value = res.data
    deleteForce.value = !!res.data?.hasData
    showDeleteUser.value = true
  } catch {
    message.error('检查用户数据失败')
  }
}

async function fetchUsers() {
  loading.value = true
  try {
    const res = await apiGet<UserVo[]>('/api/manage/users')
    if (res.code === 1) users.value = res.data || []
  } catch { message.error('加载失败') } finally { loading.value = false }
}

async function doCreate() {
  try {
    await createFormRef.value?.validate()
  } catch {
    return false
  }
  const res = await apiPost<UserVo>('/api/manage/users', createForm.value)
  if (res.code === 1) {
    message.success('创建成功');
    showCreate.value = false;
    createForm.value = {userName: '', password: ''};
    await fetchUsers()
  } else {
    message.error(res.message || '创建失败')
  }
}

async function confirmDeleteUser() {
  if (!deleteUserTarget.value) return

  const row = deleteUserTarget.value
  const force = deleteForce.value

  showDeleteUser.value = false

  try {
    const res = await apiDelete<boolean>('/api/manage/users/' + row.id, { force })

    if (res.code === 1) {
      message.success('已删除')
      deleteUserTarget.value = null
      deleteImpact.value = null
      deleteForce.value = false
      await fetchUsers()
    } else {
      message.error(res.message || '删除失败')
    }
  } catch {
    message.error('删除失败')
  }
}

function formatBytes(value: number) {
  if (!value || value <= 0) return '0 B'

  const units = ['B', 'KB', 'MB', 'GB', 'TB']
  let size = value
  let index = 0

  while (size >= 1024 && index < units.length - 1) {
    size /= 1024
    index++
  }

  return `${size.toFixed(index === 0 ? 0 : 2)} ${units[index]}`
}

async function doResetPassword() {
  if (!resetTarget.value) return false
  try {
    await resetFormRef.value?.validate()
  } catch {
    return false
  }
  const res = await apiPut('/api/manage/users/' + resetTarget.value.id + '/password', {newPassword: resetForm.value.password})
  if (res.code === 1) {
    message.success('密码已重置');
    showReset.value = false
  } else {
    message.error(res.message || '重置失败')
  }
}

onMounted(fetchUsers)
</script>
