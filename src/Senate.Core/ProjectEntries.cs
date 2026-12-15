using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using SCP.Core.Skills;

namespace Senate.Core;

// Ownership and the previous digest are local to each installed entry.
// Never remove or mirror an arbitrary folder from a linked repository.
public sealed class ProjectEntries(SenateProjects store)
{
    const string LocalIgnore = "/SKILL.md\n/.senate-project\n/.gitignore\n";
    const string Marker = ".senate-project";
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    static string FileName(string dir) => Path.Combine(dir, "SKILL.md");
    static string Owner(string dir) => Path.Combine(dir, Marker);
    static void CheckPath(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("入口是連結，略過 " + path);
    }
    static string[] Stamp(string dir) => File.Exists(Owner(dir)) ? File.ReadAllLines(Owner(dir)) : [];
    public static string Description(SenateProject p, string name)
    {
        var text = File.ReadAllText(FileName(Path.Combine(p.Skills, name)));
        var line = Regex.Match(text, @"(?m)^description:\s*[|>]?\s*([^\r\n]+)").Groups[1].Value.Trim();
        return line.Split("內容由")[0].Trim();
    }

    public SenateProject? Source(string name)
    {
        var hits = store.All().Where(p => p.Skills.Length > 0 && p.Names.Contains(name, StringComparer.OrdinalIgnoreCase)).ToList();
        if (hits.Count > 1 || hits.Count == 1 && (Directory.Exists(Path.Combine(store.Core, name)) ||
            store.All().Any(x => x.Compact == name))) throw new InvalidDataException("Skill 名稱衝突：" + name);
        return hits.SingleOrDefault();
    }

    byte[] Render(SenateProject p, string name, SCP_SkillTarget t, bool validate = true)
    {
        if (!Regex.IsMatch(name, @"^scp-[a-z0-9-]+\z")) throw new InvalidDataException("無效名稱 " + name);
        if (name == p.Compact)
        {
            if (validate && (Directory.Exists(Path.Combine(store.Core, name)) || store.All().Any(x => x.Names.Contains(name))))
                throw new InvalidDataException("精簡入口撞名 " + name);
            var text = $"---\nname: {name}\ndescription: |\n  {p.Name} 專案。用任務內容選擇需要的 Skill。\n---\n\n" +
                $"先執行 senate cmd project --arg op=skills --arg project={p.Id}，只對相關項目執行 senate cmd skill --arg op=show --arg name=<名稱>。讀取失敗請回報。\n";
            return SCP_SkillEntry.SkillFileBytes(Encoding.UTF8.GetBytes(text), name, false, t.Id == "antigravity");
        }
        if (validate && Source(name)?.Id != p.Id) throw new InvalidDataException("找不到來源 " + name);
        var data = File.ReadAllBytes(FileName(Path.Combine(p.Skills, name)));
        if (!Regex.IsMatch(Encoding.UTF8.GetString(data), @"(?m)^name:[ \t]*" + Regex.Escape(name) + @"[ \t]*\r?$"))
            throw new InvalidDataException("Skill 的 name 必須符合目錄名稱：" + name);
        if (validate && !SCP_SkillContent.TryCompose(p.Skills, name, out _, out var errors, out _, p.Documents))
            throw new InvalidDataException(name + "：" + string.Join("；", errors));
        return SCP_SkillEntry.SkillFileBytes(data, name, true, t.Id == "antigravity");
    }

    public string Update(SenateProject p, string mode, string only, string agent, bool apply)
    {
        if (mode is not ("full" or "compact" or "none" or "sync" or "remove"))
            throw new InvalidDataException("不支援的安裝模式");
        bool install = mode is "full" or "compact" or "sync";
        if (install && (p.State != "active" || p.Error != "" || !Directory.Exists(p.Skills)))
            throw new InvalidDataException("需啟用專案並確認技能目錄存在");
        if (mode is "sync" or "remove" && !Regex.IsMatch(only, @"^scp-[a-z0-9-]+\z"))
            throw new InvalidDataException("請指定有效的 Skill 名稱");
        if (mode == "remove" && only != p.Compact && !p.Names.Contains(only) && !SCP_SkillTarget.All.Any(t => Stamp(t.SkillDir(store.Host, only)).FirstOrDefault() == p.Id))
            throw new InvalidDataException("找不到入口 " + only);
        var actions = new List<Action>();
        var report = new List<string>();
        foreach (var t in SCP_SkillTarget.All.Where(t => agent == "all" || t.Id == agent))
        {
            var root = t.SkillsDir(store.Host);
            CheckPath(Path.GetDirectoryName(root)!);
            CheckPath(root);
            var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(root))
                foreach (var dir in Directory.EnumerateDirectories(root))
                    if (Stamp(dir).FirstOrDefault() == p.Id) owned.Add(Path.GetFileName(dir));
            var wanted = mode switch
            {
                "compact" => new List<string> { p.Compact },
                "full" => p.Names,
                "sync" => new List<string> { only },
                _ => new List<string>()
            };
            if (mode is "sync" or "remove") owned.IntersectWith(new[] { only });
            if (mode == "full" && wanted.Count == 0) throw new InvalidDataException("沒有可安裝的 Skill");
            foreach (string n in owned.Union(wanted).Order())
            {
                if (!Regex.IsMatch(n, @"^scp-[a-z0-9-]+\z")) throw new InvalidDataException("無效入口名稱 " + n);
                var dir = t.SkillDir(store.Host, n);
                var file = FileName(dir);
                CheckPath(dir); CheckPath(file); CheckPath(Owner(dir));
                var ignore = Path.Combine(dir, ".gitignore");
                CheckPath(ignore);
                var stamp = Stamp(dir);
                bool exists = Directory.Exists(dir);
                if (exists && (stamp.Length != 2 || stamp[0] != p.Id || !File.Exists(file) ||
                    stamp[1] != Hash(File.ReadAllBytes(file)) || !File.Exists(ignore) || File.ReadAllText(ignore) != LocalIgnore || Directory.EnumerateFileSystemEntries(dir).Count() != 3))
                    throw new IOException("入口非本專案管理或已手動修改，保留原檔：" + dir);
                byte[]? bytes = wanted.Contains(n) ? Render(p, n, t) : null;
                if (bytes != null && exists && Hash(bytes) == stamp[1]) continue;
                report.Add($"{t.Id} · {(bytes == null ? "移除" : exists ? "更新" : "安裝")} {n}");
                actions.Add(() =>
                {
                    if (bytes == null)
                    {
                        File.Delete(file); File.Delete(Owner(dir)); File.Delete(ignore); Directory.Delete(dir);
                        return;
                    }
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(ignore, LocalIgnore);
                    File.WriteAllBytes(file, bytes);
                    File.WriteAllLines(Owner(dir), [p.Id, Hash(bytes)]);
                });
            }
        }
        if (apply) foreach (var action in actions) action();
        return report.Count == 0 ? "無需變更" : string.Join("\n", report);
    }

    public string Status(SenateProject p, string name) => string.Join("  ", SCP_SkillTarget.All.Select(t =>
    {
        string dir = t.SkillDir(store.Host, name);
        var stamp = Stamp(dir);
        string state = !Directory.Exists(dir) ? "—" : stamp.Length != 2 || stamp[0] != p.Id ? "衝突" :
            !File.Exists(FileName(dir)) || Hash(File.ReadAllBytes(FileName(dir))) != stamp[1] ? "手改" :
            Hash(Render(p, name, t, false)) != stamp[1] ? "需更新" : "已裝";
        return t.Id + " " + state;
    }));
}
