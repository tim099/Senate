using SCP.Core.Cmd;
using SCP.Core.Skills;

namespace Senate.Core;

public sealed class Cmd_Project : SCP_Cmd
{
    public override string Name => "project";
    public override string Category => SCP_CmdCategory.Task;
    public override string Summary => "連結專案、切換狀態、查詢與管理本機 Skill 入口";
    public override string Example => "senate cmd project --arg op=skills --arg project=Blocksail";
    public override IReadOnlyList<SCP_CmdArgSpec> ArgSpecs => new SCP_CmdArgSpec[] {
        new("op","操作",iDefault:"list",iChoices:["list","scan","init","link","move","state","unlink","skills","check","install"]),
        new("project","名稱或 id",iDefault:""),
        new("path","專案根或掃描的父目錄",iDefault:""),
        new("state","專案狀態",iDefault:"active",iChoices:["active","reference","archived"]),
        new("mode","完整、精簡、僅登錄",iDefault:"compact",iChoices:["full","compact","none"]),
        new("agent","安裝目標",iDefault:"all",iChoices:["all","codex","claude","antigravity"]),
        new("confirm","1 執行寫入",iDefault:"0",iChoices:["0","1"]) };

    public override SCP_CmdResult Execute(SCP_CmdArgs args)
    {
        try
        {
            var store = new SenateProjects(ServerDelegateCmd.RepoRootProvider!());
            var entries = new ProjectEntries(store);
            var op = args.Get("op");
            var name = args.Get("project").Trim();
            var path = args.Get("path").Trim();
            bool apply = args.Get("confirm") == "1";
            var result = SCP_CmdResult.Success();
            var rows = store.All();
            if (op == "list")
            {
                foreach (var p in rows)
                    result.Lines.Add($"{p.Name} [{p.State}] {p.Root} · {p.Names.Count} Skills {p.Error}");
            }
            else if (op == "scan")
            {
                foreach (var d in Directory.EnumerateDirectories(path))
                    if (File.Exists(Path.Combine(d, ".senate", "project.json"))) result.Lines.Add(d);
            }
            else if (op is "skills" or "check")
            {
                var p = SenateProjects.Find(rows, name);
                if (p.Error != "") throw new InvalidDataException(p.Error);
                foreach (var n in p.Names)
                {
                    if (op == "check")
                    {
                        entries.Source(n);
                        if (!SCP_SkillContent.TryCompose(p.Skills, n, out _, out var errors, out _, p.Documents))
                            throw new InvalidDataException(n + " " + string.Join("；", errors));
                    }
                    result.Lines.Add(n + " · " + ProjectEntries.Description(p, n));
                }
                result.AddValue("skill_count", p.Names.Count.ToString());
            }
            else
            {
                if (!apply) result.Lines.Add("預覽，確認後加 --arg confirm=1");
                result.Lines.Add(op == "install"
                    ? entries.Update(SenateProjects.Find(rows, name), args.Get("mode"), "", args.Get("agent"), apply)
                    : store.Change(op, name, path, args.Get("state"), apply));
            }
            return result;
        }
        catch (Exception e) { return SCP_CmdResult.Fail(2, e.Message); }
    }

    public static SCP_CmdResult? Skill(SenateProjects store, SCP_CmdArgs args)
    {
        try
        {
            string name = args.Get("name").Trim(), op = args.Get("op");
            if (name == "") return null;
            var entries = new ProjectEntries(store);
            var p = entries.Source(name);
            if (p == null) return null;
            if (op == "show") return SCP_Cmd_Skill.Show(new SCP_SkillRoots(p.Skills, store.Host), name, p.Documents);
            if (op == "status") return SCP_CmdResult.Success(entries.Status(p, name));
            if (op is "sync" or "remove")
            {
                bool apply = args.Get("confirm") == "1";
                return SCP_CmdResult.Success((apply ? "" : "預覽\n") + entries.Update(p, op, name, args.Get("agent"), apply));
            }
            return null;
        }
        catch (Exception e) { return SCP_CmdResult.Fail(2, e.Message); }
    }
}
