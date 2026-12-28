// 區塊職責：`senate web` 的淨室 —— 外來的請求進不來、不能移除的真的不動、可以的才移除；路徑有空白與中文也要能用。
// 物理意義：直接呼叫 Handle（不開埠）；repo 是暫存的，行程清單用假的。
// 數值影響：只動暫存資料夾。
#nullable enable
using SCP.Core.Git;
using SCP.Core.Json;

namespace Senate.Cli;

public static partial class SelfTest
{
    static CheckRow WebAdminCleanRoom()
    {
        const string aName = "網頁後台：擋外來請求、只移除該移除的（淨室）";
        string aTmp = Path.Combine(Path.GetTempPath(), "senate web 測試_" + Guid.NewGuid().ToString("N")[..8]).Replace('\\', '/');
        var aRepos = SCP_Worktree.Repos; var aProcs = SCP_Worktree.Processes;
        var aFail = new List<string>();
        void Expect(bool c, string what) { if (!c) aFail.Add(what); }
        void Git(string dir, params string[] a)
        {
            var l = new List<string> { "-c", "user.name=t", "-c", "user.email=t@t", "-c", "commit.gpgsign=false" };
            l.AddRange(a);
            SCP_GitResult r = SCP_Git.Run(dir, l.ToArray());
            if (!r.Ok) throw new InvalidOperationException("git " + string.Join(" ", a) + "：" + r.Message);
        }
        void Commit(string dir, string file) { File.WriteAllText(dir + "/" + file, new string('x', 1000)); Git(dir, "add", "-A"); Git(dir, "commit", "-m", file); }
        try
        {
            string m = aTmp + "/Game", w = aTmp + "/Game-wt/me-a", other = aTmp + "/precious";
            Directory.CreateDirectory(m + "/.senate"); Directory.CreateDirectory(other); File.WriteAllText(other + "/f", "x");
            Git(m, "init", "-b", "main");
            File.WriteAllText(m + "/.gitignore", "cache/\n"); File.WriteAllText(m + "/.senate/worktree.json", "{\"hold\":[\"cache/baked\"]}");
            Commit(m, "a.txt");
            Directory.CreateDirectory(m + "/cache/big"); File.WriteAllText(m + "/cache/big/x", new string('x', 5000));
            SCP_Worktree.Repos = () => new[] { new KeyValuePair<string, string>("Game", m), new KeyValuePair<string, string>("Gone", aTmp + "/nowhere") };
            SCP_Worktree.Processes = () => new List<SCP_WorktreeProc> { new(1, 0, "x", "x") };
            SCP_Worktree.Open("Game", m, "me-a", "me/a", new SCP_WorktreeReg { persona = "me" }, Array.Empty<string>(), new List<string>());

            var web = new WebAdmin(aTmp);
            (int s, SCP_JsonData d) Ask(string method, string path, string body = "", string? token = null, string host = "localhost:1", params (string k, string v)[] q)
            {
                WebAdmin.Reply r = web.Handle(method, host, path, k => q.FirstOrDefault(x => x.k == k).v ?? "", token ?? web.Token, body);
                return (r.Status, r.Type == "text/html" ? SCP_JsonData.NewString(r.Body) : SCP_JsonData.Parse(r.Body));
            }
            string Body(string path, bool force = false) => SCP_JsonData.NewObject().Set("project", SCP_JsonData.NewString("Game"))
                .Set("path", SCP_JsonData.NewString(path)).Set("force_hold", SCP_JsonData.NewBool(force)).ToJson(false);
            (string, string)[] At(string p) => new[] { ("project", "Game"), ("path", p) };

            Expect(Ask("GET", "/", host: "evil.example:1").s == 403, "別的網域名打得進來");
            Expect(Ask("GET", "/").d.AsString().Contains(web.Token), "頁面沒有帶 token");
            Expect(Ask("GET", "/api/list", token: "").s == 403 && Ask("POST", "/api/close", Body(w), token: "wrong").s == 403, "沒有 token 也能用");
            Expect(Ask("GET", "/api/close").s == 405, "用 GET 就能移除");
            SCP_JsonData p = Ask("GET", "/api/list").d["projects"];
            Expect(p[0]["worktrees"].Count == 1 && p[0]["worktrees"][0].GetString("path", "") == w && p[0].GetString("root", "") == aTmp + "/Game-wt", "清單不對：" + p.ToJson(false));
            Expect(p[1].GetString("error", "").Contains("找不到"), "這台沒有的專案沒說清楚");

            Expect(Ask("POST", "/api/close", Body(w)).s == 409 && Directory.Exists(w), "沒動工的被移除");
            Commit(w, "b.txt");
            Expect(Ask("GET", "/api/check", q: At(w)).d["blocks"][0].AsString().Contains("還沒合併"), "沒合併卻沒說");
            Git(m, "merge", "--ff-only", "me/a");
            foreach (string x in new[] { other, m, w + "/..", w + "/../../precious", "" })
                Expect(Ask("POST", "/api/close", Body(x, true)).s == 404, "清單外的路徑沒擋：" + x);
            Expect(File.Exists(other + "/f") && File.Exists(m + "/a.txt"), "清單外的資料夾被動到");
            Directory.CreateDirectory(w + "/cache"); File.WriteAllText(w + "/cache/baked", "x");
            Expect(Ask("GET", "/api/check", q: At(w)).d["holds"].Count == 1 && Ask("POST", "/api/close", Body(w)).s == 409 && Directory.Exists(w), "有產物沒確認就移除了");
            Expect(Ask("GET", "/api/size", q: At(w)).d.GetLong("bytes", 0) >= 2000, "大小不對");
            SCP_JsonData cache = Ask("GET", "/api/cache", q: ("project", "Game")).d["rows"];
            Expect(cache.Count == 1 && cache[0].GetString("dir", "") == "cache/" && cache[0].GetLong("bytes", 0) == 5000, "快取容量不對：" + cache.ToJson(false));
            var done = Ask("POST", "/api/close", Body(w, true));
            Expect(done.s == 200 && !Directory.Exists(w) && File.Exists(m + "/b.txt"), "該移除的沒移除：" + done.d.ToJson(false));
            Expect(Ask("POST", "/api/close", Body(w, true)).s == 404, "移除第二次沒說已經不在");
            return aFail.Count == 0 ? new CheckRow(aName, "外來網域、沒 token、GET、清單外路徑、沒動工、沒合併、產物沒確認都擋下；含空白與中文的路徑移除成功", CheckResult.Pass)
                : new CheckRow(aName, string.Join("；", aFail), CheckResult.Fail);
        }
        catch (Exception ex) { return new CheckRow(aName, string.Join("；", aFail.Append(ex.GetType().Name + "：" + ex.Message)), CheckResult.Fail); }
        finally
        {
            SCP_Worktree.Repos = aRepos; SCP_Worktree.Processes = aProcs;
            try { foreach (string f in Directory.EnumerateFiles(aTmp, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(aTmp, true); } catch (Exception) { }
        }
    }
}
