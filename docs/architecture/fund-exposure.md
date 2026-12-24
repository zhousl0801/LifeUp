# 基金持仓穿透

基金页面默认选择完整持仓，且基金穿透与股票账户保持独立（不合并 `StockPositions`）。隐私模式下穿透面板照常展示，仅遮蔽 `¥` 金额，百分比、数量与分布结构保持可见。

## 接口与口径

### 1. 主穿透接口：`POST /api/ledger/funds/exposure?mode=full`

请求体为当前账本所选持仓的 UUID 数组。省略 `mode` 时兼容原客户端，等同 `mode=latest`；无效模式返回 `400`。

```mermaid
flowchart TD
  A[当前持仓市值] --> B{跟踪指数}
  B -->|是| C[指数全额归类]
  B -->|否| D{分析口径}
  D -->|latest| E[最近披露的前十大股票]
  D -->|full| F[按代码和报告期查询缓存]
  F -->|需刷新| G[核对基金定期公告]
  G --> H[匹配年报或半年报的展开明细]
  H -->|无法确认| I[校验报告原文股票表]
  H -->|通过| J[按证券汇总市值]
  I -->|通过| J
  I -->|失败| K[提示沿用旧报告或未覆盖]
  F -->|有效| J
  C --> J
  E --> J
  J --> L[组合体检 + 市场分布 + 两两重合]
```

- **保留既有字段与口径**：`mode`、`total`、`uncovered`、`items`、`reports`、`warnings` 保持向后兼容。跨平台同代码合并、4 并发抓取、缺失基金保留在总市值分母中；同一基金只应用一个报告期，完整模式不会混入季度前十。
- **市场归类（`item.market` / `markets`）**：取值 `"cn"` / `"hk"` / `"us"` / `"overseas"` / `"unknown"`。
  - 股票 `key`：`1.`、`0.` 开头归入 `cn`（含沪/深/北交所）；`116.` 归入 `hk`；`105.`/`106.`/`107.` 归入 `us`；`ISIN.*` 与 `unlisted:*` 保持 `unknown`（不按 ISIN 前两位注册地猜测上市市场）。
  - 指数 `key`/`name`：`QQQ` 或含 `纳斯达克`/`纳指`/`标普`/`道琼斯`/`NASDAQ`/`S&P` 归入 `us`；含 `恒生`/`港股`/`香港`/`HSI` 归入 `hk`；含 `沪深`/`中证`/`上证`/`深证`/`创业板`/`科创`/`北证`/`A股`/`国证` 归入 `cn`；含 `日经`/`东证`/`德国`/`法国`/`印度`/`越南`/`欧洲`/`亚太` 归入 `overseas`；其余归入 `unknown`。
  - `markets` 按金额降序输出，过滤 0 金额项。
- **组合体检（`metrics`）**：
  - `coveredPercent`：`(total - uncovered) / total * 100`（`total <= 0` 为 `0`，保留 2 位小数）。
  - `top10Amount` / `top10Percent`：按金额降序前 10 个 `items` 合计及占 `total` 百分比。
  - `maxItem`：金额最大单一标的摘要；无持仓时为 `null`。
  - `overlapAmount` / `overlapPercent` / `overlapItemCount`：被至少 2 只不同基金持有的 `items`（`sources.length > 1`）合计金额、占比与标的数，每个标的只计一次。
- **基金两两重合（`overlaps`）**：按**实际 `(kind, key)`（QQQ 展示分组前）**计算精确权重交集 $\sum_i \min(w_{A,i}, w_{B,i})$，权重取基金自身披露净值占比，不重新归一化。
  - `sameBenchmark`：两只指数基金跟踪同一实际指数，`overlapPercent = 100`，`sharedCount = 1`。
  - `sameDisplayGroup`：两只指数基金跟踪不同实际指数，但同属一个展示分组（如 `159509` 纳指科技市值加权与 `270042` 纳指 100 同属 `QQQ`），`overlapPercent = null`，在 `fundA.benchmark` / `fundB.benchmark` 保留各自真实跟踪指数。
  - `overlap`：非同指数但存在共同持仓（`sharedCount >= 1` 且 `overlapPercent > 0`），`sharedItems` 按 `minPercent` 降序排列。
  - 排序：有数值 `overlapPercent` 的在前按降序排列，`sameDisplayGroup` 在后。
- **前端展示**：默认 `full` 口径，隐藏尾仓（`<0.1%`）仅影响列表展示，绝不改变百分比分母；结构透视与 `BottomSheet` 明细均支持亮/暗六套主题与金额隐私遮蔽。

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

- 定期报告表 `AddFundReportCache` 仅缓存公开 `FundDisclosure` JSONB，不进入账本备份且结构保持向后兼容。查询时按 24 小时有效期检查公告；启用 `QuoteRefreshScheduler` 的 `Enabled` 与 `IncludeFunds` 时，后台每 6 小时扫描在持基金并刷新过期数据。
- `EastmoneyAllocationProvider` 对 `zcpz` 与 `HYPZ` 分别使用 `IMemoryCache`：有效非空结果缓存 12 小时，空结果或瞬时错误短缓存 15 分钟，并区分「正常无行业（如货币基金）」与「上游失败（写入 `warnings`）」。同缓存实例内按基金代码进行 Single-Flight 合并，上游全局并发上限为 4。
- 原文 PDF 解析依赖 Poppler 的 `pdftotext` 命令，API Docker 镜像已包含此依赖；非容器部署需另行安装。暂不支持扫描件及未识别排版，无法确认时返回提示。所有公开报告、配置与附件均通过东方财富获取。
