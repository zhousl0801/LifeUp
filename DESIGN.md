---
name: LifeUp
description: 个人财务仪表盘，强调数据比较和操作效率。
colors:
  primary: '#FCD535'
  brand: '#B78500'
  text: '#181A20'
  gain: '#D9304E'
  loss: '#0A9E65'
  surface: '#FFFFFF'
  page: '#FAFAFA'
  secondary: '#535D6A'
  divider: '#EAECEF'
  soft: '#FFF8D9'
  link: '#9A6F00'
  danger: '#B4233D'
  on-danger: '#FFFFFF'
  hover: '#F0B90B'
  pressed: '#D9A507'
  dark-page: '#0B0E11'
  dark-surface: '#1E2329'
  dark-text: '#EAECEF'
  dark-secondary: '#929AA5'
  dark-divider: '#2B3139'
  dark-gain: '#F6465D'
  dark-loss: '#0ECB81'
  claude-primary: '#B2583C'
  claude-dark-primary: '#D98468'
  apple-primary: '#0071E3'
  ysl-primary: '#000000'
  ysl-dark-primary: '#FFFFFF'
  wise-primary: '#9FE870'
  linear-primary: '#525EC8'
  linear-dark-primary: '#5E6AD2'
typography:
  display:
    fontFamily: '"IBM Plex Sans", "Inter", -apple-system, BlinkMacSystemFont, "PingFang SC", "Noto Sans SC", sans-serif'
    fontSize: 2.75rem
    fontWeight: 700
    lineHeight: 1.15
  headline:
    fontFamily: '"Inter", -apple-system, BlinkMacSystemFont, "PingFang SC", "HarmonyOS Sans", "Noto Sans SC", sans-serif'
    fontSize: 1.75rem
    fontWeight: 700
    lineHeight: 1.15
  title:
    fontFamily: '"Inter", -apple-system, BlinkMacSystemFont, "PingFang SC", "HarmonyOS Sans", "Noto Sans SC", sans-serif'
    fontSize: 1.25rem
    fontWeight: 700
    lineHeight: 1.15
  body:
    fontFamily: '"Inter", -apple-system, BlinkMacSystemFont, "PingFang SC", "HarmonyOS Sans", "Noto Sans SC", sans-serif'
    fontSize: 1rem
    fontWeight: 400
    lineHeight: 1.45
  label:
    fontFamily: '"Inter", -apple-system, BlinkMacSystemFont, "PingFang SC", "HarmonyOS Sans", "Noto Sans SC", sans-serif'
    fontSize: 0.75rem
    fontWeight: 600
    lineHeight: 1.45
rounded:
  square: 0px
  tag: 4px
  control: 8px
  card: 12px
  sheet: 16px
  pill: 999px
spacing:
  app-top-gap: 24px
  space-1: 4px
  space-2: 8px
  space-3: 12px
  space-4: 16px
  space-5: 24px
  space-6: 32px
  page-gutter: 20px
  card-padding: 20px
  nav-height: 57px
  touch-target: 44px
components:
  button-primary:
    backgroundColor: '{colors.primary}'
    textColor: '{colors.text}'
    rounded: '{rounded.control}'
    padding: 0 20px
  button-secondary:
    backgroundColor: '{colors.surface}'
    textColor: '{colors.text}'
    rounded: '{rounded.control}'
    padding: 0 18px
  button-danger:
    backgroundColor: '{colors.danger}'
    textColor: '{colors.on-danger}'
    rounded: '{rounded.control}'
    padding: 0 20px
  button-soft:
    backgroundColor: '{colors.soft}'
    textColor: '{colors.link}'
    rounded: '{rounded.control}'
    padding: 0 14px
  button-confirm:
    backgroundColor: '{colors.primary}'
    textColor: '{colors.text}'
    rounded: '{rounded.control}'
    padding: 0 18px
  button-icon:
    backgroundColor: '{colors.surface}'
    textColor: '{colors.text}'
    rounded: '{rounded.control}'
    padding: '0'
  button-primary-hover:
    backgroundColor: '{colors.hover}'
  button-primary-active:
    backgroundColor: '{colors.pressed}'
  field:
    backgroundColor: '{colors.surface}'
    textColor: '{colors.text}'
    rounded: '{rounded.square}'
    padding: 11px 16px
  badge:
    backgroundColor: '{colors.soft}'
    textColor: '{colors.brand}'
    rounded: '{rounded.tag}'
    padding: 3px 8px
  card:
    backgroundColor: '{colors.surface}'
    textColor: '{colors.text}'
    rounded: '{rounded.card}'
    padding: 20px
  navigation:
    backgroundColor: '{colors.surface}'
    textColor: '{colors.secondary}'
    rounded: '{rounded.square}'
---

# Design System: LifeUp

## Overview

**Creative North Star: "个人财务仪表盘"**

LifeUp 的界面专业、精确、直接。用户沿着对齐的数列比较金额，通过相邻的日期、单位和正负号判断变化。紧凑的行距让同类数据留在同一视野内，避免过多留白。

按钮、卡片和输入框精细克制，弱化容器，突出数字。页面、卡片和浮层以明度差引导视线。主要操作的位置保持稳定，按下、保存和失败都在动作发生处给出反馈。

**Key Characteristics:**

- 金额对齐，方向明确
- 相邻数据便于比较，常用操作便于触达
- 六套主题共享信息层级和交互语义

## Colors

文件头以默认币安金亮色为基准。带 dark 的色值记录暗色差异，其他主题的主按钮色按风格命名。组件运行时读取当前主题变量。完整色板见[运行时颜色定义](web/src/styles/color-tokens.css)。

### Primary

明黄用于保存和底栏加号，悬停转金黄，按下转暗金。赭金用于亮色下的选中项与焦点，深赭金用于链接。暗色下品牌强调也用明黄。两种外观的主按钮都配炭黑文字。

### Neutral

亮色从雾白页面过渡到瓷白卡片，用银灰细线分隔。炭黑标出主数据，石板灰承载说明。暗色从深色页面逐层提亮，正文转为浅色。主题名称、圆角与具体页面约定见[详细设计语言](docs/design/DESIGN.md)。

### Financial values

**The 盈亏方向 Rule.** 盈利用玫红并带正号，亏损用翡翠绿并带负号。日常收支与操作结果各用自己的语义色。

## Typography

界面文字优先用 Inter，中文回退到苹方、HarmonyOS Sans 或 Noto Sans SC。金额优先用 IBM Plex Sans，再回退到 Inter 和系统字体。使用分档字号，让主值、标题与说明形成稳定的阅读顺序。

- **Display**　展示数字用 36 或 44px，字重 700。总览主金额单独按视口缩放（32–40px，11vw），行高 1.15，字距 −0.04em。
- **Headline / Title**　标题按层级用 28、22、20 或 17px，字重 600–700。
- **Body**　正文 15–16px，常规行高 1.45，长说明 1.65。
- **Label**　说明 12–13px，状态标签 12px、字重 600。底栏短标签单独用 11px。

**The 数字对齐 Rule.** 金额和百分比启用等宽数字，列表中同列数值靠右对齐。窄屏先缩放主金额，保留符号与单位。

## Layout

手机竖屏单列，页面与底栏最大宽度 430px。视口达到 600px 后，页面在桌面画布内居中，上下各留 24px，沿用手机布局。

以 4px 为基础，间距依次为 4、8、12、16、24、32px。标准页边距和卡片内距均为 20px。页头相邻操作间隔 12px，独立操作触控区至少 44px。页面顶部在系统安全区后再留 24px，底栏高度 57px 另加底部安全区，正文为底栏预留滚动空间。

## Elevation & Depth

页面衬托卡片，卡片用 1px 细线收边。页头按钮向内描边，避免上沿被遮罩截断。总览主金额区无投影。基金操作菜单等浮层使用细边和柔影（向下 8px，模糊 24px）。

**The 明度分层 Rule.** 先用明度区分页面、卡片和浮层。只有需要表达悬浮关系时才增加柔和投影。

## Shapes

标签、控件、卡片、抽屉分别取主题对应的圆角。币安金依次为 4、8、12、16px，高定方角四档均为 0px。胶囊用于轻量筛选或徽标。独立方角入口与通用图标按钮分开处理。图标沿用线性 SVG，图形按钮保留可访问名称。

## Components

### Buttons

保存按钮最小高度 52px，左右内距 20px。确认按钮为 48px 和 18px。中性次按钮为 44px 和 18px，悬停时文字转品牌色。基金菜单辅助操作用浅色底，最小高度 44px，左右内距 14px。危险按钮用独立警示色，最小高度 48px，左右内距 20px。通用图标按钮为 44px 方形。

常规按钮按下缩至 97%，按入 70ms，松开 110ms。键盘焦点使用 2px 间隔和 2px 外环。禁用态使用专用底色、边框和文字色。保存时保持按钮宽度，失败后保留输入。

### Chips & Cards

FIRE 状态标签使用浅底和紧凑内距（上下 3px，左右 8px）。分析卡用主题表面色和标准卡片内距，数字启用等宽特性。明细列表以细线分行，左侧名称和说明，右侧数值。

### Inputs

标准表单行最小高度 50px，上下内距 11px，左右 16px。输入框透明、无边框、右对齐，字号 16px。聚焦时整行底色混入 4% 品牌色，取代单独的输入框外环。

### Navigation & Sheets

底栏五等分，依次为账单、总览、记一笔、FIRE、我的。当前项用品牌色、实心图标和加粗文字。中央加号使用主按钮配色与控件圆角。分段选择器用 2px 短下划线标出当前项。

底部抽屉进入 280ms，退出 200ms。系统要求减少动态效果时取消位移与缩放，必要时只保留轻微淡入淡出。

## Do's and Don'ts

### Do

- **Do** 用主题变量设置主操作、图表和选中态，分别核对亮暗外观。
- **Do** 隐藏金额时同步处理图表提示、读屏文本和可推断资产范围的勋章等级。
- **Do** 让用户比较数字时能同时看到所属周期和单位。

### Don't

- **Don't** 用盈亏色铺满卡片，或借用它表达确认与取消。
- **Don't** 给普通卡片叠加光晕、毛玻璃或重投影。
- **Don't** 为增加留白拆散相互比较的数据，或把核心金额字重降到 400。
