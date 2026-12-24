# 基金持仓穿透

基金页面固定采用完整持仓口径，且基金穿透与股票账户保持独立（不合并 `StockPositions`）。隐私模式下穿透面板照常展示，仅遮蔽 `¥` 金额，百分比、数量与分布结构保持可见。

## 接口与口径

### 1. 主穿透接口：`POST /api/ledger/funds/exposure?mode=full`

请求体为当前账本所选持仓的 UUID 数组。前端固定传 `mode=full`；服务端仍保留 `?mode=latest|full` 兼容性（省略 `mode` 时等同 `mode=latest`，无效模式返回 `400`）。

```mermaid
flowchart TD
  A[当前持仓市值] --> B{跟踪指数}
  B -->|是| C[指数全额归类]
  B -->|否| D{分析口径}
  D -->|latest| E[最近披露的前十大股票]
  D -->|full| F[按代码和报告期查询缓存]
  F -->|需刷新或待补全市场| G[核对基金定期公告]
  G --> H[匹配年报或半年报的展开明细]
  H -->|含未知 unlisted| P[尝试读原文 PDF 补齐市场]
  P --> J[按证券汇总市值]
  H -->|无法确认| I[校验报告原文股票表]
  I -->|通过| J
  I -->|失败| K[提示沿用旧报告或未覆盖]
  F -->|有效且已完成市场检查| J
  C --> J
  E --> J
  J --> L[组合体检 + 市场分布]
```

- **保留既有字段与口径**：`mode`、`total`、`uncovered`、`items`、`reports`、`warnings` 保持向后兼容。跨平台同代码合并、4 并发抓取、缺失基金保留在总市值分母中；同一基金只应用一个报告期，完整模式不会混入季度前十。已移除「基金重合」计算与 `overlaps` 字段。
- **市场归类（`item.market` / `markets`）**：取值 `"cn"` / `"hk"` / `"us"` / `"overseas"` / `"unknown"`（界面展示为「暂未识别」）。
  - **优先级 1 — 披露原文市场列（`ExposureAsset.Market`）**：`FundReportPdf` 解析 QDII 权益明细表时，提取证券代码到股数之间的「所在证券市场 / 所属国家（地区）」文本并映射为标准市场码（优先判断美股交易所/美国与香港，其次判断台湾及其他海外市场，最后判断上海/深圳/北京/中国A股，避免「中国香港」「中国台湾」误判为 `cn`）。除 12 位 ISIN（保留 `ISIN.*`）外，兼容常见 Bloomberg 代码行（如 `2513 HK`、`MU US`、`ASMLUS`、`285AJP`、`300408 CH`，标准化为 `BBG.<SYMBOL>.<EXCH>`）。
  - **优先级 2 — 股票静态规则**：`1.`、`0.` → `cn`（含沪/深/北交所）；`116.`、`128.` → `hk`；`105.`/`106.`/`107.`/`153.` → `us`；`unlisted:` 名称含 `(ADR)`/`（ADR）` → `us`；`ISIN.<CC>...` 或 `unlisted:...<CC><10位>` 若 `<CC>` 属于明确单一海外市场国家码（`JP`/`KR`/`TW`/`DE`/`FR`/`GB`/`CH`/`SE`/`NL`/`IT`/`ES`/`AU`/`IN`/`SG`/`CA`/`BR`/`ZA`/`DK`/`NO`/`FI`/`BE`/`AT`/`MX`/`ID`/`TH`/`MY`/`PH`/`VN`/`SA`）→ `overseas`。对 `US`/`HK`/`CN`/`KY`/`BM`/`VG` 等多市场或注册地代码保持 `unknown`。
  - **优先级 3 — 指数关键词（先明确地区、后泛词与编制商）**：`QQQ` 直接归 `us`；先匹配显式港股地区词（`港股`/`香港`/`H股`）→ `hk`；再匹配显式 A 股标识（`中国A股`/`A股`）→ `cn`（先于「恒生」，避免「恒生A股行业龙头指数」误判为 `hk`）；再匹配其余港股词（`恒生`/`恒科`/`国企指数`/`HSI`/`HSTECH`/`HSCEI`）→ `hk`；再匹配海外/全球词（`海外`/`全球`/`新兴市场`/`东南亚`/`日经`/`东证`/`日本`/`韩国`/`台湾`/`德国`/`法国`/`英国`/`沙特`/`印度`/`越南`/`欧洲`/`亚太`/`斯托克`/`DAX`/`TOPIX`/`NIKKEI`）→ `overseas`；再匹配显式 A 股词（`沪深`/`上证`/`深证`/`深100`/`深成指`/`A500`/`A50`/`创业板`/`科创`/`北证`）→ `cn` 与显式美股词（`纳斯达克`/`纳指`/`道琼斯`/`道指`/`美股`/`美国`/`北美`/`罗素`/`费城半导体`/`NASDAQ`/`SOX`/`NDX`/`SPX`）→ `us`；最后兜底编制商词（`标普`/`S&P` → `us`，`中证`/`国证` → `cn`）。
  - `markets` 按金额降序输出，过滤 0 金额项。
- **组合体检（`metrics`）**：
  - `coveredAmount` / `coveredPercent`：已穿透金额 `total - uncovered` 及占 `total` 百分比（`total <= 0` 为 `0`，保留 2 位小数）。
  - `top10Amount` / `top10Percent`：按金额降序前 10 个 `items` 合计及占 `total` 百分比。
  - `maxItem`：金额最大单一标的摘要；无持仓时为 `null`。
- **前端展示**：
  - 固定采用 `full` 口径，移除「最新重仓」切换与「基金重合」标签页；「明细与诊断」保留「底层标的」「报告期」两项。
  - 「底层标的」筛选栏固定为 4 个按钮：**`全部`、`美股`、`港股`、`A股`**，默认按金额倒序，保留 `隐藏 <0.1%` 开关与搜索框。
  - 点击「市场地域」环图或图例中的 `美股` / `港股` / `A股` 联动筛选芯片（再次点击恢复 `全部`）；点击 `海外其他` / `暂未识别` 弹出 `ExposureDetailSheet`，列出该分类下全部标的（名称、代码、占比、金额及来源基金），点击单行可下钻查看各来源基金明细。
  - 隐藏尾仓（`<0.1%`）仅影响列表展示，不改变百分比分母；亮/暗六套主题与金额隐私遮蔽全链路生效。

### 2. 资产配置与行业配置接口：`POST /api/ledger/funds/exposure/allocation`

请求体为当前账本所选持仓的 UUID 数组。与主穿透接口独立请求、独立降级，失败不阻塞 P0 展示。

- **指数基金快路径**：先读取 `IFundDisclosureProvider.GetAsync(code, ct, full: false)`（已有 6 小时内存缓存）。识别为指数基金（含 `kind == "index"`）时直接跳过 `zcpz` 与 `HYPZ` 请求，在资产配置中 100% 归入 `index`，在行业配置中计入 `indexExcludedAmount` / `indexExcludedPercent`。
- **资产配置（`zcpz_{code}.html`）**：
  - 解析 `<table class="w782 comm tzxq">` 首条数据行，按表头动态定位列（兼容 QDII 新增的「存托凭证占净比」列及表头附带的杠杆提示文字）。
  - `equityPercent = 股票占净比 + 存托凭证占净比`，`bondPercent = 债券占净比`，`cashPercent = 现金占净比`（`--`/`---` 视作 0）。
  - 若 `sum = equity + bond + cash < 100`，差额 `100 - sum` 归入 `otherDisclosed`（与获取失败的 `missing` 严格区分）。
  - 若 `sum > 100`（如债基质押回购杠杆），保留原值并标记 `hasLeverage = true`，`otherDisclosedPercent = 0`，前端切换为带杠杆徽标和 100% 参考线的横向比例条。
- **行业配置（`HYPZ`）**：
  - 请求 `https://api.fund.eastmoney.com/f10/HYPZ?fundCode={code}&year=`，取 `Data.QuarterInfos` 中最新一期非空 `HYPZInfo`。
  - 逐行按 `HYDM` 分离双体系：单英文字母（`^[A-Za-z]$`）归入 `csrc`（国内证监会行业）；纯数字（`^[0-9]+$`，如 `25`、`45`、`99`）归入 `gics`（港美/海外 GICS 行业），严禁混并。
  - 按 `(taxonomy, code)` 汇总金额 `fund.Value * weight / 100`，组合占比统一以当前分析范围总市值 `total` 为分母。

## 缓存与解析边界

- 定期报告表 `AddFundReportCache` 仅缓存公开 `FundDisclosure` JSONB，不进入账本备份；新增的 `ExposureAsset.Market`（默认 `null`）与 `FundDisclosure.MarketChecked`（默认 `false`）均为末尾可选参数，保持既有 JSONB 反序列化向后兼容。
- **F10 `unlisted:` 补齐与旧缓存自愈**：`ParseArchive` 产出的结果若含静态规则仍为 `unknown` 的 `unlisted:*` 标的，会尝试读取一次同报告原文 PDF，`MatchPdfMarket` 优先按「精确权重 + 代码或规范化名称」匹配（命中多个候选时仅在市场结论唯一时采纳）；无身份命中时，仅在总行数一致且该行权重在原文中唯一时才按行号回退补全 `Market`（PDF 下载或解析失败时静默保留原结果），随后统一标记 `MarketChecked = true` 写入缓存。既有旧缓存若 `!MarketChecked` 且包含 `Market == null` 的 `ISIN.*` / `unlisted:*`，会跳过一次 24h / 同 `DocumentId` 短路执行补全并写回 `MarketChecked = true`，之后恢复正常缓存策略。
- 查询时按 24 小时有效期检查公告；启用 `QuoteRefreshScheduler` 的 `Enabled` 与 `IncludeFunds` 时，后台每 6 小时扫描在持基金并刷新过期数据。
- `EastmoneyAllocationProvider` 对 `zcpz` 与 `HYPZ` 分别使用 `IMemoryCache`：有效非空结果缓存 12 小时，空结果或瞬时错误短缓存 15 分钟，并区分「正常无行业（如货币基金）」与「上游失败（写入 `warnings`）」。同缓存实例内按基金代码进行 Single-Flight 合并，上游全局并发上限为 4。
- 原文 PDF 解析依赖 Poppler 的 `pdftotext` 命令，API Docker 镜像已包含此依赖；非容器部署需另行安装。暂不支持扫描件及未识别排版，无法确认时返回提示。所有公开报告、配置与附件均通过东方财富获取。
