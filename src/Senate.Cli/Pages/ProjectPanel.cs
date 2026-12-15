using SCP.Core.Gui;
using Senate.Core;

namespace Senate.Cli.Pages;

// The task and Skill pages share the same preview/apply flow and registry.
internal sealed class ProjectPanel
{
    SenateProjects Store => new(ServerDelegateCmd.RepoRootProvider!());
    List<SenateProject>? rows;
    readonly Dictionary<string, string> labels = new();
    string message = "", path = "", alias = "", selected = "";
    Func<bool, string>? pending;
    bool includeArchived;
    string[] candidates = [];

    void Refresh()
    {
        rows = null;
        labels.Clear();
        pending = null;
    }

    void Preview(Func<bool, string> action)
    {
        pending = null;
        message = action(false);
        if (message != "無需變更") pending = action;
    }

    public bool SkillPage(SCP_Ui g)
    {
        using (g.Row())
        {
            if (g.Button("共用技能", "project/core")) { selected = ""; Refresh(); }
            if (g.Button("專案技能", "project/linked")) { selected = "projects"; Refresh(); }
        }
        if (selected == "") return false;
        Draw(g, true);
        return true;
    }

    public void Draw(SCP_Ui g, bool skills = false, Action<SenateProject>? taskActions = null)
    {
        try
        {
            var store = Store;
            var entries = new ProjectEntries(store);
            using (g.Row())
            {
                if (g.Button("重新整理", "projects/reload")) { Refresh(); message = ""; }
                if (g.Button(includeArchived ? "隱藏封存" : "顯示封存", "projects/archive")) includeArchived = !includeArchived;
            }
            if (pending != null)
            {
                g.Title("預覽變更");
                foreach (var line in message.Split('\n')) g.Note(line);
                using (g.Row())
                {
                    if (g.Button("確認套用", "projects/apply"))
                    {
                        var run = pending;
                        Refresh();
                        if (run(false) != message) throw new IOException("內容已變更，請重新預覽");
                        message = "完成 · " + run(true);
                    }
                    if (g.Button("取消", "projects/cancel")) { pending = null; message = ""; }
                }
                return;
            }
            if (message != "") foreach (var line in message.Split('\n')) g.Note(line);
            if (!skills)
            {
                path = g.TextField("專案根目錄或掃描位置", path, "projects/path").Trim();
                alias = g.TextField("任務專案名（留空沿用設定）", alias, "projects/name").Trim();
                using (g.Row())
                {
                    if (g.Button("連結專案", "projects/link")) Preview(a => store.Change("link", alias, path, "", a));
                    if (g.Button("初始化專案", "projects/init")) Preview(a => store.Change("init", alias, path, "", a));
                    if (g.Button("掃描下一層", "projects/scan"))
                        candidates = Directory.GetDirectories(path).Where(d => File.Exists(Path.Combine(d, ".senate", "project.json"))).ToArray();
                }
                foreach (string d in candidates)
                    if (g.Button("連結 " + d, "projects/candidate/" + d)) Preview(a => store.Change("link", alias, d, "", a));
            }
            rows ??= store.All();
            string agent = skills ? g.Dropdown("安裝目標", new[] { "all", "codex", "claude", "antigravity" }, "all", "projects/target") : "all";
            foreach (var p in rows)
            {
                if (!includeArchived && p.State == "archived") continue;
                using var scope = g.IdScope("project/" + p.Name);
                using var box = g.Box(p.Name + " · " + (p.State switch { "reference" => "參考用", "archived" => "已封存", _ => "開發中" }));
                g.Note(p.Description + "  " + p.Root);
                if (p.Error != "") g.Note(p.Error);
                if (!skills)
                {
                    taskActions?.Invoke(p);
                    g.Note("文件 " + p.Docs + " · " + p.Names.Count + " 個 Skills");
                    using (g.Row())
                    {
                        foreach (var (key, title) in new[] { ("active", "開發中"), ("reference", "參考用"), ("archived", "封存") })
                            if (p.State != key && g.Button(title, "state/" + key)) Preview(a => store.Change("state", p.Name, "", key, a));
                        if (g.Button("重新定位到上方路徑", "move")) Preview(a => store.Change("move", p.Name, path, "", a));
                        if (g.Button("解除連結", "unlink")) Preview(a => store.Change("unlink", p.Name, "", "", a));
                    }
                    if (p.Skills != "" && g.Button("檢查文件引用", "check"))
                        message = string.Join("\n", SCP.Core.Cmd.SCP_CmdRegistry.Dispatch("project", new Dictionary<string, string>() { ["op"] = "check", ["project"] = p.Name }).Lines);
                    continue;
                }
                if (p.Skills == "") { g.Note("舊版連結，尚未初始化專案技能"); continue; }
                g.Note(p.Skills);
                if (g.Button("檢查文件引用", "verify"))
                    message = string.Join("\n", SCP.Core.Cmd.SCP_CmdRegistry.Dispatch("project", new Dictionary<string, string>() { ["op"] = "check", ["project"] = p.Name }).Lines);
                void ActionButton(string label, string mode, string skill = "")
                {
                    if (g.Button(label, mode + "/" + skill)) Preview(a => entries.Update(SenateProjects.Find(store.All(), p.Name), mode, skill, agent, a));
                }
                using (g.Row())
                {
                    if (p.State == "active") { ActionButton("完整安裝", "full"); ActionButton("精簡入口", "compact"); }
                    ActionButton("全部解除安裝", "none");
                }
                foreach (string n in p.Names.Prepend(p.Compact))
                {
                    string key = p.Id + "/" + n;
                    if (!labels.TryGetValue(key, out var text))
                        labels[key] = text = n + " · " + entries.Status(p, n) + "\n" + (n == p.Compact ? "精簡入口" : ProjectEntries.Description(p, n));
                    g.Note(text);
                    using (g.Row())
                    {
                        if (p.State == "active") ActionButton("安裝／更新", "sync", n);
                        ActionButton("解除安裝", "remove", n);
                    }
                }
            }
        }
        catch (Exception e) { pending = null; message = e.Message; g.Note(message); }
    }
}
