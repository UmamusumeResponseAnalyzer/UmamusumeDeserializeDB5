using UmamusumeResponseAnalyzer.Entities;

namespace UmamusumeDeserializeDB5.Generator
{
    internal class CardName : GeneratorBase
    {
        // 与 correctedEventNames.txt 同目录，CSV 格式：每行 "角色id,简写"
        const string NicknamesPath = "../../nicknames.txt";

        public void Generate()
        {
            var list = new List<BaseName>();
            list.Add(new(101, "駿川たづな"));
            list.Add(new(102, "秋川理事長"));
            list.Add(new(103, "乙名史記者"));
            list.Add(new(104, "桐生院葵"));
            list.Add(new(106, "樫本理子"));
            list.Add(new(108, "ライトハロー"));
            list.Add(new(111, "都留岐涼花"));

            list.AddRange(Data.JP.TextData.Where(x => x.id == 170).Select(x => new BaseName(x.index, x.text)));
            list.AddRange(Data.JP.SupportCardData.Select(x => new SupportCardName(x.id, Data.JP.TextData.First(y => y.category == 76 && y.index == x.id).text, x.command_id, x.chara_id)));
            list.AddRange(Data.JP.TextData.Where(x => x.id == 5).Select(x => new UmaName(x.index, x.text)));

            var nicknames = LoadNicknames();

            foreach (var i in list)
            {
                if (i is UmaName un)
                {
                    un.Nickname = InShort(un.CharaId);
                }
                else if (i is SupportCardName scn)
                {
                    scn.Nickname = InShort(scn.CharaId);
                }
                else if (i is BaseName bn)
                {
                    bn.Nickname = InShort(bn.Id);
                }

                string InShort(long id)
                {
                    if (nicknames.TryGetValue(id, out var shortName) && !string.IsNullOrWhiteSpace(shortName))
                    {
                        return shortName;
                    }
                    throw new InvalidOperationException(BuildMissingNicknameReport(id));
                }
            }

            Save("names", list, true);
        }

        Dictionary<long, string> LoadNicknames()
        {
            var map = new Dictionary<long, string>();
            if (!File.Exists(NicknamesPath))
            {
                throw new FileNotFoundException(
                    $"缺少短名字表 {Path.GetFullPath(NicknamesPath)}（应与 correctedEventNames.txt 放在同一目录）");
            }

            var badLines = new List<string>();
            foreach (var line in File.ReadAllLines(NicknamesPath))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                var parts = line.Split(',');
                if (parts.Length != 2 || !long.TryParse(parts[0].Trim(), out var id) || string.IsNullOrWhiteSpace(parts[1]))
                {
                    badLines.Add(line);
                    continue;
                }
                map[id] = parts[1].Trim();
            }

            if (badLines.Count > 0)
            {
                throw new InvalidOperationException(
                    $"{Path.GetFullPath(NicknamesPath)} 有 {badLines.Count} 行格式不对（应为 \"角色id,简写\"）：\n  " +
                    string.Join("\n  ", badLines.Take(5)));
            }
            return map;
        }

        // 短名字缺失时，从 master.mdb 的 text_data 里找出完整日文名，方便直接补 txt
        string BuildMissingNicknameReport(long id)
        {
            var fullName = LookupFullName(id, out var source);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"短名字缺失：id={id}");
            if (fullName != null)
            {
                sb.AppendLine($"  master.mdb 日文全名: {fullName}（text_data id={source}，index={id}）");
                sb.AppendLine($"  修复方式: 在 {Path.GetFullPath(NicknamesPath)} 追加一行 \"{id},简写\" 后重跑。");
            }
            else
            {
                sb.AppendLine("  master.mdb 里也查不到该 id：已尝试 text_data id=5（马娘）与 id=170（NPC），以及 9001-9099 → 101-199 的映射。");
                sb.AppendLine($"  修复方式: 确认 id={id} 是否为新角色；确认后在 {Path.GetFullPath(NicknamesPath)} 追加一行 \"{id},简写\"。");
            }
            return sb.ToString();
        }

        string? LookupFullName(long id, out string source)
        {
            var uma = Data.JP.TextData.FirstOrDefault(x => x.id == 5 && x.index == id);
            if (uma != null)
            {
                source = "5";
                return uma.text;
            }

            // 9001-9099 这类 NPC id 在 text_data 里是 101-199
            if (id is >= 9001 and <= 9099)
            {
                var mapped = id - 9000 + 100;
                var npc = Data.JP.TextData.FirstOrDefault(x => x.id == 170 && x.index == mapped);
                if (npc != null)
                {
                    source = $"170（index {mapped}）";
                    return npc.text;
                }
            }

            var direct = Data.JP.TextData.FirstOrDefault(x => x.id == 170 && x.index == id);
            if (direct != null)
            {
                source = "170";
                return direct.text;
            }

            source = string.Empty;
            return null;
        }
    }
}

namespace UmamusumeResponseAnalyzer.Entities
{
    public class BaseName
    {
        public long Id { get; set; }
        public string Name { get; set; }
        public string Nickname { get; set; } = string.Empty;

        public BaseName(long id, string name)
        {
            Id = id;
            Name = name;
        }
    }
    public class SupportCardName : BaseName
    {
        public long CharaId { get; set; }
        public long Type { get; set; }

        public SupportCardName(long id, string name, long type, long charaId) : base(id, name)
        {
            Type = type;
            CharaId = charaId;
        }
    }
    public class UmaName : BaseName
    {
        public long CharaId { get; set; }
        public UmaName(long id, string name) : base(id, name)
        {
            CharaId = long.Parse(id.ToString()[0] == '9' ? id.ToString()[1..5] : id.ToString()[..4]);
        }
    }
}
