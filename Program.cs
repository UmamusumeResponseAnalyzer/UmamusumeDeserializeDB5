using Newtonsoft.Json;
using Spectre.Console;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using UmamusumeDeserializeDB5.Generator;

namespace UmamusumeDeserializeDB5
{
    public static class UmamusumeDeserializeDB5
    {
        public static async Task<int> Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            try
            {
                await Generate(args);
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 1;
            }
        }

        private static async Task Generate(string[] args)
        {
            if (args.Length == 3 && args[0] == "--skill-planning")
            {
                SkillPlanningDataGenerator.Generate(args[1], args[2]);
                return;
            }
            if (args.Length >= 1 && args[0] == "--ebot")
            {
                Data.Config = DataConfig.Load(validatePaths: false);
                var target = args.Length >= 2 ? Path.GetFullPath(args[1]) : Path.GetFullPath("./output/ja-JP");
                if (!await EbotData.GenerateAsync(target))
                    throw new InvalidOperationException("Ebot 数据包未生成");
                return;
            }
            var sw = Stopwatch.StartNew();
            Data.Initialize();

            Directory.CreateDirectory("./output/ja-JP/");
            // Ebot 数据包与 master.mdb 无关，先抓好写进 ja-JP，后面打 zip 时一并收走
            var ebotBuilt = await EbotData.GenerateAsync(Path.GetFullPath("./output/ja-JP"));
            Directory.SetCurrentDirectory("./output/ja-JP/");
            new CardName().Generate();
            var stories = new Events().Generate();
            var jpMaleEvents = await new NewEvents(trainerIsMale: true).Generate(stories);
            var jpFemaleEvents = await new NewEvents(trainerIsMale: false).Generate(stories);
            new SkillDataMgr().Generate();
            SkillPlanningDataGenerator.Generate(Data.MDB_JP_FILEPATH, Directory.GetCurrentDirectory());
            new ClimaxItems().Generate();
            new TalentSkillSet().Generate();
            new FactorIds().Generate();
            new SkillUpgradeSpecialityGenerator().Generate();
            new SuccessionRelation().Generate();
            new WinSaddle().Generate();
            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    foreach (var i in Directory.EnumerateFiles("./", "*.br", SearchOption.TopDirectoryOnly))
                    {
                        zip.CreateEntryFromFile(i, Path.GetFileName(i));
                    }
                }
                File.WriteAllBytes(@$"../日版数据v{DateTime.Now:yyMMddHHmmss}.zip", ms.ToArray());
            }

            if (Data.Config.UseTw)
            {
                Directory.CreateDirectory("../../output/zh-TW/");
                Directory.SetCurrentDirectory("../../output/zh-TW/");
                if (ebotBuilt)
                {
                    // Ebot 数据包只含 id 与数值，与语言无关，直接复用日版产物
                    foreach (var f in new[] { EbotData.COURSE_FACTOR_FILE, EbotData.CHAMPION_MEETING_FILE })
                        File.Copy(Path.Combine("../../output/ja-JP", f), f, true);
                    AnsiConsole.MarkupLine("[grey]已复制 Ebot 数据包到 zh-TW[/]");
                }
                Data.UseTw();
                new CardName().Generate();
                await new NewEvents(trainerIsMale: true).Generate(stories, jpMaleEvents);
                await new NewEvents(trainerIsMale: false).Generate(stories, jpFemaleEvents);
                new SkillDataMgr().Generate();
                SkillPlanningDataGenerator.Generate(Data.MDB_TW_FILEPATH, Directory.GetCurrentDirectory());
                new ClimaxItems().Generate();
                new TalentSkillSet().Generate();
                new FactorIds().Generate();
                new SkillUpgradeSpecialityGenerator().Generate();
                new SuccessionRelation().Generate();
                new WinSaddle().Generate();
                using (var ms = new MemoryStream())
                {
                    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                    {
                        foreach (var i in Directory.EnumerateFiles("./", "*.br", SearchOption.TopDirectoryOnly))
                        {
                            zip.CreateEntryFromFile(i, Path.GetFileName(i));
                        }
                    }
                    File.WriteAllBytes(@$"../台版数据v{DateTime.Now:yyMMddHHmmss}.zip", ms.ToArray());
                }
            }
            else
            {
                AnsiConsole.MarkupLine("[yellow]已跳过台版数据生成 (appsettings.json -> UseTw = false)[/]");
            }
            sw.Stop();
            AnsiConsole.WriteLine($"总用时: {sw.Elapsed.TotalSeconds} 秒");
        }
    }

    class KamigameEvent
    {
        public string Name { get; set; }
        public string Category { get; set; }
        public string Character { get; set; }
        public string Timing { get; set; }
        public List<Choice> Choices { get; set; }
        public string ScenarioLinkCharacter { get; set; }
    }
    public class Story
    {
        public long Id { get; set; }
        public string Name { get; set; }
        public string TriggerName { get; set; }
        public bool IsSupportCard { get; set; }
        public List<List<Choice>> Choices { get; set; } = [];

        [JsonIgnore]
        public static bool SerializeIsSupportCard { get; set; } = false;
        public bool ShouldSerializeIsSupportCard()
        {
            if (SerializeIsSupportCard)
            {
                return true;
            }
            else
            {
                return false;
            }
        }
    }

    public class EffectValue
    {
        public int[] Values = new int[10];  // 速耐力根智，pt，hint, 体力，羁绊，心情
        public string? BuffName { get; set; }
        public List<string> SkillNames = new List<string>();
        public List<string> Extras = new List<string>();
    }

    public class Choice
    {
        public string Option { get; set; } = string.Empty;
        public string SuccessEffect { get; set; } = string.Empty;
        public string FailedEffect { get; set; } = string.Empty;

        public EffectValue? SuccessEffectValue { get; set; }
        public EffectValue? FailedEffectValue { get; set; }

        public static List<string> EffectTextToId = new List<string>
        {
            "スピード",
            "スタミナ",
            "パワー",
            "根性",
            "賢さ",
            "スキルPt",
            "ヒント",
            "体力",
            "絆",
            "やる気",  // 以上对应EffectValue.Values
            "全ステータス",   // 10
            "獲得",
            "ランダムな",
            "直前のトレーニング",
            "全能力",
            "ランダムで",    // 15
            "全パフォーマンス",
            "解消", // 以下词条不处理，作为其他说明放在Extras里面
            "進行イベント打ち切り",
            "イベント進行打ち切り",
            "トレーニングに現れるようになる",
            "トレーニングが制限",
            "トレーニング制限",
            "レース制限",
            "すべての競技",
            "固有スキル",
            "ファン数",
            "適性Pt",
            "新メンバー加入",
            "目標",
            "チームメンバー",
            "-"
        };

        public static EffectValue? ParseEffectValue(string effect)
        {
            EffectValue ret = new EffectValue();
            if (effect.Length == 0) return null;    // 空事件返回Null

            foreach (string s in effect.Split("、"))
            {
                string t = s.Replace("−", "-"); // 替换减号
                if (t.Contains("上限") || t.StartsWith("体力最大値") || t.StartsWith("体力の最大値"))
                {
                    ret.Extras.Add(t);
                    continue;
                }
                int effectId = EffectTextToId.FindIndex(x => t.Contains(x));
                int effectValue = 0;
                Match m = Regex.Match(t, "[+-]\\d+");
                if (m.Success)
                {
                    try
                    {
                        effectValue = Int32.Parse(m.Value);
                    }
                    catch (FormatException e)
                    {
                        AnsiConsole.WriteLine($"非法数字：{m.Value}");
                    }
                }
                if (effectId < 0)
                {
                    AnsiConsole.WriteLine($"未知事件效果: {s}"); // 其他还有很多无效词条，或者输入不规范的（包括打针），这里就不管了
                    ret.Extras.Add(t);
                }
                else
                {
                    if (effectId < 10)
                    {
                        ret.Values[effectId] = effectValue;
                        if (t.Contains("やる気↑"))     // 特判
                            ret.Values[9] = 1;
                        if (effectId == 6)  // hint
                        {
                            Match n = Regex.Match(t, "「(.+?)」");
                            if (n.Success)
                                ret.SkillNames.Add(n.Groups[1].Value);
                        }
                        else if (effectId == 7 && t.Contains("全回復"))
                        {
                            ret.Values[7] = 120;
                        }
                    }
                    else
                    {
                        Match match;
                        switch (effectId)
                        {
                            case 10:
                            case 14 or 16: // 全属性
                                for (int i = 0; i < 5; ++i)
                                    ret.Values[i] = effectValue;
                                break;
                            case 11:  // 获得状态 
                                match = Regex.Match(t, "「(.+?)」");
                                if (match.Success)
                                    ret.BuffName = match.Groups[1].Value;
                                break;
                            case 12 or 15: // 随机，转为全属性
                                match = Regex.Match(t, "ランダム.(\\d+)");
                                if (match.Success)
                                {
                                    try
                                    {
                                        effectValue *= Int32.Parse(match.Groups[1].Value);
                                    }
                                    catch (FormatException e)
                                    {
                                        AnsiConsole.WriteLine($"非法数字：{m.Value}");
                                    }
                                    if (effectValue > 0) effectValue = Math.Max(5, effectValue);
                                    if (effectValue < 0) effectValue = Math.Min(-5, effectValue);
                                    for (int i = 0; i < 5; ++i)
                                        ret.Values[i] += effectValue / 5;
                                }
                                break;
                            case 13: // 上次训练的，转为全属性
                                if (effectValue > 0) effectValue = Math.Max(5, effectValue);
                                if (effectValue < 0) effectValue = Math.Min(-5, effectValue);
                                for (int i = 0; i < 5; ++i)
                                    ret.Values[i] += effectValue / 5;
                                break;
                            default:
                                // 已知但不处理的词条放在Extras里
                                ret.Extras.Add(t);
                                break;
                        }
                    }
                }
            }
            // AnsiConsole.WriteLine(effect);
            // AnsiConsole.WriteLine(JsonConvert.SerializeObject(ret));
            return ret;
        }
    }
    public class SingleModeStoryData
    {
        public string Name { get; set; } = "未找到";
        public long id { get; set; }
        public long story_id { get; set; }
        public long short_story_id { get; set; }
        public long card_id { get; set; }
        public long card_chara_id { get; set; }
        public long support_card_id { get; set; }
        public long support_chara_id { get; set; }
        public long show_progress_1 { get; set; }
        public long show_progress_2 { get; set; }
        public long show_clear { get; set; }
        public long show_succession { get; set; }
        public long event_title_style { get; set; }
        public long event_title_dress_icon { get; set; }
        public long event_title_chara_icon { get; set; }
        public long se_change { get; set; }
        public long ending_type { get; set; }
        public long race_event_flag { get; set; }
        public long mini_game_result { get; set; }
        public long gallery_main_scenario { get; set; }
        public long gallery_flag { get; set; }
        public long gallery_list_id { get; set; }
        public long past_race_id { get; set; }
    }
    public class TextData
    {
        public long id { get; set; }
        public long category { get; set; }
        public long index { get; set; }
        public string text { get; set; }
    }
}
