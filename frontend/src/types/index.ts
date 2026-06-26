export interface ApiResult<T = unknown> {
  code: number
  subCode: number
  message: string
  data: T
}

export interface LoginVo {
  userId: string
  token: string
}

export interface FileEntryVo {
  name: string
  isDirectory: boolean
  size: number
  lastModified: string
  contentType: string | null
  isEmpty: boolean
}

export interface FileContentVo {
  name: string
  content: string
  contentType: string
}

export interface UserVo {
  id: string
  userName: string
  createTime: string
}

export interface LoginForm {
  name: string
  password: string
}

export interface ChangePasswordForm {
  oldPassword: string
  newPassword: string
}

export interface CreateUserForm {
  userName: string
  password: string
}

export interface ResetPasswordForm {
  newPassword: string
}

export interface MoveFileForm {
  type: string
  sourcePath: string
  destPath: string
}

export interface UserTenantRootImpactVo {
  type: string
  path: string
  exists: boolean
  isEmpty: boolean
  directoryCount: number
  fileCount: number
  totalBytes: number
}

export interface UserDeleteImpactVo {
  userId: string
  userName: string
  hasData: boolean
  totalDirectories: number
  totalFiles: number
  totalBytes: number
  roots: UserTenantRootImpactVo[]
}

export interface FileListVo {
  entries: FileEntryVo[]
  total: number
  page: number
  pagesize: number
}
