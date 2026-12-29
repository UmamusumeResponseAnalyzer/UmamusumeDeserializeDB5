# UmamusumeDeserializeDB5
[UmamusumeResponseAnalyzer](https://github.com/UmamusumeResponseAnalyzer/UmamusumeResponseAnalyzer) 的日服和台服数据生成工具。

## 生成日服和台服资源

1. 使用 .NET 10 或更新版本的 SDK 运行 `dotnet build -c Release`，将 `bin/Release/net10.0` 的内容复制到独立运行目录。
2. 从仓库根目录复制 `nicknames.txt`、`correctedEventNames.txt`、`correctedTriggerNames.txt`。完整生成会回写校正表，新增的事件名和触发对象可能需要交互选择。
3. 在运行目录创建 `appsettings.json`，仅覆盖 `appsettings.default.json` 中需修改的字段。下例只生成日服数据。相对路径以启动时的工作目录为准。

```json
{
  "JpDbPath": "data/ja-JP/master.mdb",
  "StoryDataPath": "Ext_Jp/story/data",
  "UseTw": false,
  "EbotBodySource": "precomputed"
}
```

4. 如需生成台服数据，将 `UseTw` 设为 `true`，同时填写 `TwDbPath`（台服 `master.mdb`）和 `TwStoryDataPath`（StoryDataExtractor 的 `Ext_Tw/story/data`）。关闭台服时无需准备这两项。剧本提取数据的更新时间决定选项文本的覆盖范围。
5. 在运行目录执行 `UmamusumeDeserializeDB5.exe`。日版始终生成，台版按开关生成，分别写入 `output/ja-JP` 和 `output/zh-TW`。每个 ZIP 位于 `output`，仅包含本次对应语言的产物。退出码为 0 表示成功，非零时请核对错误信息，不要发布残留文件。

## Ebot 技能数据

完整生成会联网读取 [Ebot](https://ebot-uma.cn/) 的档位、评分和赛道数据。日台版共享同一批 `skill_course_factor.br` 和 `skill_champion_meeting.br`。两包的 `meta.sourceVersion` 和 `meta.builtAt` 必须一致。站点缺失的赛道列入马身包 `meta.missing`。

| EbotBodySource | 马身和浮动区间来源 |
|---|---|
| `precomputed` | 使用站点预计算表，默认选项，无需 Node。 |
| `simulator` | 使用本地已审阅的模拟器快照。设置 `EbotSimulatorPath`，按[模拟器说明](tools/ebot-body/README.md)准备输入和 Node。 |

马身包的 `meta.bodySource` 记录实际来源。任一来源出错均会停止生成，不自动换源。以下命令只生成两份 Ebot 资源，无需主库和剧本。省略输出目录时写入 `output/ja-JP`。

```powershell
./UmamusumeDeserializeDB5.exe --ebot ./ebot-output
```

## 事件与技能规划

事件效果来自 Kamigame 和有来源的手工补录。体力上限、属性上限记录在 `Extras` 中，`Values` 记录实际增减。

技能进化条件的 `Type=0/None` 表示仅由服务器判定，不做本地预测。`Group` 取自主表 `skill_upgrade_condition.num`，同组条件取或，不同组取且。

`skill_planning.br` 为 Host 技能规划目录（格式 1），包含技能、费用门槛、原始发动条件、适性／效果标签、角色／剧本／继承进化和剧本名额。持有条件按日文或繁体中文主数据文本模板解析，未知持有条件记录为 `Unverified`；数值进度及门槛由报文提供。效果标签按 GameAssembly 的 `GetSkillEffectTag` 分类，不能用图标或速度属性标签代替速度效果。

只生成技能规划目录时可从仓库根目录运行以下命令，无需联网或提供配置文件。

```powershell
dotnet run -c Release -- --skill-planning <master.mdb路径> <输出目录>
```

输入以 SQLite 只读方式打开。日版和台版均使用各自的主库生成 `skill_planning.br`，并保留 `skill_data.br` 等现有产物。
