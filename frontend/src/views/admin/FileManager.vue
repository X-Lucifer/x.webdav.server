<template>
  <div>
    <h2 style="margin-bottom: 16px;">
        {{ typeLabel }}管理
      <n-popover trigger="hover" placement="right">
        <template #trigger>
          <n-button text style="vertical-align: middle; margin-left: 4px;">
            <template #icon><n-icon size="18"><InformationCircleOutline /></n-icon></template>
          </n-button>
        </template>
        <span>{{ protoLabel }}: <code style="user-select: all; font-weight: bold;">{{ rootUrl }}</code></span>
      </n-popover>
    </h2>
    <n-space vertical size="large">
      <n-card size="small">
        <div class="toolbar">
          <n-breadcrumb class="breadcrumb">
            <n-breadcrumb-item @click="goRoot">/</n-breadcrumb-item>
            <n-breadcrumb-item v-for="(seg, i) in crumbs" :key="i" @click="goBreadcrumb(i)">{{ seg }}</n-breadcrumb-item>
          </n-breadcrumb>
          <n-space :size="[8, 8]" class="toolbar-actions" wrap>
            <template v-if="checkedRowKeys.length > 0">
              <n-button size="small" @click="checkedRowKeys = []" quaternary>取消选择 ({{ checkedRowKeys.length }})</n-button>
              <n-button size="small" type="error" @click="showBatchDelete = true"><template #icon><n-icon><TrashOutline /></n-icon></template><span class="btn-text"> 批量删除</span></n-button>
            </template>
            <template v-else>
              <n-button size="small" type="primary" title="新建文件夹" @click="showMkdir = true; mkdirForm.name = ''"><template #icon><n-icon><AddOutline /></n-icon></template><span class="btn-text"> 新建文件夹</span></n-button>
              <n-upload :show-file-list="false" :custom-request="handleUpload" :accept="uploadAccept" multiple>
                <n-button size="small" title="上传"><template #icon><n-icon><CloudUploadOutline /></n-icon></template><span class="btn-text"> 上传</span></n-button>
              </n-upload>
              <n-button size="small" @click="selectAll" quaternary><span class="btn-text">全选</span></n-button>
              <n-button size="small" @click="invertSelection" quaternary><span class="btn-text">反选</span></n-button>
            </template>
          </n-space>
        </div>
      </n-card>

      <n-card size="small" class="table-card">
        <n-data-table :columns="columns" :data="entries" :loading="loading" :row-key="rowKey" v-model:checked-row-keys="checkedRowKeys" size="small" :scroll-x="700" />
        <div class="pagination-bar">
          <span class="count-info">{{ entries.length }} / {{ total }}</span>
          <n-pagination v-model:page="page" v-model:page-size="pagesize" :item-count="total" :page-sizes="[10, 20, 50, 100]" :show-size-picker="!isMobile" :show-quick-jumper="!isMobile" @update:page="onPageChange" @update:page-size="onpagesizeChange" />
        </div>
      </n-card>
    </n-space>

    <n-modal v-model:show="showMkdir" preset="dialog" title="新建文件夹" positive-text="创建" negative-text="取消" @positive-click="createDir">
      <n-form :model="mkdirForm" :rules="mkdirRules" ref="mkdirFormRef">
        <n-form-item path="name">
          <n-input v-model:value="mkdirForm.name" placeholder="文件夹名称" />
        </n-form-item>
      </n-form>
    </n-modal>

    <n-modal v-model:show="showRename" preset="dialog" title="重命名" positive-text="确认" negative-text="取消" @positive-click="doRename">
      <n-form :model="renameForm" :rules="renameRules" ref="renameFormRef">
        <n-form-item path="name">
          <n-input v-model:value="renameForm.name" placeholder="新名称" />
        </n-form-item>
      </n-form>
    </n-modal>

    <n-modal v-model:show="showEditor" preset="card" :title="'查看: ' + truncateMiddle(editingFile)" :style="{ width: editorWidth }" @positive-click="saveFile" positive-text="保存" negative-text="取消">
      <n-input v-model:value="fileContent" type="textarea" :rows="editorRows" style="font-family: monospace; font-size: 13px;" />
    </n-modal>

    <n-modal v-model:show="showPreview" preset="card" :title="'查看: ' + truncateMiddle(previewFileName)" style="width: fit-content; max-width: min(90vw, 800px);" @update:show="closePreview">
      <img :src="previewSrc" style="max-width: 100%; max-height: 70vh; display: block; margin: 0 auto;" alt="" />
    </n-modal>

    <n-modal v-model:show="showDeleteFile" preset="dialog" title="删除" type="error" style="width: 420px;" :mask-closable="false">
      <p style="word-break: break-all; margin: 4px 0;">确认删除数据 <strong>{{ deleteFileTarget?.name }}</strong>？此操作不可撤销。</p>
      <template #action>
        <n-space justify="end">
          <n-button @click="showDeleteFile = false" autofocus>取消</n-button>
          <n-button type="error" @click="confirmDeleteFile">删除</n-button>
        </n-space>
      </template>
    </n-modal>

    <n-modal v-model:show="showBatchDelete" preset="dialog" title="批量删除" type="error" style="width: 420px;" :mask-closable="false">
      <p>确认删除选中的 <strong>{{ checkedRowKeys.length }}</strong> 个项目？此操作不可撤销。</p>
      <template #action>
        <n-space justify="end">
          <n-button @click="showBatchDelete = false" autofocus>取消</n-button>
          <n-button type="error" :loading="batchDeleting" @click="confirmBatchDelete">删除</n-button>
        </n-space>
      </template>
    </n-modal>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, watch, h, onMounted, onUnmounted } from 'vue'
import { useRoute } from 'vue-router'
import { useMessage, useThemeVars, NButton, NIcon, NPopover, NSpace, type DataTableColumns } from 'naive-ui'
import { CreateOutline, TrashOutline, EyeOutline, CloudUploadOutline, AddOutline, InformationCircleOutline, CopyOutline } from '@vicons/ionicons5'
import { useAuthStore } from '@/stores/auth'
import { apiGet, apiDelete, apiPost, apiPut, apiUpload } from '@/api'
import http from '../../api'
import type { FileEntryVo, FileContentVo, FileListVo } from '@/types'

const route = useRoute()
const message = useMessage()
const auth = useAuthStore()
const themeVars = useThemeVars()
const primaryColor = computed(() => themeVars.value.primaryColor)

const fileType = computed(() => (route.params.type as string) || 'webdav')
const currentPath = ref('')
const entries = ref<FileEntryVo[]>([])
const loading = ref(false)
const page = ref(1)
const pagesize = ref(20)
const total = ref(0)
const showMkdir = ref(false)
const mkdirFormRef = ref<any>(null)
const mkdirForm = ref({ name: '' })
const mkdirRules = {
  name: { required: true, message: '请输入文件夹名称', trigger: 'blur' as const }
}
const showRename = ref(false)
const renameTarget = ref<FileEntryVo | null>(null)
const renameFormRef = ref<any>(null)
const renameForm = ref({ name: '' })
const renameRules = {
  name: { required: true, message: '请输入新名称', trigger: 'blur' as const }
}
const showEditor = ref(false)
const editingFile = ref('')
const fileContent = ref('')
const showPreview = ref(false)
const previewSrc = ref('')
const previewFileName = ref('')
const showDeleteFile = ref(false)
const deleteFileTarget = ref<FileEntryVo | null>(null)
const checkedRowKeys = ref<string[]>([])
const showBatchDelete = ref(false)
const batchDeleting = ref(false)
let fetchSeq = 0

const typeLabels: Record<string, string> = { webdav: '文件', caldav: '日历', carddav: '通讯录' }
const typeLabel = computed(() => typeLabels[fileType.value] || '文件')
const uploadAccept = computed(() => {
  if (fileType.value === 'caldav') return '.ics'
  if (fileType.value === 'carddav') return '.vcf'
  return '*'
})
const crumbs = computed(() => currentPath.value.split('/').filter(Boolean))

const isMobile = ref(window.innerWidth < 640)
const editorWidth = computed(() => isMobile.value ? '100%' : '800px')


const editorRows = computed(() => isMobile.value ? 12 : 20)

function onResize() { isMobile.value = window.innerWidth < 640 }

const imageExts = new Set(['.png', '.jpg', '.jpeg', '.gif', '.webp', '.bmp', '.svg', '.ico'])
const textExts = new Set(['.txt', '.log', '.json', '.conf', '.xml', '.yml', '.yaml', '.ini', '.cfg', '.md', '.properties', '.toml', '.env'])
const isWebdav = computed(() => fileType.value === 'webdav')
const rootUrl = computed(() => buildProtocolUrl('', true))
const protoLabels: Record<string, string> = { webdav: 'WebDAV地址', caldav: 'CalDAV地址', carddav: 'CardDAV地址' }
const protoLabel = computed(() => protoLabels[fileType.value] || 'WebDAV地址')

function buildProtocolUrl(path = '', trailingSlash = false) {
  const username = auth.username.trim()
  const segments = [fileType.value]

  if (username) {
    segments.push(username)
  }

  segments.push(...path.split('/').filter(Boolean))

  const url = window.location.origin + '/' + segments.map(encodeURIComponent).join('/')
  return trailingSlash ? url + '/' : url
}

function joinRelativePath(base: string, name: string) {
  return [base, name].filter(Boolean).join('/').replace(/\/+/g, '/')
}

function ext(name: string) {
  const idx = name.lastIndexOf('.')
  return idx >= 0 ? name.substring(idx).toLowerCase() : ''
}
function isImage(name: string) { return imageExts.has(ext(name)) }
function isTextFile(name: string) { return textExts.has(ext(name)) }

const rowKey = (row: FileEntryVo) => row.name

const columns: DataTableColumns<FileEntryVo> = [
  {
    type: 'selection',
    disabled(row) { return row.isDirectory && !row.isEmpty }
  },
  {
    title: '名称', key: 'name', minWidth: 160, ellipsis: true,
    render(row) {
      return h('span', { title: row.name, style: { cursor: 'pointer', fontSize: '14px', color: row.isDirectory ? themeVars.value.primaryColor : 'inherit' }, onClick: () => row.isDirectory ? enterItem(row) : copyFileName(row.name) }, truncateMiddle(row.name))
    }
  },
  { title: '大小', key: 'size', width: 90, render(row) { return row.isDirectory ? '-' : formatSize(row.size) } },
  { title: '修改时间', key: 'lastModified', width: 150, ellipsis: true, render(row) { return new Date(row.lastModified).toLocaleString() } },
  {
    title: '操作', key: 'actions', width: 160,
    render(row) {
      const btns: any[] = []

      if (isWebdav.value && !row.isDirectory && (isImage(row.name) || isTextFile(row.name))) {
        btns.push(h(NButton, { size: 'tiny', quaternary: true, title: '查看', onClick: () => previewFile(row) }, { icon: () => h(NIcon, null, () => h(EyeOutline)) }))
      }

      btns.push(h(NButton, { size: 'tiny', quaternary: true, title: '复制路径', onClick: () => copyFullPath(row) }, { icon: () => h(NIcon, null, () => h(CopyOutline)) }))

      btns.push(h(NButton, { size: 'tiny', quaternary: true, title: '重命名', onClick: () => { renameTarget.value = row; renameForm.value.name = row.name; showRename.value = true } }, { icon: () => h(NIcon, null, () => h(CreateOutline)) }))

      if (!row.isDirectory || row.isEmpty) {
        btns.push(h(NButton, { size: 'tiny', quaternary: true, type: 'error', title: '删除', onClick: () => { deleteFileTarget.value = row; showDeleteFile.value = true } }, { icon: () => h(NIcon, null, () => h(TrashOutline)) }))
      }

      return btns.length ? h(NSpace, { size: 'small', wrap: false }, { default: () => btns }) : '-'
    }
  }
]

watch(fileType, () => { currentPath.value = ''; page.value = 1; fetchList() }, { immediate: true })

async function fetchList() {
  const seq = ++fetchSeq
  loading.value = true
  try {
    const res = await apiGet<FileListVo>('/api/manage/files', { type: fileType.value, path: currentPath.value, page: page.value, pagesize: pagesize.value })
    if (seq !== fetchSeq) return
    if (res.code === 1) {
      entries.value = res.data.entries || []
      total.value = res.data.total || 0
    } else { entries.value = []; total.value = 0 }
  } catch { message.error('加载失败') } finally { if (seq === fetchSeq) loading.value = false }
}

function onPageChange(p: number) { page.value = p; checkedRowKeys.value = []; fetchList() }
function onpagesizeChange(s: number) { pagesize.value = s; page.value = 1; checkedRowKeys.value = []; fetchList() }

function enterItem(row: FileEntryVo) { if (row.isDirectory) { page.value = 1; currentPath.value = currentPath.value + '/' + row.name; checkedRowKeys.value = []; fetchList() } }
function goBreadcrumb(i: number) { page.value = 1; currentPath.value = '/' + crumbs.value.slice(0, i + 1).join('/'); checkedRowKeys.value = []; fetchList() }
function goRoot() { page.value = 1; currentPath.value = ''; checkedRowKeys.value = []; fetchList() }

function selectAll() {
  checkedRowKeys.value = entries.value.filter(e => !e.isDirectory || e.isEmpty).map(e => e.name)
}
function invertSelection() {
  const selectable = entries.value.filter(e => !e.isDirectory || e.isEmpty).map(e => e.name)
  checkedRowKeys.value = selectable.filter(k => !checkedRowKeys.value.includes(k))
}

async function confirmBatchDelete() {
  if (checkedRowKeys.value.length === 0) return
  batchDeleting.value = true
  try {
    const paths = checkedRowKeys.value.map(k => currentPath.value + '/' + k)
    const res = await apiPost<number>('/api/manage/files/batch-delete', { type: fileType.value, paths })
    if (res.code === 1) {
      message.success(`已删除 ${res.data} 项`)
      checkedRowKeys.value = []
      showBatchDelete.value = false
      await fetchList()
    } else {
      message.error(res.message || '删除失败')
    }
  } catch { message.error('批量删除失败') }
  finally { batchDeleting.value = false }
}

async function createDir() {
  try {
    await mkdirFormRef.value?.validate()
  } catch {
    return false
  }
  await apiPost('/api/manage/files/mkdir', null, { type: fileType.value, path: currentPath.value + '/' + mkdirForm.value.name })
  mkdirForm.value.name = ''; showMkdir.value = false; await fetchList()
}
async function doRename() {
  if (!renameTarget.value) return false
  try {
    await renameFormRef.value?.validate()
  } catch {
    return false
  }
  const src = currentPath.value + '/' + renameTarget.value.name; const dest = currentPath.value + '/' + renameForm.value.name
  await apiPost('/api/manage/files/move', { type: fileType.value, sourcePath: src, destPath: dest })
  showRename.value = false; await fetchList()
}
async function confirmDeleteFile() {
  if (!deleteFileTarget.value) return
  const p = currentPath.value + '/' + deleteFileTarget.value.name
  showDeleteFile.value = false
  await apiDelete('/api/manage/files', { type: fileType.value, path: p }); await fetchList()
}
async function openEditor(row: FileEntryVo) {
  editingFile.value = row.name; const fp = currentPath.value + '/' + row.name
  const res = await apiGet<FileContentVo>('/api/manage/files/content', { type: fileType.value, path: fp })
  if (res.code === 1) fileContent.value = res.data.content
  showEditor.value = true
}
async function saveFile() {
  if (!fileContent.value.trim()) {
    message.warning('文件内容不能为空')
    return false
  }
  const fp = currentPath.value + '/' + editingFile.value
  await apiPut('/api/manage/files/content', { content: fileContent.value }, { type: fileType.value, path: fp })
  showEditor.value = false; await fetchList()
}
async function previewFile(row: FileEntryVo) {
  if (isImage(row.name)) {
    await previewImage(row)
  } else {
    await openEditor(row)
  }
}
async function previewImage(row: FileEntryVo) {
  const url = '/api/manage/files/raw'
  const params = { type: fileType.value, path: currentPath.value + '/' + row.name }
  const res = await http.get(url, { responseType: 'blob', params })
  if (previewSrc.value) {
    URL.revokeObjectURL(previewSrc.value)
  }
  previewSrc.value = URL.createObjectURL(res.data)
  previewFileName.value = row.name
  showPreview.value = true
}

function closePreview() {
  if (previewSrc.value) {
    URL.revokeObjectURL(previewSrc.value)
    previewSrc.value = ''
  }
  showPreview.value = false
}

onMounted(() => window.addEventListener("resize", onResize))
onUnmounted(() => {
  if (previewSrc.value) {
    URL.revokeObjectURL(previewSrc.value)
  }
  window.removeEventListener("resize", onResize)
})
let uploadingCount = 0

async function handleUpload({ file: fileInfo, onFinish, onError }: any) {
  const rawFile = fileInfo.file
  if (!rawFile) { onError?.(); return }
  if (rawFile.size === 0) {
    message.warning('不能上传空文件: ' + fileInfo.name)
    onError?.()
    return
  }

  uploadingCount++
  try {
    const fd = new FormData(); fd.append('file', rawFile, fileInfo.name)
    await apiUpload('/api/manage/files/upload', fd, { type: fileType.value, path: currentPath.value })
    onFinish?.()
  } catch {
    onError?.()
  } finally {
    uploadingCount--
    if (uploadingCount <= 0) {
      await fetchList()
    }
  }
}
function truncateMiddle(text: string, maxLen = 25): string {
  if (text.length <= maxLen) return text
  const dot = text.lastIndexOf('.')
  const ext = dot > 0 ? text.slice(dot) : ''
  const bodyEnd = dot > 0 ? dot : text.length
  const target = maxLen - ext.length - 3
  if (target <= 1) return text.slice(0, maxLen - 3) + '...'
  const a = Math.ceil(target / 2)
  const b = target - a
  return text.slice(0, a) + '...' + text.slice(bodyEnd - b, bodyEnd) + ext
}
function copyFileName(name: string) {
  navigator.clipboard.writeText(name).then(() => message.success('已复制文件名')).catch(() => message.error('复制失败'))
}
function copyFullPath(row: FileEntryVo) {
  const fullPath = joinRelativePath(currentPath.value, row.name)
  navigator.clipboard.writeText(buildProtocolUrl(fullPath))
      .then(() => message.success('已复制完整路径'))
      .catch(() => message.error('复制失败'))
}
function formatSize(bytes: number): string {
  if (!bytes) return '0 B'; const units = ['B', 'KB', 'MB', 'GB']; let i = 0, size = bytes
  while (size >= 1024 && i < units.length - 1) { size /= 1024; i++ }
  return size.toFixed(1) + ' ' + units[i]
}
</script>

<style scoped>
.toolbar { display: flex; align-items: center; justify-content: space-between; gap: 8px; flex-wrap: wrap; }
.breadcrumb { flex: 1; min-width: 0; overflow: hidden; }
.breadcrumb :deep(.n-breadcrumb-item) { cursor: pointer; transition: all 0.25s ease; }
.breadcrumb :deep(.n-breadcrumb-item .n-breadcrumb-item__link) { color: v-bind(primaryColor); }
.breadcrumb :deep(.n-breadcrumb-item__separator) { color: v-bind(primaryColor); opacity: 0.4; }
.breadcrumb :deep(.n-breadcrumb-item:hover .n-breadcrumb-item__link) { text-shadow: 0 0 10px currentColor; }
.toolbar-actions { flex-shrink: 0; }
.table-card { min-height: 400px; }
.btn-text { display: inline; }
.pagination-bar { display: flex; justify-content: flex-end; margin-top: 12px; }
.count-info { margin-right: auto; color: #666; font-size: 13px; line-height: 32px; }
@media (max-width: 480px) {
  .btn-text { display: none; }
  .toolbar { flex-direction: column; align-items: stretch; }
  .pagination-bar { flex-wrap: wrap; justify-content: center; gap: 8px; }
  .count-info { margin-right: 0; width: 100%; text-align: center; color: #888; }
  .toolbar-actions { justify-content: flex-end; }
}
</style>
