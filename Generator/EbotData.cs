using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Spectre.Console;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace UmamusumeDeserializeDB5.Generator
{
    /// <summary>
    /// 抓取 Ebot 站点（ebot-uma.cn）的预计算数据，生成 skill_course_factor.br 与 skill_champion_meeting.br。
    /// 站点无 API：赛道/技能/档位在 shot.html 引用的脚本（EBD["spData"]），因子与继承 id 在同页的
    /// EBD["studScoreData"]；database.html 引用的脚本里 EBD["dbCore"] 给技能表、EBD["dbSim"] 给 ref 表；
    /// 评分在 db/&lt;courseId&gt;.js（JSONP）。马身与浮动按配置取同一份预计算数据或本地模拟器结果。
    /// </summary>
    internal sealed record EbotData(byte[] CourseFactor, byte[] ChampionMeeting)
    {
        public const string COURSE_FACTOR_FILE = "skill_course_factor.br";
        public const string CHAMPION_MEETING_FILE = "skill_champion_meeting.br";

        const string BaseUrl = "https://ebot-uma.cn/";
        const int TimeoutSeconds = 120;
        static readonly string[] Styles = ["逃", "先", "差", "追"];
        const string DbcMarker = "window.__dbc(";

        // 先在同一卷写完两份临时文件，第二份替换失败时还原第一份。
        public void WriteTo(string outputDir)
        {
            var course = Path.Combine(outputDir, COURSE_FACTOR_FILE);
            var meeting = Path.Combine(outputDir, CHAMPION_MEETING_FILE);
            var staging = Directory.CreateDirectory(Path.Combine(outputDir, $".ebot-{Guid.NewGuid():N}"));
            var first = Path.Combine(staging.FullName, COURSE_FACTOR_FILE);
            var second = Path.Combine(staging.FullName, CHAMPION_MEETING_FILE);
            var previous = Path.Combine(staging.FullName, "previous.br");
            try
            {
                File.WriteAllBytes(first, CourseFactor);
                File.WriteAllBytes(second, ChampionMeeting);
                bool replace = File.Exists(course);
                if (replace)
                    File.Replace(first, course, previous);
                else
                    File.Move(first, course);
                try
                {
                    File.Move(second, meeting, overwrite: true);
                }
                catch
                {
                    if (replace)
                        File.Move(previous, course, overwrite: true);
                    else
                        File.Delete(course);
                    throw;
                }
            }
            finally
            {
                staging.Delete(recursive: true);
            }
        }

        public static async Task<EbotData> GenerateAsync()
        {
            var sw = Stopwatch.StartNew();
            var source = Data.Config.EbotBodySource;
            if (source is not ("precomputed" or "simulator"))
                throw new InvalidOperationException("EbotBodySource 必须指定为 precomputed 或 simulator");
            if (source == "simulator" && string.IsNullOrWhiteSpace(Data.Config.EbotSimulatorPath))
                throw new InvalidOperationException("选择 simulator 时须指定已审阅的本地快照目录 EbotSimulatorPath");

            using var http = CreateHttpClient();

            AnsiConsole.MarkupLine("[grey]抓取 Ebot 站点数据…[/]");
            var shotHtml = await FetchTextAsync(http, BaseUrl + "shot.html");
            var shotPacks = await FetchEbdSourcesAsync(http, shotHtml, "spData", "studScoreData");
            var (spSource, spUrl) = shotPacks["spData"];
            var sp = ParseEbd(spSource, "spData");
            var shotData = ParseEbd(shotPacks["studScoreData"].Text, "studScoreData");
            var version = (string?)sp["v"] ?? string.Empty;
            if (version.Length == 0)
                throw new InvalidOperationException("spData 缺少版本号 v");

            var (refMap, seasons) = await FetchDatabaseAsync(http);
            AnsiConsole.MarkupLine($"[grey]站点版本 {Markup.Escape(version)}，spData 来自 {Markup.Escape(spUrl)}[/]");

            var up = ((JArray)sp["up"]!).Select(u => (string)u[0]!).ToList();
            if (up.Count == 0)
                throw new InvalidOperationException("upcoming 为空，无法确定大赛赛道");

            // 竞技场：courses 里 jjc-* 的虚拟赛道
            var jjc = ((JArray)sp["courses"]!)
                .Where(c => ((string)c[0]!).StartsWith("jjc-", StringComparison.Ordinal))
                .Select(c => (string)c[0]!)
                .ToList();

            // 往期大赛：g1 非空的赛道
            var g1 = (sp["g1"] as JObject)?.Properties()
                .Where(p => p.Value is JArray arr && arr.Count > 0)
                .Select(p => p.Name)
                .ToList() ?? [];

            // skill_course_factor = 当期大赛 + 竞技场，只含档位
            var cfCids = up.Concat(jjc).Distinct().ToList();
            var coursePkg = BuildCourseFactor(sp, shotData, refMap, seasons, spSource, version, cfCids, up, jjc);

            // skill_champion_meeting = 当期大赛 + 往期大赛(G1)，只含马身
            var cmCids = up.Concat(g1).Distinct().ToList();
            var cmCourses = new JArray(((JArray)sp["courses"]!)
                .Where(c => cmCids.Contains((string)c[0]!))
                .Select(c => c.DeepClone()));
            var meetingPkg = await BuildChampionMeetingAsync(http, cmCids, cmCourses, version, up, g1, source);
            // 同一个站点版本可以生成多批，宿主同时核对版本和两包的生成时间。
            var builtAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
            coursePkg["meta"]!["builtAt"] = builtAt;
            meetingPkg["meta"]!["builtAt"] = builtAt;
            var result = new EbotData(EncodeBr(coursePkg), EncodeBr(meetingPkg));
            result.SelfCheck(cfCids, seasons.Count);

            AnsiConsole.MarkupLine(
                $"[green]Ebot 数据包完成[/] 马身来源 {source} / 技能 {meetingPkg["meta"]!["skillCount"]} / 赛季技能 {seasons.Count} / " +
                $"{COURSE_FACTOR_FILE} 赛道 {cfCids.Count}（大赛 {up.Count} + 竞技场 {jjc.Count}）{result.CourseFactor.Length} B / " +
                $"{CHAMPION_MEETING_FILE} 赛道 {((JArray)meetingPkg["meta"]!["courses"]!).Count}（目标 {cmCids.Count}）{result.ChampionMeeting.Length} B / " +
                $"{sw.Elapsed.TotalSeconds:F1}s");
            return result;
        }

        // ---------- 抓取 ----------

        static HttpClient CreateHttpClient()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All
            };
            var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(TimeoutSeconds) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/152.0.0.0 Safari/537.36");
            return http;
        }

        static async Task<string> FetchTextAsync(HttpClient http, string url)
        {
            using var resp = await http.GetAsync(url);
            if (!resp.IsSuccessStatusCode)
                throw new HttpRequestException($"获取 {url} 失败：HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}", null, resp.StatusCode);
            return Encoding.UTF8.GetString(await resp.Content.ReadAsByteArrayAsync());
        }

        /// <summary>按 EBD 键在页面引用的脚本里定位数据源，同一页面只顺序抓一遍脚本</summary>
        static async Task<Dictionary<string, (string Text, string Url)>> FetchEbdSourcesAsync(
            HttpClient http, string pageHtml, params string[] keys)
        {
            var found = new Dictionary<string, (string Text, string Url)>();
            var origin = new Uri(BaseUrl);
            foreach (var src in FindScriptSrcs(pageHtml))
            {
                if (found.Count == keys.Length)
                    break;
                var uri = new Uri(origin, src);
                if (!origin.IsBaseOf(uri))
                    continue;
                var url = uri.AbsoluteUri;
                var text = await FetchTextAsync(http, url);
                foreach (var key in keys)
                {
                    if (found.ContainsKey(key))
                        continue;
                    if (text.Contains(EbdMarker(key), StringComparison.Ordinal))
                        found[key] = (text, url);
                }
            }

            var missing = keys.Where(k => !found.ContainsKey(k)).ToList();
            if (missing.Count > 0)
                throw new InvalidOperationException(
                    "页面引用的脚本里没有这些 EBD 键：" + string.Join(", ", missing) + "，站点结构可能已变化");
            return found;
        }

        static string EbdMarker(string key) => "[\"" + key + "\"]=";

        static async Task<(Dictionary<string, long> RefMap, Dictionary<string, string> Seasons)> FetchDatabaseAsync(HttpClient http)
        {
            var html = await FetchTextAsync(http, BaseUrl + "database.html");

            var packs = await FetchEbdSourcesAsync(http, html, "dbSim", "dbCore");

            // ref：dbSim 的 ref 表，只取整数项
            var map = new Dictionary<string, long>();
            var sim = ParseEbd(packs["dbSim"].Text, "dbSim");
            foreach (var p in ((JObject)sim["ref"]!).Properties())
                if (p.Value.Type == JTokenType.Integer)
                    map[p.Name] = (long)p.Value;

            // 技能赛季：dbCore.skills[i][9] 原文（「春天」「秋或冬」「春或樱花季」），按原文保留、不做首字压缩
            var seasons = new Dictionary<string, string>();
            var core = ParseEbd(packs["dbCore"].Text, "dbCore");
            foreach (var s in (JArray)core["skills"]!)
            {
                if (s is not JArray row || row.Count < 10 || row[0]?.Type != JTokenType.Integer)
                    continue;
                var raw = (string?)row[9] ?? string.Empty;
                if (raw.Length == 0 || raw.IndexOfAny(['春', '夏', '秋', '冬']) < 0)
                    continue;
                seasons[((long)row[0]!).ToString()] = raw;
            }
            if (seasons.Count == 0)
                throw new InvalidOperationException("dbCore.skills 第 9 列没有赛季标记，站点结构可能已变化");

            return (map, seasons);
        }

        // 只有显式选择模拟器时，才将已审阅的本地快照交给 Node。
        static async Task<JObject> BuildSimulatorBodyAsync(List<string> courseIds)
        {
            var tool = Path.Combine(AppContext.BaseDirectory, "tools", "ebot-body", "calc.cjs");
            if (!File.Exists(tool))
                throw new FileNotFoundException("缺少 Ebot 模拟器脚本", tool);
            var psi = new ProcessStartInfo("node")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.Environment.Remove("NODE_OPTIONS");
            psi.Environment.Remove("NODE_PATH");
            psi.ArgumentList.Add(tool);
            foreach (var (option, name) in new[] { ("--html", "database.html"), ("--core", "dbCore.js"), ("--sim", "dbSim.js") })
            {
                var file = Path.Combine(Data.Config.EbotSimulatorPath, name);
                if (!File.Exists(file))
                    throw new FileNotFoundException("缺少 Ebot 模拟器本地快照文件", file);
                psi.ArgumentList.Add(option);
                psi.ArgumentList.Add(file);
            }

            var output = Path.Combine(Path.GetTempPath(), $"ebot-body-{Guid.NewGuid():N}.json");
            foreach (var arg in new[] { "--courses", string.Join(",", courseIds), "--out", output })
                psi.ArgumentList.Add(arg);
            try
            {
                using var proc = Process.Start(psi) ?? throw new InvalidOperationException("未能启动 Node");
                await proc.WaitForExitAsync();
                if (proc.ExitCode != 0)
                    throw new InvalidOperationException($"Ebot 模拟器计算失败，退出码 {proc.ExitCode}");
                return JObject.Parse(await File.ReadAllTextAsync(output));
            }
            finally
            {
                File.Delete(output);
            }
        }

        // ---------- 解析 ----------

        static JObject ParseEbd(string source, string key)
        {
            var marker = EbdMarker(key);
            var i = source.IndexOf(marker, StringComparison.Ordinal);
            if (i < 0)
                throw new InvalidOperationException("脚本里没有 " + marker + " 标记");
            var start = i + marker.Length;
            var end = FindJsonEnd(source, start);
            if (end < 0)
                throw new InvalidOperationException("EBD[" + key + "] 的值不是完整的 JSON 对象");
            return JObject.Parse(source[start..(end + 1)]);
        }

        /// <summary>从 start 处的 '{' 起找配对的花括号，跳过字符串内的括号</summary>
        static int FindJsonEnd(string source, int start)
        {
            var depth = 0;
            var inString = false;
            var escape = false;
            for (var i = start; i < source.Length; i++)
            {
                var c = source[i];
                if (inString)
                {
                    if (escape) escape = false;
                    else if (c == '\\') escape = true;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') inString = true;
                else if (c == '{') depth++;
                else if (c == '}' && --depth == 0) return i;
            }
            return -1;
        }

        static JObject ParseJsonp(string txt, string expectCid)
        {
            var i = txt.LastIndexOf(DbcMarker, StringComparison.Ordinal);
            if (i < 0)
                throw new InvalidOperationException("没有 window.__dbc( 标记");
            var rest = txt[(i + DbcMarker.Length)..];
            var comma = rest.IndexOf(',');
            if (comma < 0)
                throw new InvalidOperationException("JSONP 参数分隔符缺失");
            var cid = JsonConvert.DeserializeObject<string>(rest[..comma].Trim()) ?? string.Empty;
            if (cid != expectCid)
                throw new InvalidOperationException($"courseId 不匹配：文件内 {cid}，期望 {expectCid}");
            var body = Regex.Replace(rest[(comma + 1)..].Trim(), @"\)\s*;?\s*$", string.Empty);
            return JObject.Parse(body);
        }

        static List<string> FindScriptSrcs(string html)
            => Regex.Matches(html, @"<script[^>]*\bsrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)
                .Select(m => m.Groups[1].Value)
                .ToList();

        static bool TryN36(string s, int divisor, out double value)
        {
            value = 0;
            if (string.IsNullOrEmpty(s) || !TryParse36(s, out var raw))
                return false;
            value = raw / (double)divisor;
            return true;
        }

        // Convert.ToInt32 只支持 2/8/10/16 进制，站点用 36 进制，这里自己解
        static bool TryParse36(string s, out long value)
        {
            value = 0;
            var negative = false;
            if (s.Length > 0 && (s[0] == '-' || s[0] == '+'))
            {
                negative = s[0] == '-';
                s = s[1..];
            }
            if (s.Length == 0)
                return false;
            foreach (var ch in s)
            {
                int digit = ch switch
                {
                    >= '0' and <= '9' => ch - '0',
                    >= 'a' and <= 'z' => ch - 'a' + 10,
                    >= 'A' and <= 'Z' => ch - 'A' + 10,
                    _ => -1
                };
                if (digit < 0)
                    return false;
                value = value * 36 + digit;
                if (value > int.MaxValue)
                    return false;
            }
            if (negative)
                value = -value;
            return true;
        }

        // ---------- 构建 ----------

        static JObject BuildCourseFactor(
            JObject sp, JObject shotData, Dictionary<string, long> refMap, Dictionary<string, string> seasons,
            string spSource, string version, List<string> keep, List<string> upCids, List<string> jjcCids)
        {
            var up = (JArray)sp["up"]!;
            var per = (JObject)sp["per"]!;

            var missing = keep.Where(k => !per.ContainsKey(k)).ToList();
            if (missing.Count > 0)
                throw new InvalidOperationException("需要生成档位的赛道缺少 per：" + string.Join(", ", missing));

            var courses = new JArray();
            foreach (var c in (JArray)sp["courses"]!)
                if (keep.Contains((string)c[0]!))
                    courses.Add(c.DeepClone());

            var perOut = new JObject();
            foreach (var k in keep)
                perOut[k] = per[k]!.DeepClone();

            var factors = new JObject();
            foreach (var p in ((JObject)shotData["fac"]!).Properties())
                factors[p.Name] = p.Value is JArray arr && arr.Count > 0 ? arr[0].DeepClone() : JValue.CreateNull();

            var upcoming = new JArray();
            foreach (var u in up)
            {
                var cid = (string)u[0]!;
                var item = new JObject
                {
                    ["courseId"] = cid,
                    ["meeting"] = u[1]?.DeepClone() ?? JValue.CreateNull(),
                    ["raceDate"] = u[2]?.DeepClone() ?? JValue.CreateNull(),
                    ["entryDate"] = u[3]?.DeepClone() ?? JValue.CreateNull(),
                    ["kind"] = u[4]?.DeepClone() ?? JValue.CreateNull(),
                    ["ref"] = refMap.TryGetValue(cid, out var r) ? (JToken)r : JValue.CreateNull()
                };
                upcoming.Add(item);
            }

            var meta = new JObject
            {
                ["schema"] = 1,
                ["kind"] = "skill_course_factor",
                ["sourceVersion"] = version,
                ["sourceHash"] = Sha256Hex(spSource)[..16],
                ["upcoming"] = upcoming,
                ["tiers"] = new JObject
                {
                    ["upcoming"] = new JArray(upCids),
                    ["jjc"] = new JArray(jjcCids)
                },
                ["note"] = "档位按技能表顺序，每技能 4 跑法，覆盖当期大赛与竞技场"
            };

            return new JObject
            {
                ["meta"] = meta,
                ["courses"] = courses,
                ["skills"] = sp["skills"]!.DeepClone(),
                ["per"] = perOut,
                ["gates"] = sp["gates"]!.DeepClone(),
                ["inhIds"] = shotData["inhIds"]!.DeepClone(),
                ["factors"] = factors,
                ["seasons"] = new JObject(seasons.Select(kv => new JProperty(kv.Key, kv.Value)))
            };
        }

        static async Task<JObject> BuildChampionMeetingAsync(
            HttpClient http, List<string> cids, JArray courses, string version,
            List<string> upCids, List<string> g1Cids,
            string source)
        {
            var raws = new Dictionary<string, string>();
            var fetchedAt = new JObject();
            var missing = new List<string>();
            foreach (var cid in cids)
            {
                try
                {
                    raws[cid] = await FetchTextAsync(http, BaseUrl + "db/" + cid + ".js");
                    fetchedAt[cid] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
                }
                catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    // 海外/地方赛道站点没给马身预计算，跳过但记录
                    missing.Add(cid);
                }
            }
            if (missing.Count > 0)
                AnsiConsole.MarkupLine($"[yellow]站点没有这些赛道的马身数据（404），已跳过：{Markup.Escape(string.Join(", ", missing))}[/]");
            if (raws.Count == 0)
                throw new InvalidOperationException("所有赛道都取不到马身数据，站点结构可能已变化");

            // 只对站点真有马身数据的赛道跑模拟器，省掉 404 赛道的无效计算
            var availCids = cids.Where(c => raws.ContainsKey(c)).ToList();
            var simBody = source == "simulator" ? await BuildSimulatorBodyAsync(availCids) : null;

            var body = new JObject();
            var score = new JObject();
            var range = new JObject();
            int? skillCount = null;

            foreach (var cid in availCids)
            {
                var db = ParseJsonp(raws[cid], cid);
                var ids = db.Properties().Select(p => p.Name).ToList();
                if (ids.Count == 0)
                    throw new InvalidDataException($"{cid} 的技能表为空");
                if (skillCount is null)
                    skillCount = ids.Count;
                else if (skillCount != ids.Count)
                    throw new InvalidOperationException($"各赛道技能数不一致：{skillCount} vs {ids.Count}");

                var b = NewStyleSlots();
                var s = NewStyleSlots();
                var g = NewStyleSlots();

                foreach (var id in ids)
                {
                    if (db[id] is not JArray rec || rec.Count < 5)
                        throw new InvalidOperationException($"{cid}/{id}: 记录结构异常");

                    var sc = ((string?)rec[0] ?? string.Empty).Split(',');
                    var ln = ((string?)rec[1] ?? string.Empty).Split(',');
                    var rg = (string?)rec[2] ?? string.Empty;

                    if (sc.Length != 4 || ln.Length != 4)
                        throw new InvalidOperationException($"{cid}/{id}: 列数不是 4（评分 {sc.Length}、马身 {ln.Length}）");

                    for (int st = 0; st < 4; st++)
                    {
                        if (ln[st].Length > 0)
                        {
                            if (!TryN36(ln[st], 100, out var lv))
                                throw new InvalidOperationException($"{cid}/{id}/style{st}: 马身无法解码（{ln[st]}）");
                            ((JObject)b[st.ToString()]!)[id] = lv;
                        }
                        if (sc[st].Length > 0)
                        {
                            if (!TryN36(sc[st], 10, out var sv))
                                throw new InvalidOperationException($"{cid}/{id}/style{st}: 评分无法解码（{sc[st]}）");
                            ((JObject)s[st.ToString()]!)[id] = sv;
                        }
                    }

                    if (rg.Length == 0)
                        continue;
                    var parts = rg.Split(',');
                    if (parts.Length != 4)
                        throw new InvalidOperationException($"{cid}/{id}: 浮动列数不是 4");
                    for (int st = 0; st < 4; st++)
                    {
                        if (parts[st].Length == 0)
                            continue;
                        var lh = parts[st].Split(':');
                        if (lh.Length != 2 || !TryN36(lh[0], 100, out var lo) || !TryN36(lh[1], 100, out var hi))
                            throw new InvalidOperationException($"{cid}/{id}/style{st}: 浮动无法解码（{parts[st]}）");
                        ((JObject)g[st.ToString()]!)[id] = new JArray(lo, hi);
                    }
                }

                if (simBody is not null)
                {
                    b = simBody["body"]?[cid] as JObject ?? throw new InvalidDataException($"模拟器缺少 {cid} 马身");
                    g = simBody["range"]?[cid] as JObject ?? throw new InvalidDataException($"模拟器缺少 {cid} 浮动区间");
                }
                body[cid] = b;
                score[cid] = s;
                range[cid] = g;
            }

            if (simBody is not null)
                skillCount = (int?)simBody["meta"]?["skills"] ?? throw new InvalidDataException("模拟器缺少技能总数");

            var engineHash = "sha256:" + Sha256Hex(simBody?.ToString(Formatting.None)
                ?? string.Join("\n", availCids.Select(c => raws[c])))[..32];

            var meta = new JObject
            {
                ["schema"] = 1,
                ["kind"] = "skill_champion_meeting",
                ["sourceVersion"] = version,
                ["engineHash"] = engineHash,
                ["fetchedAt"] = fetchedAt,
                ["sourceUrls"] = new JArray(availCids.Select(c => (JToken)(BaseUrl + "db/" + c + ".js"))),
                ["courses"] = new JArray(availCids),
                ["missing"] = new JArray(missing),
                ["styles"] = new JArray(Styles),
                ["skillCount"] = skillCount,
                ["bodySource"] = source,
                ["panel"] = new JObject
                {
                    ["sp"] = 2200, ["po"] = 1700, ["gu"] = 1200, ["wi"] = 1600, ["st"] = "perCourse"
                },
                ["fixes"] = new JObject
                {
                    ["going"] = "良", ["mood"] = 0, ["moodLabel"] = "绝好调", ["dist"] = "S", ["grd"] = "A",
                    ["corr"] = "max", ["pdm"] = true, ["pdmRel"] = true, ["env"] = false, ["green"] = 0, ["gsk"] = false
                },
                ["unit"] = new JObject
                {
                    ["body"] = "马身", ["score"] = "站点评分", ["range"] = "马身浮动 [下限,上限]"
                },
                ["tiers"] = new JObject
                {
                    ["upcoming"] = new JArray(upCids),
                    ["g1"] = new JArray(g1Cids.Where(c => !upCids.Contains(c)))
                },
                ["encoding"] = "36进制：评分/10，马身/100，空串=NaN",
                ["zeroMeans"] = "该跑法下技能无收益或开不出来（站点口径）",
                ["note"] = "只含马身收益，覆盖当期大赛与往期大赛(G1)；不含竞技场；key 缺失=站点该赛道无此技能数据"
            };

            return new JObject
            {
                ["meta"] = meta,
                ["courses"] = new JArray(((JArray)courses).Where(c => availCids.Contains((string)c[0]!)).Select(c => c.DeepClone())),
                ["body"] = body,
                ["score"] = score,
                ["range"] = range
            };
        }

        static JObject NewStyleSlots()
        {
            var o = new JObject();
            for (int st = 0; st < 4; st++)
                o[st.ToString()] = new JObject();
            return o;
        }

        // ---------- 落盘与自检 ----------

        static byte[] EncodeBr(JToken token)
            => CompressBrotli(Encoding.UTF8.GetBytes(token.ToString(Formatting.None)));

        static byte[] CompressBrotli(byte[] input)
        {
            var buffer = new byte[BrotliEncoder.GetMaxCompressedLength(input.Length)];
            if (BrotliEncoder.TryCompress(input, buffer, out var written, 11, 22))
                return buffer[..written];
            return Brotli.Compress(input);
        }

        static JToken ReadBr(byte[] bytes)
            => JToken.Parse(Encoding.UTF8.GetString(Brotli.Decompress(bytes)));

        void SelfCheck(List<string> cfCids, int seasonCount)
        {
            var cf = ReadBr(CourseFactor);
            var per = (JObject)cf["per"]!;
            if (per.Count == 0 || per.Count != cfCids.Count)
                throw new InvalidDataException($"自检失败：per 数量 {per.Count}，期望 {cfCids.Count}");
            var skills = (JArray)cf["skills"]!;
            var skillIds = skills.Select(x => (int)x[0]!).ToHashSet();
            if (skillIds.Count == 0 || skillIds.Count != skills.Count)
                throw new InvalidDataException("档位表技能 ID 为空或不唯一");
            var length = skills.Count * Styles.Length;
            foreach (var cid in cfCids)
                if (((string?)per[cid]!["t"])?.Length != length)
                    throw new InvalidDataException($"自检失败：{cid} 的 per.t 长度应为 {length}");

            // 赛季必须落进档位包，且至少一个季节技能能在档位技能表里找到
            var seasons = cf["seasons"] as JObject
                ?? throw new InvalidOperationException("自检失败：skill_course_factor 缺少 seasons");
            if (seasons.Count != seasonCount)
                throw new InvalidOperationException($"自检失败：seasons 数量 {seasons.Count} != {seasonCount}");
            var inTable = seasons.Properties().Count(p => int.TryParse(p.Name, out var sid) && skillIds.Contains(sid));
            if (inTable == 0)
                throw new InvalidOperationException("自检失败：seasons 里没有一个季节技能落在档位技能表内");

            var cm = ReadBr(ChampionMeeting);
            var body = (JObject)cm["body"]!;
            var bodyCids = body.Properties().Select(p => p.Name).ToList();
            if (bodyCids.Count == 0)
                throw new InvalidOperationException("自检失败：马身包没有赛道");
            // 赛道与跑法会过滤不适用的技能，不使用固定的技能数量。
            foreach (var cid in bodyCids)
                for (int st = 0; st < 4; st++)
                {
                    var slot = body[cid]![st.ToString()] as JObject;
                    if (slot is null || slot.Count == 0)
                        throw new InvalidOperationException($"自检失败：{cid}/style{st} 马身数据不足（{slot?.Count ?? 0}）");
                    if (cm["range"]?[cid]?[st.ToString()] is not JObject ranges)
                        throw new InvalidDataException($"自检失败：{cid}/style{st} 缺少浮动区间");
                    foreach (var r in ranges.Properties())
                        if (r.Value is not JArray pair || pair.Count != 2 || (double)pair[0]! > (double)pair[1]!)
                            throw new InvalidDataException($"自检失败：{cid}/style{st}/{r.Name} 浮动区间无效");
                }
        }

        static string Sha256Hex(string text)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }
}
