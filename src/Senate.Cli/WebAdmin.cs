// 區塊職責：`senate web` —— worktree 與快取容量的本機網頁後台（伺服器與 API；頁面是 web_admin.html，埋在 exe 裡）。
// 物理意義：判斷全部問 SCP_Worktree（跟 `cmd worktree`、收場自動移除同一套），本檔只負責送到瀏覽器。
//           repo 清單來自宿主設定（Senate、SCP_Core、綁定的專案）⇒ clone 到別台不用改任何路徑。
// 數值影響：讀取端零寫入；唯一會動硬碟的是 POST /api/close（移除一個 worktree，先過完整檢查）。
// ⛔ 只給這台用：來源位址不是本機就拒絕。別的網頁也碰不到：Host 不對就拒絕；要動東西的請求必須帶本次啟動才有的 token。
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using SCP.Core.Git;
using SCP.Core.Json;

namespace Senate.Cli;

public sealed class WebAdmin
{
    public const int DefaultPort = 8797;
    const string Ping = "senate-web";
    const long ChildMin = 50L << 20;

    public readonly record struct Reply(int Status, string Type, string Body);

    readonly string m_Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    readonly string m_RepoRoot;
    readonly object m_CloseLock = new();
    // 量容量很吃硬碟 ⇒ 同時最多兩個；檢查會起一串 git ⇒ 最多四個
    readonly SemaphoreSlim m_Size = new(2), m_Check = new(4);
    int m_Port;

    public WebAdmin(string iRepoRoot) { m_RepoRoot = iRepoRoot; }
    public string Token => m_Token;

    // ── 啟動 ──────────────────────────────────────────────────

    public static int Run(string iRepoRoot, int? iPort, bool iOpen)
    {
        var w = new WebAdmin(iRepoRoot);
        HttpListener? l = null;
        // 沒指定埠 ⇒ 被占就往後找；指定了就只用那一個
        for (int p = iPort ?? DefaultPort, end = iPort ?? DefaultPort + 20; p <= end; p++)
        {
            var t = new HttpListener();
            t.Prefixes.Add($"http://localhost:{p}/");
            try { t.Start(); l = t; w.m_Port = p; break; }
            catch (HttpListenerException) { t.Close(); }
            // 被占了：如果就是這個 repo 的後台，打開它就好
            if (!Alive(p, iRepoRoot)) continue;
            Console.WriteLine($"✓ 已經開著了：http://localhost:{p}/");
            if (iOpen) OpenBrowser($"http://localhost:{p}/");
            return 0;
        }
        if (l == null)
        {
            Console.Error.WriteLine(iPort != null ? $"✗ 埠 {iPort} 開不起來（被別的程式占用？）" : $"✗ {DefaultPort}～{DefaultPort + 20} 都開不起來，用 --port 指定別的");
            return 1;
        }
        string url = $"http://localhost:{w.m_Port}/";
        Console.WriteLine($"✓ worktree 後台：{url}　（只有這台打得開；按 Ctrl+C 結束）");
        if (iOpen) OpenBrowser(url);
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; l.Close(); };
        while (l.IsListening)
        {
            HttpListenerContext c;
            try { c = l.GetContext(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { break; }
            _ = Task.Run(() => w.Serve(c));
        }
        lock (w.m_CloseLock) { }   // 正在移除的那一個做完才走
        return 0;
    }

    static bool Alive(int iPort, string iRepoRoot)
    {
        try
        {
            using var h = new HttpClient { Timeout = TimeSpan.FromSeconds(1.5) };
            SCP_JsonData d = SCP_JsonData.Parse(h.GetStringAsync($"http://localhost:{iPort}/api/ping").Result);
            return d.GetString("app", "") == Ping && d.GetString("root", "") == iRepoRoot;
        }
        catch (Exception) { return false; }
    }

    static void OpenBrowser(string iUrl)
    {
        try { Process.Start(new ProcessStartInfo(iUrl) { UseShellExecute = true }); }
        catch (Exception e) { Console.Error.WriteLine("⚠ 沒能打開瀏覽器，請自己開 " + iUrl + "（" + e.Message + "）"); }
    }

    void Serve(HttpListenerContext c)
    {
        try
        {
            HttpListenerRequest q = c.Request;
            string body = "";
            if (q.HasEntityBody && q.ContentLength64 is > 0 and < 65536)
                using (var r = new StreamReader(q.InputStream, Encoding.UTF8)) body = r.ReadToEnd();
            // Windows 的監聽開在所有網路介面上、只用 Host 分流 ⇒ 別台偽造 Host 也進得來 ⇒ 來源位址一定要是本機
            Reply o = !IPAddress.IsLoopback(q.RemoteEndPoint.Address) ? Error(403, "只接受這台電腦") : Handle(q.HttpMethod, q.UserHostName ?? "", q.Url!.AbsolutePath, k => q.QueryString[k] ?? "", q.Headers["X-Senate-Token"] ?? "", body);
            byte[] b = Encoding.UTF8.GetBytes(o.Body);
            c.Response.StatusCode = o.Status;
            c.Response.ContentType = o.Type + "; charset=utf-8";
            c.Response.Headers["Cache-Control"] = "no-store";
            c.Response.Headers["X-Frame-Options"] = "DENY";
            c.Response.Headers["X-Content-Type-Options"] = "nosniff";
            c.Response.ContentLength64 = b.Length;
            c.Response.OutputStream.Write(b);
            c.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException) { }   // 瀏覽器先關了
    }

    // ── 請求 ──────────────────────────────────────────────────

    /// <summary>一個請求（不碰網路 ⇒ 測試直接呼叫）。</summary>
    public Reply Handle(string iMethod, string iHost, string iPath, Func<string, string> iQuery, string iToken, string iBody)
    {
        string host = iHost.Split(':')[0];
        if (host != "localhost" && host != "127.0.0.1") return Error(403, "只接受 localhost");
        try
        {
            if (iPath == "/api/ping") return Json(Obj(("app", Str(Ping)), ("root", Str(m_RepoRoot))));
            if (iPath == "/" && iMethod == "GET") return new Reply(200, "text/html", Page());
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(iToken), Encoding.UTF8.GetBytes(m_Token)))
                return Error(403, "這一頁過期了，請重新整理");
            if (iPath == "/api/close")
            {
                if (iMethod != "POST") return Error(405, "要用 POST");
                SCP_JsonData b = SCP_JsonData.Parse(iBody);
                return Close(b.GetString("project", ""), b.GetString("path", ""), b.GetBool("force_hold", false));
            }
            if (iMethod != "GET") return Error(405, "要用 GET");
            return iPath switch
            {
                "/api/list" => List(),
                "/api/check" => Check(iQuery("project"), iQuery("path")),
                "/api/size" => Size(iQuery("project"), iQuery("path")),
                "/api/cache" => Cache(iQuery("project")),
                _ => Error(404, "沒有這個位址"),
            };
        }
        catch (Exception e) { return Error(500, e.Message); }
    }

    string Page()
    {
        using Stream s = typeof(WebAdmin).Assembly.GetManifestResourceStream("web_admin.html") ?? throw new IOException("exe 裡沒有 web_admin.html");
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd().Replace("__TOKEN__", m_Token);
    }

    static IReadOnlyList<KeyValuePair<string, string>> Repos() => SCP_Worktree.Repos?.Invoke() ?? throw new IOException("沒有裝上專案清單");

    static Reply List()
    {
        KeyValuePair<string, string>[] repos = Repos().ToArray();
        var rows = new SCP_JsonData[repos.Length];
        var drives = new System.Collections.Concurrent.ConcurrentDictionary<string, SCP_JsonData>();
        Parallel.For(0, repos.Length, i =>
        {
            string name = repos[i].Key, main = SCP_Worktree.MainOf(repos[i].Value);
            SCP_JsonData p = rows[i] = Obj(("name", Str(name)), ("main", Str(main.Length > 0 ? main : repos[i].Value)), ("root", Str("")), ("error", Str("")));
            SCP_JsonData list = SCP_JsonData.NewArray();
            p.Set("worktrees", list);
            if (main.Length == 0) { p.Set("error", Str("這台找不到這個 repo：" + repos[i].Value)); return; }
            p.Set("root", Str(SCP_Worktree.RootOf(main)));
            string? drive = Path.GetPathRoot(main);
            if (!string.IsNullOrEmpty(drive)) drives.GetOrAdd(drive, d => { var v = new DriveInfo(d); return Obj(("name", Str(d)), ("free", SCP_JsonData.NewNumber(v.AvailableFreeSpace)), ("total", SCP_JsonData.NewNumber(v.TotalSize))); });
            try
            {
                foreach (SCP_WorktreeInfo w in SCP_Worktree.List(name, main))
                    list.Add(Obj(("path", Str(w.Path)), ("name", Str(w.Name)), ("branch", Str(w.Branch)), ("persona", Str(w.Reg?.persona ?? "")),
                        ("tasks", Str(w.Reg?.tasks ?? "")), ("keep", SCP_JsonData.NewBool(w.Reg?.keep ?? false))));
            }
            catch (IOException e) { p.Set("error", Str(e.Message)); }
        });
        SCP_JsonData a = SCP_JsonData.NewArray(), d = SCP_JsonData.NewArray();
        foreach (SCP_JsonData r in rows) a.Add(r);
        foreach (KeyValuePair<string, SCP_JsonData> kv in drives.OrderBy(x => x.Key)) d.Add(kv.Value);
        return Json(Obj(("projects", a), ("drives", d)));
    }

    // 瀏覽器給的路徑只拿來比對：一定要在 git 自己的 worktree 清單裡
    static SCP_WorktreeInfo? Find(string iProject, string iPath)
    {
        foreach (KeyValuePair<string, string> r in Repos())
        {
            if (r.Key != iProject) continue;
            string main = SCP_Worktree.MainOf(r.Value);
            if (main.Length == 0) return null;
            return SCP_Worktree.List(r.Key, main).Find(w => string.Equals(w.Path, iPath, StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    Reply Check(string iProject, string iPath)
    {
        SCP_WorktreeInfo? w = Find(iProject, iPath);
        if (w == null) return Error(404, "已經不在了");
        m_Check.Wait();
        try
        {
            SCP_WorktreeCheck c = SCP_Worktree.Inspect(w);
            List<string> blocks = SCP_Worktree.CloseBlocks(w, c, "");
            string time = SCP_Git.Run(w.Path, "log", "-1", "--format=%ct").StdOut.Trim();
            return Json(Obj(("blocks", Arr(blocks)), ("holds", Arr(c.Holds)), ("mainline", Str(c.Mainline)), ("commit", SCP_JsonData.NewNumber(long.TryParse(time, out long t) ? t : 0L))));
        }
        finally { m_Check.Release(); }
    }

    Reply Size(string iProject, string iPath)
    {
        SCP_WorktreeInfo? w = Find(iProject, iPath);
        return w == null ? Error(404, "已經不在了") : Json(Obj(("bytes", SCP_JsonData.NewNumber(Measure(w.Path)))));
    }

    /// <summary>主樹裡不進版控的資料夾有多大（快取、建置產物…）；大的再往下拆一層。只看，不提供刪除。</summary>
    Reply Cache(string iProject)
    {
        string main = "";
        foreach (KeyValuePair<string, string> r in Repos()) if (r.Key == iProject) main = SCP_Worktree.MainOf(r.Value);
        if (main.Length == 0) return Error(404, "這台找不到這個 repo");
        SCP_GitResult g = SCP_Git.Run(main, "ls-files", "--others", "--ignored", "--exclude-standard", "--directory", "--no-empty-directory");
        if (!g.Ok) return Error(500, g.FirstLine);
        var rows = new List<(string dir, long bytes)>();
        foreach (string l in g.OutLines())
        {
            if (!l.EndsWith('/')) continue;
            string dir = main + "/" + l.TrimEnd('/');
            if (!Directory.Exists(dir) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
            long total = 0;
            foreach (string sub in Directory.GetDirectories(dir))
            {
                if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                long b = Measure(sub);
                total += b;
                if (b >= ChildMin) rows.Add((l + Path.GetFileName(sub), b));
            }
            foreach (string f in Directory.GetFiles(dir)) total += new FileInfo(f).Length;
            rows.Add((l, total));
        }
        SCP_JsonData a = SCP_JsonData.NewArray();
        foreach (var (dir, bytes) in rows.OrderBy(x => x.dir, StringComparer.Ordinal)) a.Add(Obj(("dir", Str(dir)), ("bytes", SCP_JsonData.NewNumber(bytes))));
        return Json(Obj(("rows", a)));
    }

    long Measure(string iDir)
    {
        m_Size.Wait();
        try
        {
            // 連結不跟進去：指到主樹的東西不算在這裡
            var o = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            long t = 0;
            foreach (FileInfo f in new DirectoryInfo(iDir).EnumerateFiles("*", o)) t += f.Length;
            return t;
        }
        catch (DirectoryNotFoundException) { return 0; }
        finally { m_Size.Release(); }
    }

    Reply Close(string iProject, string iPath, bool iForceHold)
    {
        lock (m_CloseLock)
        {
            SCP_WorktreeInfo? w = Find(iProject, iPath);
            if (w == null) return Error(404, "已經不在了");
            SCP_WorktreeCheck c = SCP_Worktree.Inspect(w);
            List<string> why = SCP_Worktree.CloseBlocks(w, c, "");
            if (c.Holds.Count > 0 && !iForceHold) why.Add("有還沒確認的產物：" + string.Join("、", c.Holds));
            if (why.Count == 0) why.AddRange(SCP_Worktree.UseBlocks(w.Path, SCP_Worktree.Processes()));
            if (why.Count > 0) return Error(409, "不能移除：" + string.Join("；", why));
            var notes = new List<string>();
            string err = SCP_Worktree.Remove(w, c, notes);
            Console.WriteLine((err.Length == 0 ? "✓ 移除了：" : "✗ 沒移除（" + err + "）：") + w.Path);
            return err.Length > 0 ? Error(409, err) : Json(Obj(("notes", Arr(notes))));
        }
    }

    // ── JSON ──────────────────────────────────────────────────

    static SCP_JsonData Str(string s) => SCP_JsonData.NewString(s);
    static SCP_JsonData Arr(IEnumerable<string> l) { SCP_JsonData a = SCP_JsonData.NewArray(); foreach (string s in l) a.Add(Str(s)); return a; }
    static SCP_JsonData Obj(params (string k, SCP_JsonData v)[] kv) { SCP_JsonData o = SCP_JsonData.NewObject(); foreach (var (k, v) in kv) o.Set(k, v); return o; }
    static Reply Json(SCP_JsonData d) => new(200, "application/json", d.ToJson(false));
    static Reply Error(int s, string m) => new(s, "application/json", Obj(("error", Str(m))).ToJson(false));
}
