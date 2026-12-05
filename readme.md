# X.WebDAV.Server

## 通过 Git 标签发布 GHCR 镜像

在包含 GitHub Actions 工作流的提交上创建并推送新版本标签。

```bash
git tag -a v1.0.0 -m "v1.0.0"
git push origin refs/tags/v1.0.0
```

工作流匹配 `v[0-9]*`，通过根目录的 `Dockerfile` 构建 `linux/amd64` 镜像，并使用内置的 `GITHUB_TOKEN` 发布到 GHCR。镜像标签去掉开头的 `v`，例如 `v1.0.0` 对应 `ghcr.io/x-lucifer/x.webdav.server:1.0.0`，`v1.1.0-rc.1` 对应 `ghcr.io/x-lucifer/x.webdav.server:1.1.0-rc.1`。

## Compose 部署模板

将 `docker-compose.yml` 单独复制到部署主机，按注释准备数据、日志和 SQLite 三个可写目录。将已发布的镜像完整引用写入 `WEBDAV_SERVER_IMAGE`，并为 `WEBDAV_SERVER_SIGNING_KEY` 设置部署专用的随机值，可用 `openssl rand -hex 32` 生成。将变量写入模板同目录的 `.env` 或通过 Shell 导出，字段见 `.env.example`。

使用私有镜像时，先在部署主机登录 GHCR。然后在模板所在目录手动拉取镜像并启动容器。[GHCR 身份验证](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-container-registry#authenticating-to-the-container-registry)

```bash
docker compose pull
docker compose up -d --no-build --pull never
```

在开放公网访问前，先更改首次启动创建的账户密码。

### 部署注意事项
- 注意Cloudflare是否启用代理, 部分协议头不支持, 需要配置规则跳过拦截处理
- 部分客户端不会包含User-Agent, 会和一些爬虫行为类似, 容易被拦截, Nginx需要注意放行
