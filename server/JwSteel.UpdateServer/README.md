# JwSteel 发布管理平台

管理 JwSteel 的版本和更新包，给客户端提供升级清单、下载和机器码登记。ASP.NET Core（.NET 10）+ SQLite。

## 运行

```powershell
dotnet run --project server/JwSteel.UpdateServer
```

第一次启动会建立管理员账号 `admin`，随机的初始密码只在启动日志里显示一次，登录后请立即修改。

## 配置（appsettings.json 的 `Update` 节，或环境变量 `Update__名称`）

| 名称 | 说明 | 默认 |
|---|---|---|
| `PackageId` | Velopack 的包 ID，上传的包必须一致 | `JwSteelApp` |
| `DataDirectory` | 数据库（`update.db`）、更新包（`packages`）、登录密钥（`keys`）的目录 | `data` |
| `AdminUser` / `AdminPassword` | 第一次启动时建立的管理员。密码留空则随机生成 | `admin` / 空 |
| `MaxUploadMegabytes` | 单次上传的上限 | `1024` |

备份时保存整个 `DataDirectory`。

## 部署

放在 Nginx 或 Caddy 后面，由它们负责 HTTPS。Nginx 需要放开上传大小并转发客户端地址：

```nginx
client_max_body_size 1024m;
location / {
    proxy_pass http://127.0.0.1:5000;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $remote_addr;
    proxy_set_header X-Forwarded-Proto $scheme;
}
```

## 版本的状态

草稿 → beta → stable → 已下架。beta 通道的客户端能看到 beta 和 stable 的版本，stable 通道只看到 stable 的版本。已发布的版本不能替换文件，要改就用新的版本号。

## 客户端用的接口（不需要登录）

| 地址 | 用途 |
|---|---|
| `GET /feed/{stable\|beta}/releases.{通道}.json` | Velopack 的更新清单。更新源地址填 `https://域名/feed/{通道}` |
| `GET /feed/{通道}/{文件名}` | 下载更新包，支持断点续传 |
| `GET /download/latest[?channel=beta]` | 最新的 Setup.exe |
| `POST /api/client/checkin` | 机器码回传 |

回传的内容和返回值：

```json
// 请求（machineCode 为 8–128 位的字母、数字、- 或 _）
{ "machineCode": "…", "hostName": "PC-01", "appVersion": "1.2.0", "channel": "stable" }
// 返回
{ "enabled": true, "message": "", "channel": "stable", "latestVersion": "1.2.1",
  "minSupportedVersion": "", "mustUpdate": false, "notice": "" }
```

机器第一次回传时自动登记，默认启用；在后台“机器”页面停用后，`enabled` 返回 `false`，`message` 是“升级策略”页面里填的提示。

## 用脚本上传

在后台“上传令牌”页面新建令牌，然后把 `vpk pack` 的输出目录整个传上来（平台只接收 `.nupkg` 和 `Setup.exe`，其余文件会忽略）：

```powershell
curl.exe -X POST https://域名/api/admin/releases -H "Authorization: Bearer 令牌" -F "files=@Releases/JwSteelApp-1.2.0-stable-full.nupkg" -F "files=@Releases/JwSteelApp-1.2.0-stable-delta.nupkg" -F "files=@Releases/JwSteelApp-stable-Setup.exe"
```

上传后的版本是草稿，发布要在后台操作。
