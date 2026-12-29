# ebot-body —— 赛道马身离线计算

用 [ebot-uma.cn](https://ebot-uma.cn/) 模拟器页面自带的 JS 引擎，在 Node 里离线算出
「每赛道 × 每跑法 × 每技能」的单独马身与浮动区间，供 DB5 生成 `skill_champion_meeting.br`。

## 依赖

- Node ≥ 18（脚本用 `vm`、`URL`、`Process.Start("node")` 由 DB5 调用）
- 在 `appsettings.json` 中将 `EbotBodySource` 设为 `simulator`，用 `EbotSimulatorPath` 指定包含以下三份文件的本地目录。工具会执行快照中的代码，运行前应确认脚本来源并审阅内容。
  - `--html` `database.html` 原文（含 ENG 与 UI 两段内联脚本）
  - `--core` `EBD["dbCore"]` 脚本（技能表）
  - `--sim`  `EBD["dbSim"]` 脚本（赛道与支援卡数据）

## 用法

```bash
# 只校验引擎与数据能否加载（站点改版后先跑这个）
node tools/ebot-body/calc.cjs --check --html database.html --core dbCore.js --sim dbSim.js

# 正常计算
node tools/ebot-body/calc.cjs --html database.html --core dbCore.js --sim dbSim.js \
  --courses nakayama-turf-2500,tokyo-turf-2400 --out body.json
```

输出：`{ meta, body: {cid:{style:{skillId:马身}}}, range: {cid:{style:{skillId:[lo,hi]}}} }`。
`range` 只对随机发动技能有值（detail 模式取 24 个采样点的 min/max）。

## 站点改版时怎么同步

工具依赖站点页面的三处结构，任何一处变化都会在 `--check` 或运行时给出明确报错：

| 锚点 | 位置 | 失配时的报错 |
|---|---|---|
| `const ENG = (() =>` | database.html 内联脚本 | 「database.html 里找不到 ENG/UI 内联脚本」 |
| `function soloOf(` | UI 内联脚本 | 同上 |
| `return { show, hide, on: () => !$('dbSimV').hidden };` | `dbSimPro(X)` 末尾 | 「UI 脚本里找不到 dbSimPro 的 return 标记」 |

同步步骤：

1. 检查本地 `database.html` 中的 ENG / UI 是否仍是内联 `<script>`。若结构变化，先核对快照内容，再调整 `loadBlocks` 读取方式。
2. 若 `dbSimPro` 的 return 语句变了，更新 `calc.cjs` 里的 `MARK` 常量。注入点必须在
   `dbSimPro` 函数体内、return 之前，否则 `spec/soloSetup/S0/pkIndex` 不在作用域。
3. 改完先跑 `--check`，再跑单赛道，抽查 3–5 个技能与站点模拟器显示值是否一致
   （站点：`database.html#sim/<赛道>/<跑法>`，点「加技能」看单独马身）。

## 已知边界

- 面板固定为站点默认：速度 2200 / 耐力 0 / 力量 1700 / 根性 1200 / 智力 1600。
- 适性不符、不能发动的技能不会写入。单个技能计算异常会终止生成并报告赛道、跑法和技能 ID。
- 评分不在本工具范围内：站点技能页的评分来自 `db/<cid>.js` 预计算表，DB5 仍从那里取。
