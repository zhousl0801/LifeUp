# LifeUp 云开发环境

在 [Codex 环境管理](https://chatgpt.com/codex/settings/environments) 选择当前工作区的 `zhousl0801/LifeUp`。确保任务检出的分支包含本目录。工作区只需一份 LifeUp，建议挂载在 `/workspace/LifeUp`。

## 从仓库根目录启动

```bash
bash scripts/cloud/ready.sh
```

首次执行安装依赖、构建、启动本地 PostgreSQL 16、执行已有迁移并检查前后端。再次执行时会检测依赖清单及安装脚本的变化，并复用健康的服务。若改动了后端源码，已在运行的 API 需要重启才能加载新代码。

若环境提供独立的安装与启动命令，在仓库根目录分别执行 `bash scripts/cloud/install.sh` 和 `bash scripts/cloud/ready.sh`。若只有设置脚本和维护脚本，两者都可使用 `bash scripts/cloud/ready.sh`。平台可能在设置阶段结束时回收后台进程，之后可以在任务中再次运行同一命令。脚本本身无法修改账号级设置。

## 前提与验证

- Linux、可写的 /workspace、Node.js 24、npm、可用的 Docker 守护进程、curl、openssl、flock 和 sha256sum。安装阶段需能访问 npm、NuGet、Docker Hub、dot.net 和 builds.dotnet.microsoft.com。
- 使用本机开发库，关闭自动行情刷新和定投调度。口令保存在仓库外的 /workspace/.setup/lifeup.password，需与 /workspace/.lifeup/pgdata 成对保留。已有数据库沿用原认证方式。请勿注入生产库或生产凭证。
- 新实例的开发数据和后台进程可能与上一实例不同。需要运行 dotnet 命令时，先在当前 shell 执行 `source /workspace/.setup/env.sh`。
- 启动成功时输出 `LifeUp ready`。前端代理、后端 API 和数据库依次使用本机端口 5173、5069 和 5432。

```bash
curl -fsS http://127.0.0.1:5173/api/health
docker exec lifeup-postgres pg_isready -U lifeup -d lifeup
```

服务日志位于 /workspace/.setup/logs/api.log 和 /workspace/.setup/logs/web.log。
