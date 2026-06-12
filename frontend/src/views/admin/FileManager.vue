<template>
  <div>
    <h2 style="margin-bottom: 16px;">{{ typeLabel }}管理</h2>
    <n-space vertical size="large">
      <n-card size="small">
        <div class="toolbar">
          <n-breadcrumb class="breadcrumb">
            <n-breadcrumb-item @click="goRoot">/</n-breadcrumb-item>
            <n-breadcrumb-item v-for="(seg, i) in crumbs" :key="i" @click="goBreadcrumb(i)">{{ seg }}</n-breadcrumb-item>
          </n-breadcrumb>
          <n-space :size="[8, 8]" class="toolbar-actions" wrap>
            <n-button size="small" type="primary" @click="showMkdir = true; mkdirForm.name = ''"><template #icon><n-icon><AddOutline /></n-icon></template><span class="btn-text"> 新建文件夹</span></n-button>
            <n-upload :show-file-list="false" :custom-request="handleUpload" :accept="uploadAccept">
              <n-button size="small"><template #icon><n-icon><CloudUploadOutline /></n-icon></template><span class="btn-text"> 上传</span></n-button>
            </n-upload>
          </n-space>
        </div>
      </n-card>

      <n-card size="small" class="table-card">
        <n-data-table :columns="columns" :data="entries" :loading="loading" :row-key="rowKey" size="small" :scroll-x="700" />
        <div class="pagination-bar">
          <n-pagination v-model:page="page" :page-size="pageSize" :item-count="total" :page-sizes="[10, 20, 50, 100]" show-size-picker show-quick-jumper @update:page="onPageChange" @update:page-size="onPageSizeChange" />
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

    <n-modal v-model:show="showEditor" preset="card" :title="'编辑: ' + editingFile" :style="{ width: editorWidth }" @positive-click="saveFile" positive-text="保存" negative-text="取消">
      <n-input v-model:value="fileContent" type="textarea" :rows="editorRows" style="font-family: monospace; font-size: 13px;" />
    </n-modal>

    <n-modal v-model:show="showPreview" preset="card" title="图片预览" style="max-width: 90vw;">
      <img :src="previewSrc" style="max-width: 100%; max-height: 70vh; display: block; margin: 0 auto;" alt="" />
    </n-modal>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, watch, h } from 'vue'
import { useRoute } from 'vue-router'
import { useMessage, NButton, NIcon, NPopconfirm, NSpace, type DataTableColumns } from 'naive-ui'
import { CreateOutline, TrashOutline, EyeOutline, CloudUploadOutline, AddOutline } from '@vicons/ionicons5'
import { apiGet, apiDelete, apiPost, apiPut, apiUpload } from '@/api'
import http from '../../api'
import type { FileEntryVo, FileContentVo, FileListVo } from '@/types'

const route = useRoute()
const message = useMessage()

const fileType = computed(() => (route.params.type as string) || 'webdav')
const currentPath = ref('')
const entries = ref<FileEntryVo[]>([])
const loading = ref(false)
const page = ref(1)
const pageSize = ref(20)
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

const imageExts = new Set(['.png', '.jpg', '.jpeg', '.gif', '.webp', '.bmp', '.svg', '.ico'])
const textExts = new Set(['.txt', '.log', '.json', '.conf', '.xml', '.yml', '.yaml', '.ini', '.cfg', '.md', '.properties', '.toml', '.env'])
const isWebdav = computed(() => fileType.value === 'webdav')
computed(() => fileType.value === 'caldav' || fileType.value === 'carddav');
function ext(name: string) {
  const idx = name.lastIndexOf('.')
  return idx >= 0 ? name.substring(idx).toLowerCase() : ''
}
function isImage(name: string) { return imageExts.has(ext(name)) }
function isTextFile(name: string) { return textExts.has(ext(name)) }

const rowKey = (row: FileEntryVo) => row.name

const columns: DataTableColumns<FileEntryVo> = [
  {
    title: '名称', key: 'name', minWidth: 160, ellipsis: { tooltip: true },
    render(row) {
      return h('span', { style: { cursor: 'pointer', color: row.isDirectory ? '#2080f0' : 'inherit' }, onClick: () => enterItem(row) }, row.name)
    }
  },
  { title: '大小', key: 'size', width: 90, render(row) { return row.isDirectory ? '-' : formatSize(row.size) } },
  { title: '修改时间', key: 'lastModified', width: 150, ellipsis: true, render(row) { return new Date(row.lastModified).toLocaleString() } },
  {
    title: '操作', key: 'actions', width: 160,
    render(row) {
      const btns: any[] = []

      if (isWebdav.value && !row.isDirectory && (isImage(row.name) || isTextFile(row.name))) {
        btns.push(h(NButton, { size: 'tiny', quaternary: true, onClick: () => previewFile(row) }, { icon: () => h(NIcon, null, () => h(EyeOutline)) }))
      }

      btns.push(h(NButton, { size: 'tiny', quaternary: true, onClick: () => { renameTarget.value = row; renameForm.value.name = row.name; showRename.value = true } }, { icon: () => h(NIcon, null, () => h(CreateOutline)) }))

      if (!row.isDirectory) {
        btns.push(h(NPopconfirm, { onPositiveClick: () => doDelete(row) }, {
        trigger: () => h(NButton, { size: 'tiny', quaternary: true, type: 'error' }, { icon: () => h(NIcon, null, () => h(TrashOutline)) }),
        default: () => '确认删除？'
      }))
      }

      return h(NSpace, { size: 'small', wrap: false }, { default: () => btns })
    }
  }
]

watch(fileType, () => { currentPath.value = ''; page.value = 1; fetchList() }, { immediate: true })

async function fetchList() {
  loading.value = true
  try {
    const res = await apiGet<FileListVo>('/api/manage/files', { type: fileType.value, path: currentPath.value, page: page.value, pageSize: pageSize.value })
    if (res.code === 1) {
      entries.value = res.data.entries || []
      total.value = res.data.total || 0
    } else { entries.value = []; total.value = 0 }
  } catch { message.error('加载失败') } finally { loading.value = false }
}

function onPageChange(p: number) { page.value = p; fetchList() }
function onPageSizeChange(s: number) { pageSize.value = s; page.value = 1; fetchList() }

function enterItem(row: FileEntryVo) { if (row.isDirectory) { page.value = 1; currentPath.value = currentPath.value + '/' + row.name; fetchList() } }
function goBreadcrumb(i: number) { page.value = 1; currentPath.value = '/' + crumbs.value.slice(0, i + 1).join('/'); fetchList() }
function goRoot() { page.value = 1; currentPath.value = ''; fetchList() }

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
async function doDelete(row: FileEntryVo) {
  const p = currentPath.value + '/' + row.name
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
  const url = '/api/manage/files/raw?type=' + fileType.value + '&path=' + currentPath.value + '/' + row.name
  const res = await http.get(url, { responseType: 'blob' })
  previewSrc.value = URL.createObjectURL(res.data)
  showPreview.value = true
}
async function handleUpload({ file: fileInfo }: { file: { file: File; name: string } }) {
  const rawFile = fileInfo.file
  if (!rawFile) return
  const fd = new FormData(); fd.append('file', rawFile, fileInfo.name)
  await apiUpload('/api/manage/files/upload?type=' + fileType.value + '&path=' + currentPath.value, fd)
  await fetchList()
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
.breadcrumb :deep(.n-breadcrumb-item) { cursor: pointer; }
.toolbar-actions { flex-shrink: 0; }
.table-card { min-height: 400px; }
.btn-text { display: inline; }
.pagination-bar { display: flex; justify-content: flex-end; margin-top: 12px; }
@media (max-width: 480px) {
  .btn-text { display: none; }
  .toolbar { flex-direction: column; align-items: stretch; }
  .toolbar-actions { justify-content: flex-end; }
}
</style>
