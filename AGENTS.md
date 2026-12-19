# AGENTS.md — LifeUp 项目规则

LifeUp 是个人自用的单账本资产观察与日常记账 Web App / PWA（移动端竖屏优先，桌面沿用手机画幅，支持亮/暗双主题）。

## 核心目录与技术栈

- **`api/`**：.NET 后端（解决方案 `api/LifeUp.slnx`），PostgreSQL 存储。
  - `api/src/LifeUp.Domain`：领域模型与核心业务规则
  - `api/src/LifeUp.Application`：应用服务与业务编排
  - `api/src/LifeUp.Infrastructure`：数据访问与外部行情/存储设施
  - `api/src/LifeUp.Api`：HTTP API 宿主入口
  - `api/tests/LifeUp.Tests`：后端测试项目
- **`web/`**：前端应用（Vue 3.5 + TypeScript + Vite 8 + Pinia + Vue Router + ECharts + Decimal.js + `vite-plugin-pwa`）。
- **`docs/`**：产品、设计与架构文档（总索引见 [docs/README.md](./docs/README.md)，业务口径见 `docs/product/LifeUp-产品设计文档-V1.1.md`）。
- **`prototype/`**：静态高保真交互原型（见 [prototype/README.md](./prototype/README.md)）。
- **`.agents/skills/`、`.claude/skills/`**：项目内置技能目录。

## 常用开发与验证命令

- **启动后端**：`dotnet run --project api/src/LifeUp.Api`（默认监听 `http://localhost:5069`；如需连接个人配置库可用 `./.local/start-supabase-api.sh`）
- **后端测试**：`dotnet test api/LifeUp.slnx`
- **启动前端**：`cd web && npm run dev`（默认监听 `http://localhost:5173`）
- **前端检查与测试**：
  - 类型检查：`cd web && npm run type-check`
  - 单元测试：`cd web && npm run test`
  - 构建：`cd web && npm run build`（构建并同步到后端静态资源：`npm run build:api`）
- **预览静态原型**：`python3 -m http.server 4173 --bind 127.0.0.1` 后访问 `http://127.0.0.1:4173/prototype/`

## 产品与工程边界

1. **产品边界不可破坏**：
   - 不触碰真实资金交易或自动扣款（纯账面记录与资产跟踪）；
   - 保持单一现金池设计，不拆分多张银行卡/微信/支付宝生活账户，不含信用卡/房贷/多人共享账本；
   - 金额统计口径（现金、基金在途闭环、股票当日盈亏、余额核对差额不污染日常收支）以 [README.md](./README.md) 与 `docs/product/` 文档为准，前端金额计算统一使用 `decimal.js`。
2. **建模与数据库红线**：
   - 涉及 `LifeUp.Domain` 领域对象建模或数据库 Schema / 迁移变更，必须先提交方案与影响评估并获确认，严禁擅自修改；
   - 账本 JSON 备份恢复需保持版本兼容与完整性校验，不可破坏既有备份导入能力。
3. **交付与设计偏好**：
   - 前端页面或交互改动前，优先提供可视化布局示意与交互说明；
   - 后端改动优先配架构/流程图；复杂改动给变更明细表，严禁为跑通测试堆砌过度防御或假兜底逻辑。

## Codex 云开发环境

在可写的 /workspace 云环境中，以当前 LifeUp 仓库为准。需要本地开发服务时，从仓库根目录运行 `bash scripts/cloud/ready.sh`，检查输出的健康状态。运行 .NET 命令前可加载 `source /workspace/.setup/env.sh`。详细依赖和恢复步骤见 [云环境说明](scripts/cloud/README.md)。
