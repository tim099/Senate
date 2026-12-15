using Senate.Core;
using SCP.Core.Cmd;
using SCP.Core.Skills;

namespace Senate.Cli;

public static partial class SelfTest
{
    static CheckRow ProjectLifecycle()
    {
        const string title = "專案技能生命週期";
        string tmp = Directory.CreateTempSubdirectory("senate-project-").FullName;
        try
        {
            var store = new SenateProjects(tmp);
            var entries = new ProjectEntries(store);
            string path = Directory.CreateDirectory(Path.Combine(tmp, "Ocean")).FullName;
            void Check(bool ok, string step) { if (!ok) throw new Exception(step); }
            store.Change("init", "", path, "", true);
            store.Change("link", "", path, "", false);
            Check(store.All().Count == 0, "預覽寫入設定");
            store.Change("link", "", path, "", true);
            var p = store.All().Single();
            const string name = "scp-ocean-ui";
            string src = Directory.CreateDirectory(Path.Combine(p.Skills, name)).FullName;
            File.WriteAllText(Path.Combine(src, "SKILL.md"), "---\nname: scp-ocean-ui\ndescription: |\n  操作\ndocs:\n  - Intro\n---\n");
            File.WriteAllText(Path.Combine(p.Docs, "Intro.md"), "# Ocean\n");
            string FileAt(string skill) => Path.Combine(SCP_SkillTarget.Codex.SkillDir(tmp, skill), "SKILL.md");
            entries.Update(p, "full", "", "all", false);
            Check(!File.Exists(FileAt(name)), "預覽寫入入口");
            entries.Update(p, "full", "", "all", true);
            Check(File.ReadAllText(FileAt(name)).Contains("op=show"), "完整安裝");
            string old = File.ReadAllText(FileAt(name));
            File.AppendAllText(FileAt(name), "manual");
            try { store.Change("state", "ocean", "", "archived", true); throw new Exception("未保護手改"); }
            catch (IOException) { }
            Check(store.All().Single().State == "active" && File.Exists(FileAt(name)), "手改阻擋封存");
            File.WriteAllText(FileAt(name), old);
            entries.Update(p, "compact", "", "all", true);
            Check(!File.Exists(FileAt(name)) && File.ReadAllText(FileAt(p.Compact)).Contains("op=skills"), "精簡入口");
            store.Change("state", "ocean", "", "archived", true);
            Check(!File.Exists(FileAt(p.Compact)) && store.All().Single().State == "archived", "封存");
            Check(SCP_Cmd_Skill.Show(new(p.Skills, tmp), name, p.Documents).Ok, "指定讀取封存文件");
            store.Change("state", "ocean", "", "active", true);
            entries.Update(store.All().Single(), "sync", name, "codex", true);
            Check(File.Exists(FileAt(name)) && !File.Exists(Path.Combine(SCP_SkillTarget.Claude.SkillDir(tmp, name), "SKILL.md")), "單一平台");
            store.Change("unlink", "ocean", "", "", true);
            Check(store.All().Count == 0 && !File.Exists(FileAt(name)) && File.Exists(Path.Combine(src, "SKILL.md")), "解除連結");
            return new(title, "預覽、安裝、手改保護、精簡、封存、恢復、解除連結", CheckResult.Pass);
        }
        catch (Exception e) { return new(title, e.Message, CheckResult.Fail); }
        finally { Directory.Delete(tmp, true); }
    }
}
