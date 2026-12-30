# iPhone 快捷指令自动记账配置指南

> 适用范围：LifeUp 个人单账本（敲背面截屏即时记 + Apple Pay 交易自动直记）。
> 安全原则：默认关闭；模型密钥与预览签名密钥仅保存在服务端，独立调用令牌还需在手机导入时填写；网页与模板文件不包含任何个人域名、密钥、令牌或历史账务信息。

## 1. 整体流程与安全边界

```mermaid
flowchart LR
    A["iPhone 敲背面截屏"] --> B["本地 OCR (不存相册)"]
    B --> C["POST /api/ingest/quick-entry/parse"]
    C --> D["鉴权 + 限流 + 脱敏 + 规则初筛"]
    D --> E["DeepSeek 结构化候选 (无写权限)"]
    E --> F["签名预览令牌 previewToken"]
    F --> G{"iPhone 原地弹窗"}
    G -- "确认 / 改分类" --> H["POST /api/ingest/quick-entry/commit"]
    G -- "取消" --> I["不写入账本"]

    P["Apple Pay 交易自动化"] --> Q["传入 amount / merchant 词典"]
    Q --> R["POST /api/ingest/quick-entry"]
    R --> S["缺失跳过 / 金额以系统为准 / 分类与意图校验"]
    H --> T["LedgerEntryService.CreateAsync (Automatic)"]
    S --> T
```

核心防线：

- **默认关闭**：`QuickEntry__Enabled` 默认为 `false`，且缺少 `IngestToken`、独立 `PreviewSigningKey` 或 `ModelApiKey`（或 `PreviewSigningKey` 与 `IngestToken` 相同）时写入入口均返回 `503 Service Unavailable`。
- **独立令牌**：与 `X-Cron-Token` 相互独立，使用 `X-Ingest-Token` 请求头 + SHA-256 摘要固定时间比较（`CryptographicOperations.FixedTimeEquals`）。
- **内存限流**：默认每分钟 `10` 次、每个业务日 `100` 次（`Asia/Shanghai` 业务日），超限返回 `429 Too Many Requests` 和 `Retry-After`。
- **敏感信息脱敏**：OCR 文本上限 `4000` 字（超限直接返回 `400`，不做静默截断）。身份证号、银行卡号、长数字编号、手机号、邮箱、单号、验证码、余额行、卡号尾号在离开应用层前统一脱敏；OCR 原文与密钥不写入数据库、不写入日志。
- **最小上下文**：仅向模型发送脱敏文本、动态加载的启用中二级分类（不含停用分类与一级分组）以及近 90 天高频商户分类参考（最多 20 条，**仅取 `Automatic` 来源、专属 `quick-entry.create` 原始收据可证实且 `EntryId` / 来源 / 状态 / 收支方向 / 金额 / 业务日期 / 完整原始备注均未经改写、结构化前缀 `Apple Pay · ` / `截图记账 · `、安全短商户名且当前启用分类下出现至少 2 次的条目**；批量按 `request_id` 主键查询收据并限制候选规模，避免 N+1，排除工资计划、自由备注与改写记录，不含金额、日期、原始历史备注）。
- **无写权限与意图拦截**：模型仅返回结构化 JSON 候选，无任何数据库或工具写权限。确定性关键词 + 模型意图双层拦截内部划转、还款、基金/股票/积存金投资与非消费记录（`blocked`）。
- **防篡改、不泄密与事务内防重**：OCR 预览先生成 `requestId` 再以**独立服务端密钥** `QuickEntry__PreviewSigningKey` 签入 HMAC-SHA256 `previewToken`（绝不从 `IngestToken` 派生；绑定账本、`requestId`、收支方向、金额、日期和备注），确认时禁止更换 `requestId` 重放，且仅允许修改为同方向的启用二级分类；Apple Pay 金额严格采用系统传入的人民币值（拒绝歧义逗号如 `12,50`、非人民币币种、科学计数法与超过两位小数），回放与并发分类漂移冲突重读均按完整 `quick-entry.create` 收据核验来源、`amount`、`businessDate` 与商户备注后才回放，异商户/异金额/跨入口仍保持 `409`；所有采集响应**不返回现金余额或既有私人备注**。5 分钟同日同金额防重在 `MutationExecutor` 每次写入尝试（含并发冲突重试）内重查，仅限定快捷入口，不改变其他记账入口语义。

## 2. 服务端环境变量配置

| 环境变量 | 配置键 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `QuickEntry__Enabled` | `QuickEntry:Enabled` | `false` | 显式设为 `true` 才开启写入接口 |
| `QuickEntry__IngestToken` | `QuickEntry:IngestToken` | 空 | 独立调用令牌，建议用 `openssl rand -hex 32` 生成，勿与 `Cron__Token` 共用 |
| `QuickEntry__PreviewSigningKey` | `QuickEntry:PreviewSigningKey` | 空 | **启用时必填**。独立服务端 HMAC-SHA256 预览签名密钥，建议单独执行 `openssl rand -hex 32` 生成，**严禁与 `IngestToken` 相同**；缺失或同值时接口安全关闭返回 `503`（绝不从 `IngestToken` 派生）。轮换该密钥会使未过期的旧预览令牌失效 |
| `QuickEntry__ModelBaseUrl` | `QuickEntry:ModelBaseUrl` | `https://api.deepseek.com` | OpenAI 兼容接口基础地址（支持带或不带 `/v1`） |
| `QuickEntry__ModelApiKey` | `QuickEntry:ModelApiKey` | 空 | 模型 API Key，仅放在服务端环境变量 |
| `QuickEntry__ModelName` | `QuickEntry:ModelName` | `deepseek-flash` | 可配置模型标识，见下方说明 |
| `QuickEntry__DisableThinking` | `QuickEntry:DisableThinking` | `null`（自动） | `null` 时仅对 `api.deepseek.com` 自动传 `thinking: {"type":"disabled"}`；可显式设为 `true` / `false` |
| `QuickEntry__TimeoutSeconds` | `QuickEntry:TimeoutSeconds` | `15` | 模型请求超时秒数（宿主内钳制在 3–60 秒） |
| `QuickEntry__MaxTextLength` | `QuickEntry:MaxTextLength` | `4000` | OCR 文本上限 |
| `QuickEntry__MaxRequestsPerMinute` | `QuickEntry:MaxRequestsPerMinute` | `10` | 单分钟最大调用次数 |
| `QuickEntry__MaxRequestsPerDay` | `QuickEntry:MaxRequestsPerDay` | `100` | 单业务日最大调用次数 |
| `QuickEntry__PreviewTtlMinutes` | `QuickEntry:PreviewTtlMinutes` | `15` | 预览令牌有效期（分钟） |
| `QuickEntry__DuplicateWindowMinutes` | `QuickEntry:DuplicateWindowMinutes` | `5` | 同日同金额防重窗口（分钟） |
| `QuickEntry__MerchantHistoryDays` | `QuickEntry:MerchantHistoryDays` | `90` | 商户分类参考统计天数 |

> **DeepSeek 模型名核实说明（2026-12-29）**：
> 依据 DeepSeek 官方文档（`api-docs.deepseek.com`），旧别名 `deepseek-chat`、`deepseek-reasoner` 已于 **2026 年 7 月 24 日（15:59 UTC）下线**。当前活跃模型标识为 **`deepseek-flash`**（默认，支持 JSON Output 与关闭思考模式）和 **`deepseek-v4-pro`**。如使用其他 OpenAI 兼容网关，直接覆盖 `QuickEntry__ModelBaseUrl`、`QuickEntry__ModelName` 与 `QuickEntry__DisableThinking` 即可。

生成独立令牌示例（不要把输出粘贴进仓库文件、截图或聊天日志）：

```bash
openssl rand -hex 32
```

配置完成后重启或重新部署后端服务，然后在手机浏览器打开 LifeUp「**我的 → 快捷指令自动记账**」确认状态变为「已就绪」。该页面只读取布尔状态与限流规则，不展示任何密钥或模型地址。

## 3. HTTP 接口契约简表

| 方法与路径 | 鉴权 | 说明与关键状态码 |
| --- | --- | --- |
| `GET /api/ingest/quick-entry/status` | 公开（无密钥） | 返回开关、令牌/独立预览签名密钥/模型是否已配、限流规则，以及逐条优先返回已签名版（`signed: true`）或降级未签名模板（`signed: false`）的下载信息 |
| `POST /api/ingest/quick-entry/parse` | `X-Ingest-Token` | 传 `{"ocrText":"..."}`；返回 `200`（`status`: `ready` / `blocked` / `skipped` / `duplicate`；仅 `ready` 携带 `previewToken`、`requestId`、`candidate`、`categories`）、`400`（超 4000 字等）、`401`、`429`、`502`、`503` |
| `POST /api/ingest/quick-entry/commit` | `X-Ingest-Token` | 传 `{"previewToken":"...","requestId":"<预览签入的uuid>","category":"可选覆盖"}`；禁止更换 `requestId` 重放；返回 `201`（`recorded`）、`200`（`replayed` / `duplicate`）、`400`、`401`、`409`（令牌篡改/过期/`requestId` 或字段不一致）、`429`、`503` |
| `POST /api/ingest/quick-entry` | `X-Ingest-Token` | Apple Pay 一步入账，传 `{"amount":35.6,"merchant":"星巴克","requestId":"可选uuid或稳定ID","transactionId":"可选交易标识"}`；仅接受人民币且拒绝歧义逗号（如 `12,50`）与超两位小数；缺失金额或商户返回 `200` + `skipped`；拦截返回 `200` + `blocked`；新写入返回 `201` + `recorded`；回放严格核验来源/金额/日期/商户备注，无 `cashBalance` 或私人备注 |

> **错误响应格式**：控制器直接返回的 `400`/`401`/`404`/`409`/`429`/`502`/`503` 均在标准 `ProblemDetails` / `ValidationProblemDetails`（`title`、`detail`、`errors`）之外附带统一的 `message` 字段。模型绑定异常仍可能仅返回 `title`/`errors`，快捷指令模板已按 `message → detail → errors → title → 原文` 逐级兜底展示。

## 4. 模板获取、重新生成与 Mac 本地签名

仓库内置两份**未签名**二进制 plist 模板（随前端构建输出到 `api/src/LifeUp.Api/wwwroot/shortcuts/`）：

- `lifeup-screenshot-quick-entry.unsigned.shortcut`：敲背面截屏即时记
- `lifeup-apple-pay-quick-entry.unsigned.shortcut`：Apple Pay 自动直记

**已签名的空白模板随应用提供。请勿分享已填入个人令牌的副本。**

- `lifeup-screenshot-quick-entry.shortcut`
- `lifeup-apple-pay-quick-entry.shortcut`

将本地签好的文件放入 `web/public/shortcuts/` 并执行 `cd web && npm run build:api`（或直接放入宿主 `api/src/LifeUp.Api/wwwroot/shortcuts/`）。宿主为 `.shortcut` 映射 `Content-Type: application/octet-stream`、`Content-Disposition: attachment`、`Cache-Control: no-cache`、`X-Content-Type-Options: nosniff`。`GET /api/ingest/quick-entry/status` 与「**我的 → 快捷指令自动记账**」页面会逐条优先返回已签名版（「直接添加签名版」，`signed: true`）；缺少签名版时自动降级为未签名模板并提示本地签名步骤。

### 4.1 本地重新生成与校验（可选）

```bash
python3 scripts/shortcuts/generate-templates.py
plutil -lint web/public/shortcuts/*.unsigned.shortcut
```

> **OCR 参数兼容说明**：默认生成 `WFWorkflowClientVersion: "2605.0.5"` 兼容模板，对 `is.workflow.actions.extracttextfromimage` 仅写入单个 `WFImage` 参数（避免同时写双键冲突）。若目标设备为 OS 27+ / ToolKit v78 且导入后图像槽为空，可在命令行加 `--ocr-param imageFile` 生成单键 `imageFile` 版本，或在 iPhone「快捷指令」编辑器内重新绑定「截屏」变量。

若需要让后端宿主直接提供下载，重新执行前端构建同步：

```bash
cd web && npm run build:api
```

### 4.2 Mac 本地签名（不上传发布、不对外分享）

> 说明：iOS「快捷指令」要求导入的 `.shortcut` 文件经过签名。`/usr/bin/shortcuts sign` **不会**把快捷指令发布到 iCloud 公开链接或社区，但 `--mode anyone` 会使用当前 Mac 登录的 Apple ID 向 Apple 签名服务请求密码学签名。如仅限自己设备或通讯录使用，也可选择 `--mode people-who-know-me`。**请勿在公共机器或他人账号下执行，也不要把签好的含个人地址/令牌文件上传到公开仓库。**

```bash
cd web/public/shortcuts

# 1. 敲背面截屏即时记（放入约定位置后由页面优先提供直接添加）
shortcuts sign --mode anyone \
  --input lifeup-screenshot-quick-entry.unsigned.shortcut \
  --output lifeup-screenshot-quick-entry.shortcut

# 2. Apple Pay 自动直记
shortcuts sign --mode anyone \
  --input lifeup-apple-pay-quick-entry.unsigned.shortcut \
  --output lifeup-apple-pay-quick-entry.shortcut
```

签名后如需从页面直接添加，执行 `cd web && npm run build:api` 同步到 `wwwroot/shortcuts/` 并刷新「我的 → 快捷指令自动记账」；若不托管签名文件，也可直接通过 **隔空投送（AirDrop）** 或 iCloud 私有文件夹把 `.shortcut` 发送到自己的 iPhone。

## 5. iPhone 导入与绑定步骤

### 5.1 导入时填写的 2 个问题

每条模板导入时都会弹出 2 个设置问题（模板本身不包含任何地址或令牌）：

1. **LifeUp 服务地址**：粘贴「我的 → 快捷指令自动记账」复制的地址（已跟随前端 `VITE_API_BASE_URL`，支持同源、独立域名与子路径，如 `https://your-domain.example` 或 `https://api.example.com/lifeup`）。**不要带结尾斜杠，也不要带 `/api`**；若部署在子路径下，请保留该基础路径。
2. **独立令牌**：粘贴服务端配置的 `QuickEntry__IngestToken`。

> 建议：导入后只在 iPhone「快捷指令」本地保存，不要打开「通过 iCloud 链接共享」。

### 5.2 绑定「敲背面截屏即时记」

1. 打开 iPhone「**设置 → 辅助功能 → 触控 → 轻点背面**」。
2. 选择「**轻点两下**」或「**轻点三下**」，在底部「快捷指令」中选择「**lifeup-screenshot-quick-entry**」。
3. 首次触发时允许「截屏」「识别文字」「访问你的服务域名」权限。
4. 运行流程：
   - 截屏只作为内存图像传给「从图像中提取文本」（本地 OCR），**不会保存到相册**；
   - OCR 文本发送到 `/api/ingest/quick-entry/parse` 脱敏解析；
   - **仅当 `status == "ready"` 时**才读取 `previewToken`、`requestId`、`categories` 与 `candidate`，并原地弹出菜单：**确认记账** / **修改分类后记账**（从当前启用二级分类列表选择；若未选择或取消则不提交） / **取消**；
   - 若命中防重、内部划转/投资拦截、无有效金额或 HTTP 异常，按 `message → detail → errors → title → 原文` 弹窗展示原因，不写入账本。
5. 注：若不同 iOS 版本中「截屏」动作类型显示异常，请在编辑界面确认其为「**全屏**」；若 OS 27+ 导入后 OCR 图像槽为空，请重新绑定「截屏」输出或使用 `--ocr-param imageFile` 重生成模板。

### 5.3 绑定「Apple Pay 自动直记」

1. 打开 iPhone「**快捷指令 → 自动化 → 右上角 +**」。
2. 选择触发条件「**交易**」（Wallet / Apple Pay）：
   - 勾选要监听的银行卡/交通卡（以及消费类别）；
   - 运行方式选「**立即运行**」（可按需打开或关闭「运行时通知」）。
3. 点击「新建空白自动化」，依次添加两个动作：
   - **词典**：新增以下文本键（键名区分大小写）：
     - `amount` → 选用触发器变量的「**金额**」
     - `merchant` → 选用触发器变量的「**商户**」
     - （可选）`requestId` 或 `transactionId` → iOS Wallet 交易自动化不暴露系统唯一交易 ID；若外部调用方已有稳定标识可传入此键。未传时模板会用原生动作（当前时间 + 金额 + 商户 + 随机数 → `SHA256`）在单次运行内生成一次 `RequestId`，失败菜单选择「重试（复用同一请求ID）」时会复用该 ID 幂等提交。
   - **运行快捷指令**：选择「**lifeup-apple-pay-quick-entry**」，展开「输入」并选择上一步的「**词典**」。
4. 保存后，实际刷卡时：
   - 若系统未提供 `amount` 或 `merchant`，指令直接弹窗提示「已跳过」，不调用后端、不入账；
   - 后端强制使用系统传入的 `amount`（忽略模型可能输出的金额），仅调用模型判定意图与分类；
   - 结果（已记账 / 已回放 / 重复跳过 / 非消费拦截）通过「显示结果」展示；遇到 `detail`/`errors` 或非 JSON 错误响应时展示原因并提供「重试（复用同一请求ID）/ 取消」。

## 6. 故障排查

| 现象 | 常见原因 | 处理方式 |
| --- | --- | --- |
| HTTP `503` | `QuickEntry__Enabled` 未设 `true`，或缺少 `IngestToken` / 独立 `PreviewSigningKey` / `ModelApiKey`，或 `PreviewSigningKey` 与 `IngestToken` 相同 | 检查服务端环境变量并重启服务，再在「我的 → 快捷指令自动记账」核对状态 |
| HTTP `401` | 请求头 `X-Ingest-Token` 缺失或与服务端不一致 | 在快捷指令第 3 步重新粘贴独立令牌，确认前后无多余空格或换行 |
| HTTP `429` | 触发每分钟 10 次或每日 100 次限流 | 按 `Retry-After` 等待后再试；确认是否有异常重复触发的自动化 |
| HTTP `409` | 预览令牌已过 15 分钟有效期、内容被篡改，或确认方向/金额/日期与预览不一致 | 重新截屏识别后再确认 |
| HTTP `502` | 模型服务超时、密钥无效、余额不足或返回非 JSON | 检查服务端 `QuickEntry__ModelBaseUrl`、`QuickEntry__ModelName` 与模型密钥（不要把密钥写进日志或发给他人） |
| 下载 `.shortcut` 返回 `index.html` 或 `404` | 宿主未映射 `.shortcut` MIME，或 PWA Service Worker 拦截了导航 | 确认运行的是包含 `/shortcuts/` 静态路由配置与 `navigateFallbackDenylist: [/^\/api\//, /^\/shortcuts\//]` 的最新构建产物 |
| 模板导入提示「无法打开未签名的快捷指令」 | 下载文件为 `.unsigned.shortcut` 模板 | 按第 4.2 节在 Mac 本地运行 `shortcuts sign` 后再导入 iPhone |
| 未验证项提示 | 自动化实机验证依赖真实 iPhone、Apple Pay 交易与 Mac Apple ID 签名 | 若在无真机/无签名环境下部署，请先用 `curl` 或本地测试验证接口，再完成一次真机小额消费试跑 |

## 7. 快速自检（仅限本地/测试环境，勿用真实密钥贴图）

```bash
# 状态接口（公开，不含密钥）
curl -sS "$BASE_URL/api/ingest/quick-entry/status" | jq .

# 模板下载（若已放置签名版应返回 200、application/octet-stream 与 nosniff；否则检查 .unsigned.shortcut）
curl -sI "$BASE_URL/shortcuts/lifeup-screenshot-quick-entry.unsigned.shortcut" | grep -iE 'HTTP/|content-type|content-disposition|x-content-type-options'
```
