// 區塊職責：worktree 開／檢查／移除的淨室 —— 每一種「不能刪」都要擋得住，擋住時一個檔都不能少；能刪的要刪乾淨。
// 物理意義：真的開暫存 git repo（含一個子模組），從收 Coding 場那個入口進去；行程清單用假的。
// 數值影響：只動暫存資料夾；測完還原全域設定並刪掉。
#nullable enable
using SCP.Core.Git;
using SCP.Core.Paths;
using SCP.Core.Session;

namespace Senate.Cli;

public static partial class SelfTest
{
    static CheckRow WorktreeCleanRoom()
    {
        const string aName = "worktree：固定目錄、擋得住、收得乾淨（淨室）";
        string aTmp = Path.Combine(Path.GetTempPath(), "senate_worktree_" + Guid.NewGuid().ToString("N")[..8]).Replace('\\', '/');
        var aRepos = SCP_Worktree.Repos; var aProcs = SCP_Worktree.Processes; var aGate = SCP_CodingExitGateHost.Gate;
        var aFail = new List<string>();
        void Expect(bool c, string what) { if (!c) aFail.Add(what); }
        string Git(string dir, params string[] a)
        {
            var l = new List<string> { "-c", "user.name=t", "-c", "user.email=t@t", "-c", "protocol.file.allow=always", "-c", "commit.gpgsign=false" };
            l.AddRange(a);
            SCP_GitResult r = SCP_Git.Run(dir, l.ToArray());
            if (!r.Ok) throw new InvalidOperationException("git " + string.Join(" ", a) + "：" + r.Message);
            return r.StdOut.Trim();
        }
        void Commit(string dir, string file, string text) { File.WriteAllText(dir + "/" + file, text); Git(dir, "add", file); Git(dir, "commit", "-m", file); }
        try
        {
            string aMain = aTmp + "/Game", aSubSrc = aTmp + "/kit";
            Directory.CreateDirectory(aMain); Directory.CreateDirectory(aSubSrc);
            Git(aSubSrc, "init", "-b", "main"); Commit(aSubSrc, "k.txt", "k");
            Git(aMain, "init", "-b", "main");
            Directory.CreateDirectory(aMain + "/.senate");
            File.WriteAllText(aMain + "/.senate/worktree.json", "{\"hold\":[\"cache/started.json\"]}");
            File.WriteAllText(aMain + "/.gitignore", "cache/\n");
            Git(aMain, "submodule", "add", aSubSrc, "ext/kit"); Git(aMain, "add", "-A"); Git(aMain, "commit", "-m", "first");
            // 別台剛 clone 的樣子：主樹的子模組不在任何分支上
            Git(aMain + "/ext/kit", "checkout", "--detach"); Commit(aMain + "/ext/kit", "detached.txt", "1"); Git(aMain, "commit", "-am", "bump");

            SCP_Worktree.Repos = () => new[] { new KeyValuePair<string, string>("Game", aMain) };
            var aRunning = new List<SCP_WorktreeProc> { new(1, 0, "other", "other.exe " + aTmp + "/Game-wt/probe-a-longer") };
            SCP_Worktree.Processes = () => aRunning;
            SCP_CodingExitGateHost.Gate = _ => new SCP_CodingExitVerdict(true, "假的綠燈", "");
            var aRoot = new SCP_DataRoot(aTmp + "/data");
            SCP.Core.Cmd.SCP_CmdResult Run(SCP.Core.Cmd.SCP_Cmd cmd, params (string k, string v)[] kv)
            {
                var (a, e) = SCP.Core.Cmd.SCP_CmdArgs.Bind(cmd.ArgSpecs, kv.ToDictionary(x => x.k, x => x.v));
                return a == null ? throw new InvalidOperationException(string.Join("；", e)) : cmd.Execute(a);
            }
            SCP.Core.Cmd.SCP_CmdResult Wt(params (string k, string v)[] kv) => Run(new SCP.Core.Cmd.SCP_Cmd_Worktree(), kv);
            // 真的收一場 Coding，回收場印的字
            string End(string who = "probe")
            {
                SCP_ActivitySessionStore.Save(aRoot, who, new SCP_CodingSession { active = true, persona = who, scope = aMain, session_id = "coding-" + who,
                    start_ts = DateTime.UtcNow.ToString("O"), end_ts = DateTime.UtcNow.AddHours(1).ToString("O") }, SCP_ActivitySessionKind.Coding);
                var r = Run(new SCP.Core.Cmd.SCP_Cmd_Coding(), ("data_root", aRoot.Value), ("op", "end"), ("persona", who));
                Expect(r.Ok, "收場被 worktree 拖倒");
                return string.Join("\n", r.Lines);
            }

            var aOpen = Wt(("op", "open"), ("project", "Game"), ("persona", "probe"), ("topic", "a"), ("tasks", "7"));
            string w = aTmp + "/Game-wt/probe-a", sub = w + "/ext/kit";
            Expect(aOpen.Ok && File.Exists(sub + "/k.txt"), "沒開在固定目錄，或子模組是空的：" + string.Join("／", aOpen.Lines));
            Expect(SCP_Worktree.RootOf(aMain + "/ext/kit") == aTmp + "/kit-wt", "子模組的固定目錄不是最外層旁邊：" + SCP_Worktree.RootOf(aMain + "/ext/kit"));
            Expect(SCP_Worktree.MainOf(w) == aMain && SCP_Worktree.MainOf(aMain + "/ext/kit") == aMain + "/ext/kit", "認不出主樹");

            void Kept(string why, string mark) { string s = End(); Expect(s.Contains(mark) && File.Exists(sub + "/k.txt"), why + "沒擋住／說錯原因：" + s); }
            Kept("剛開沒動工", "還沒有自己的提交");
            Git(aMain, "commit", "--allow-empty", "-m", "main moves"); Git(w, "merge", "--ff-only", "main");
            Kept("只快轉過", "還沒有自己的提交");
            Commit(w, "work.txt", "1");
            Kept("還沒合併", "還沒合併進 main");
            Git(aMain, "merge", "--ff-only", "probe/a");
            File.WriteAllText(w + "/new.txt", "x");
            Kept("有新檔沒提交", "個檔沒提交"); File.Delete(w + "/new.txt");
            Commit(sub, "deep.txt", "1");
            Kept("子模組有提交不在主樹", "有提交不在主樹");
            Git(sub, "branch", "side"); Git(sub, "reset", "--hard", "HEAD~1");
            Kept("子模組的別條分支不在主樹", "有提交不在主樹"); Git(sub, "branch", "-D", "side");
            File.WriteAllText(sub + "/loose.txt", "x");
            Kept("子模組有檔沒提交", "個檔沒提交"); File.Delete(sub + "/loose.txt");
            Directory.CreateDirectory(w + "/cache"); File.WriteAllText(w + "/cache/started.json", "{}");
            Kept("烘好的產物還在", "cache/started.json"); File.Delete(w + "/cache/started.json");
            Wt(("op", "mark"), ("name", "probe-a"), ("persona", "probe"), ("keep", "1"));
            Kept("登記保留", "登記了保留");
            Expect(!Wt(("op", "close"), ("name", "probe-a"), ("persona", "someone")).Ok, "別人登記保留的被收掉");
            Wt(("op", "mark"), ("name", "probe-a"), ("persona", "probe"), ("keep", "0"));
            aRunning.Add(new(2, 0, "node", "node serve.js \"" + w.Replace('/', '\\') + "\\tools\""));
            Kept("有程式在用", "node（2）"); aRunning.RemoveAt(1);
            SCP_Worktree.Processes = () => null;
            Kept("量不到行程", "量不到有沒有程式在用"); SCP_Worktree.Processes = () => aRunning;
            if (OperatingSystem.IsWindows())
                using (File.Open(w + "/work.txt", FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) Kept("有檔開著", "被占用");
            Expect(!End("someone").Contains("probe-a"), "收別人的場也去看我的 worktree");

            // 收得掉：連結指到外面的內容不能跟著消失；同一趟別的 worktree 不受影響
            Wt(("op", "open"), ("project", "Game"), ("persona", "probe"), ("topic", "b"));
            Directory.CreateDirectory(aTmp + "/outside"); File.WriteAllText(aTmp + "/outside/keep.txt", "x");
            if (OperatingSystem.IsWindows())
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", "/c mklink /J \"" + (w + "/cache/link").Replace('/', '\\') + "\" \"" + (aTmp + "/outside").Replace('/', '\\') + "\"") { CreateNoWindow = true, RedirectStandardOutput = true })!.WaitForExit();
            Expect(!OperatingSystem.IsWindows() || File.Exists(w + "/cache/link/keep.txt"), "測試的連結沒建起來");
            Expect(Wt(("op", "close"), ("name", "probe-a"), ("persona", "probe"), ("dry", "1")).Ok && Directory.Exists(w), "dry 不該動");
            string done = End();
            Expect(done.Contains("已移除") && !Directory.Exists(w), "該收的沒收：" + done);
            Expect(File.Exists(aTmp + "/outside/keep.txt"), "順著連結刪到外面了");
            Expect(Directory.GetDirectories(aTmp + "/Game-wt").Length == 1 && Directory.Exists(aTmp + "/Game-wt/probe-b"), "資料夾沒清乾淨，或別的 worktree 被動到");
            Expect(!Git(aMain, "worktree", "list").Contains("probe-a") && Git(aMain, "branch", "--list", "probe/a").Length == 0, "git 登記或分支還在");
            Expect(File.Exists(aMain + "/work.txt") && File.Exists(aMain + "/ext/kit/k.txt") && Git(aMain, "status", "--porcelain").Length == 0, "主樹被動到");

            // 子模組換成 linked worktree（kotoko 他們的做法）：單獨點名要擋；跟著外層收，主樹那邊的登記也要消失
            string b = aTmp + "/Game-wt/probe-b", kit = aMain + "/ext/kit";
            Git(b, "submodule", "deinit", "-f", "--all"); Directory.Delete(b + "/ext/kit", true);
            Git(kit, "worktree", "add", "-b", "probe/kit", b + "/ext/kit", "HEAD"); Commit(b + "/ext/kit", "deep.txt", "1"); Commit(b, "b.txt", "b");
            Git(kit, "merge", "--ff-only", "probe/kit"); Git(aMain, "merge", "--ff-only", "probe/b");
            var alone = Wt(("op", "close"), ("project", kit), ("name", b + "/ext/kit"), ("persona", "probe"));
            Expect(!alone.Ok && string.Join("", alone.Lines).Contains("跟著外層一起收"), "外層的子模組被單獨收掉：" + string.Join("／", alone.Lines));
            string bothDone = End();
            Expect(!Directory.Exists(b) && !Git(kit, "worktree", "list").Contains("probe-b") && File.Exists(kit + "/deep.txt"), "外層帶著 linked 子模組，沒收乾淨：" + bothDone);

            // 精簡：只取要的資料夾
            Directory.CreateDirectory(aMain + "/big"); Commit(aMain, "big/x.txt", "x"); Directory.CreateDirectory(aMain + "/src"); Commit(aMain, "src/s.txt", "s");
            Wt(("op", "open"), ("project", "Game"), ("persona", "probe"), ("topic", "c"), ("sparse", "src"));
            Expect(File.Exists(aTmp + "/Game-wt/probe-c/src/s.txt") && !Directory.Exists(aTmp + "/Game-wt/probe-c/big"), "精簡取出不對");
            Expect(!File.Exists(aTmp + "/Game-wt/probe-c/ext/kit/k.txt"), "精簡沒列子模組卻取了");
            Wt(("op", "open"), ("project", "Game"), ("persona", "probe"), ("topic", "d"), ("sparse", "src|ext/kit"));
            Expect(File.Exists(aTmp + "/Game-wt/probe-d/ext/kit/k.txt") && !Directory.Exists(aTmp + "/Game-wt/probe-d/big"), "精簡列了子模組卻沒取");
            Expect(Directory.Exists(aMain + "/big") && File.Exists(aMain + "/big/x.txt"), "精簡設定傳染到主樹");
            return aFail.Count == 0
                ? new CheckRow(aName, "15 種不能刪都擋下、檔案一個不少；該收的連分支收掉，主樹與外連資料夾沒動", CheckResult.Pass)
                : new CheckRow(aName, string.Join("；", aFail), CheckResult.Fail);
        }
        catch (Exception ex) { return new CheckRow(aName, string.Join("；", aFail.Append(ex.GetType().Name + "：" + ex.Message)), CheckResult.Fail); }
        finally
        {
            SCP_Worktree.Repos = aRepos; SCP_Worktree.Processes = aProcs; SCP_CodingExitGateHost.Gate = aGate;
            try { foreach (string f in Directory.EnumerateFiles(aTmp, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(aTmp, true); } catch (Exception) { }
        }
    }
}
