### 打包镜像(设置默认标签latest)

> docker build -t x-webdav-server:latest .

### 重命名标签:

> docker tag x-webdav-server:latest proget.wango.online/docker/x-webdav-server:latest

### 推送镜像:

> docker push proget.wango.online/docker/x-webdav-server:latest

### 登录仓库(非匿名访问需要登录授权):

> docker login proget.wango.online/docker


### 部署注意事项
- 注意Cloudflare是否启用代理, 部分协议头不支持, 需要配置规则跳过拦截处理
- 部分客户端不会包含User-Agent, 会和一些爬虫行为类似, 容易被拦截, Nginx需要注意放行