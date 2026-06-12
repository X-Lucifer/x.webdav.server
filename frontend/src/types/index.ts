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

export interface FileListVo {
  entries: FileEntryVo[]
  total: number
  page: number
  pageSize: number
}
