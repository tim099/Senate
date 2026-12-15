using System.Text.Json;
using System.Text.RegularExpressions;
using SCP.Core.Cmd;
using SCP.Core.Docs;
using SCP.Core.Paths;
using SCP.Core.Skills;

namespace Senate.Core;

public sealed record ProjectManifest(int SchemaVersion = 1, string Id = "", string Name = "",
    string Description = "", string Docs = "docs", string Skills = ".senate/skills");

public sealed record SenateProject(LinkedProjectSettings Local, string Id, string Name, string Description,
    string Docs, string Skills, string Error = "")
{
    public string Root => Local.Path;
    public string State => Local.State;
    public string Compact => "scp-" + Id;
    public List<string> Names => SCP_SkillSource.Discover(Skills);
    public SCP_DocRoot[] Documents => new[] { new SCP_DocRoot(Id, Docs) };
    public SCP_ProjectLink Link => new(Name, Root, Docs) { State = State, Skills = Skills };
}

public sealed class SenateProjects(string host)
{
    public string Host => host;
    public string Core => Path.Combine(host, "SCP_Core", "Skills~");
    string Config => SenateConfig.DefaultPath(host);
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    static readonly object Gate = new();
    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    static string Manifest(string path) => Path.Combine(path, ".senate", "project.json");
    static string Under(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new InvalidDataException("文件及技能必須使用相對路徑");
        string path = Path.GetFullPath(relative, root);
        string rel = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(rel) || rel == ".." || rel.StartsWith(".." + Path.DirectorySeparatorChar))
            throw new InvalidDataException("路徑超出專案根目錄");
        return path.Replace('\\', '/');
    }

    static SenateProject Read(LinkedProjectSettings local)
    {
        string file = Manifest(local.Path);
        if (!File.Exists(file))
            return new(local, local.Id.Length > 0 ? local.Id : local.Name.ToLowerInvariant(), local.Name,
                "", local.DocsAbsolute(), "", local.Id.Length > 0 ? "找不到 project.json" : "");
        var m = JsonSerializer.Deserialize<ProjectManifest>(File.ReadAllText(file), Json)
            ?? throw new InvalidDataException("空白 project.json");
        if (m.SchemaVersion != 1 || !Regex.IsMatch(m.Id, @"^[a-z][a-z0-9-]*\z") ||
            m.Id is "senate" or "scp-core" or "all" or "none" || string.IsNullOrWhiteSpace(m.Name) ||
            m.Name.Trim() != m.Name || m.Name.ToLowerInvariant() is "all" or "none" or "全部" or "未分類" ||
            m.Name.Any(char.IsControl))
            throw new InvalidDataException("請檢查 schemaVersion、id（小寫英文、數字、連字號）及 name");
        if (local.Id.Length > 0 && !Same(m.Id, local.Id)) throw new InvalidDataException("專案 ID 與登錄不符");
        return new(local, m.Id, local.Name.Length > 0 ? local.Name : m.Name, m.Description,
            Under(local.Path, m.Docs), Under(local.Path, m.Skills));
    }

    static List<SenateProject> Resolve(SenateConfig cfg)
    {
        var rows = new List<SenateProject>();
        foreach (var p in cfg.LinkedProjects)
        {
            if (string.IsNullOrWhiteSpace(p.Path)) continue;
            try { rows.Add(Read(p)); }
            catch (Exception e) { rows.Add(new(p, p.Id, p.Name, "", "", "", e.Message)); }
        }
        return rows;
    }
    public List<SenateProject> All() => Resolve(SenateConfig.Load(Config) ?? new SenateConfig());
    public static SenateProject Find(List<SenateProject> rows, string name) =>
        rows.SingleOrDefault(p => Same(p.Name, name) || Same(p.Id, name)) ?? throw new InvalidDataException("未連結專案 " + name);

    public string Change(string op, string name, string path, string state, bool apply)
    {
        lock (Gate)
        {
            string? before = File.Exists(Config) ? File.ReadAllText(Config) : null;
            var cfg = SenateConfig.Load(Config) ?? new SenateConfig();
            var rows = Resolve(cfg);
            string report;
            if (op is "link" or "init" or "move")
            {
                if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path))
                    throw new InvalidDataException("請指定存在的絕對路徑");
                path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).Replace('\\', '/');
                string file = Manifest(path);
                if (op == "init")
                {
                    if (File.Exists(file)) throw new InvalidDataException("設定已存在，不覆寫");
                    if (name.Length == 0) name = Path.GetFileName(path);
                    var id = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
                    if (!Regex.IsMatch(id, "^[a-z][a-z0-9-]*$") || id is "all" or "none" or "senate" or "scp-core")
                        throw new InvalidDataException("請提供英文專案名");
                    if (apply)
                    {
                        Directory.CreateDirectory(Under(path, ".senate/skills"));
                        Directory.CreateDirectory(Under(path, "docs"));
                        using var stream = File.Open(file, FileMode.CreateNew, FileAccess.Write);
                        JsonSerializer.Serialize(stream, new ProjectManifest(Id: id, Name: name), Json);
                    }
                    return "初始化 " + file + "，完成後請連結專案";
                }
                if (!File.Exists(file)) throw new InvalidDataException("找不到 " + file);
                if (name.Length > 0 && (name.ToLowerInvariant() is "all" or "none" or "全部" or "未分類" || name.Any(char.IsControl)))
                    throw new InvalidDataException("無效的任務專案名稱");
                var old = op == "move" ? Find(rows, name) : null;
                var local = new LinkedProjectSettings { Path = path, Id = old?.Id ?? "", Name = old?.Name ?? name };
                var p = Read(local);
                if (rows.Any(x => x != old && (Same(x.Id, p.Id) || Same(x.Name, p.Name) || Same(x.Id, p.Name) || Same(x.Name, p.Id) ||
                    Same(Path.GetFullPath(x.Root).TrimEnd('\\', '/'), Path.GetFullPath(path)))))
                    throw new InvalidDataException("專案名稱、ID 或路徑已登錄");
                var target = old?.Local ?? local;
                target.Path = path; target.Id = p.Id; target.Name = p.Name;
                if (old == null) cfg.LinkedProjects.Add(target);
                report = $"{p.Name} · {path} · 文件 {p.Docs} · {p.Names.Count} Skills";
            }
            else
            {
                var p = Find(rows, name);
                if (op != "unlink" && state is not ("active" or "reference" or "archived"))
                    throw new InvalidDataException("狀態應為 active / reference / archived");
                report = p.Name + " → " + (op == "unlink" ? "解除連結" : state);
                if (op == "unlink" || state != "active")
                    report += "\n" + new ProjectEntries(this).Update(p, "none", "", "all", apply);
                if (op == "unlink") cfg.LinkedProjects.Remove(p.Local);
                else p.Local.State = state;
            }
            if (apply)
            {
                var temp = Config + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    cfg.Save(temp);
                    if (before != (File.Exists(Config) ? File.ReadAllText(Config) : null))
                        throw new IOException("本機設定已更動，請重新整理");
                    File.Move(temp, Config, true);
                }
                finally { File.Delete(temp); }
            }
            return report;
        }
    }
}
