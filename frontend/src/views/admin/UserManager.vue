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

    <n-modal v-model:show="showDeleteUser" preset="dialog" title="删除" type="error" style="width: 420px;" :mask-closable="false">
      <p style="word-break: break-all; margin: 4px 0;">确认删除数据 <strong>{{ deleteUserTarget?.userName }}</strong>？此操作不可撤销。</p>
      <template #action>
        <n-space justify="end">
          <n-button @click="showDeleteUser = false" autofocus>取消</n-button>
          <n-button type="error" @click="confirmDeleteUser">删除</n-button>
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
import { apiGet, apiPost, apiPut, apiDelete } from '@/api'
import type { UserVo } from '@/types'

const message = useMessage()
const auth = useAuthStore()
const users = ref<UserVo[]>([])
const loading = ref(false)
const showCreate = ref(false)
const showReset = ref(false)
const showDeleteUser = ref(false)
const deleteUserTarget = ref<UserVo | null>(null)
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
          onClick: () => { deleteUserTarget.value = row; showDeleteUser.value = true }
        }, {icon: () => h(NIcon, null, () => h(TrashOutline))}))
      }

      return btns.length ? h(NSpace, {size: 'small', wrap: false}, {default: () => btns}) : '-'
    }
  }
]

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
  showDeleteUser.value = false
  const res = await apiDelete('/api/manage/users/' + row.id)
  if (res.code === 1) {
    message.success('已删除');
    await fetchUsers()
  } else {
    message.error(res.message || '删除失败')
  }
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
