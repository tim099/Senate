// 區塊職責：**Senate 常駐 Server 的生命週期** —— start（前景常駐）／stop（請求停、等不到才 kill）／status。
// 物理意義：TASK-0102。Server 是 TASK-0100 那條線的「單一 process」容器：酒館 seq／銀行 ledger
//           之後要搬進來的前提是**只有一顆 process 在寫**。本檔管的是「那一顆」怎麼被認出、被停、被看見；
//           它**不執行任何 Cmd**（執行器是 TASK-0103），所以現在 start 起來就是一顆會跳心跳的空殼。
//           Tim 2026-09-02 拍板：**A 前景**（掛在終端機，Ctrl+C 就停，log 就在眼前）、**永駐**（不 idle 自退）、
//           **手動啟動**（CLI 不自動 spawn；委派 Cmd 撞到沒 Server 只印怎麼啟動）。
// 數值影響：寫 SenateData/runtime/ 兩個檔（心跳 json 每 0.5 秒 atomic replace、停止請求檔）；
//           自我登記進 SCP_ProcessRegistry（tag `senate_server`）；退出時三個都收掉。
//
// 🩸 三格血證決定了形狀：
//   ① **身分不是 pid 檔**：pid 會被 OS 回收再發 ⇒ 認人一律走 SCP_ProcessRegistry 三重身分（pid＋name＋start time），
//      「pid 檔存在」與「Server 活著」是兩件事。
//   ② **兩顆 exe 長得一模一樣**：Server 是舊 exe、CLI 是新 exe 時，兩本帳在畫面上同形（Setup_And_Build §「先 build 再對 exe」）。
//      ⇒ 心跳裡帶 build id，status 對不上就明說「先 stop 再 start」，不照跑。
//   ③ **exe 會被常駐的自己鎖住**（D10：覆寫 publish 出來的 exe 撞鎖）⇒ build 腳本 publish 前先 `server stop`。
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using SCP.Core.Json;
using SCP.Core.Proc;

namespace Senate.Core;

/// <summary>心跳檔的內容（Server 每 <see cref="ServerHost.HeartbeatIntervalMs"/> 毫秒覆寫一次）。</summary>
public sealed class ServerHeartbeat
{
    public int Pid;
    public string BuildId = "";
    public string StartedAtUtc = "";
    public string BeatAtUtc = "";

    public SCP_JsonData ToJson()
    {
        var aData = SCP_JsonData.NewObject();
        aData.Set("pid", SCP_JsonData.NewNumber(Pid));
        aData.Set("build_id", SCP_JsonData.NewString(BuildId));
        aData.Set("started_at_utc", SCP_JsonData.NewString(StartedAtUtc));
        aData.Set("beat_at_utc", SCP_JsonData.NewString(BeatAtUtc));
        aData.Set("schema_version", SCP_JsonData.NewNumber(1));
        return aData;
    }

    public static ServerHeartbeat? FromJson(SCP_JsonData? iData)
    {
        if (iData == null || !iData.Exists) return null;
        return new ServerHeartbeat
        {
            Pid = iData.GetInt("pid", 0),
            BuildId = iData.GetString("build_id", ""),
            StartedAtUtc = iData.GetString("started_at_utc", ""),
            BeatAtUtc = iData.GetString("beat_at_utc", ""),
        };
    }

    /// <summary>心跳距今幾秒；解析不了回 null（⚠ 不回 0 —— 0 是「剛跳過」，跟「讀不到」不同形）。</summary>
    public double? AgeSeconds()
    {
        if (DateTime.TryParse(BeatAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime aBeat))
            return (DateTime.UtcNow - aBeat.ToUniversalTime()).TotalSeconds;
        return null;
    }
}

/// <summary>`server status` 的一次讀數 —— 三個來源分開放，呼叫端自己決定怎麼印。</summary>
public sealed class ServerStatus
{
    /// <summary>registry 裡 tag 吻合且身分 Alive 的那一筆；null ＝ 沒有活著的 Server。</summary>
    public SCP_ProcessRecord? Alive;

    /// <summary>registry 裡 tag 吻合但身分驗不出來的（Unknown）—— 不能當活著，也不能當死了。</summary>
    public List<SCP_ProcessRecord> Unverifiable = new();

    /// <summary>心跳檔內容；null ＝ 檔不在或讀不了（<see cref="HeartbeatError"/> 有原因）。</summary>
    public ServerHeartbeat? Heartbeat;
    public string? HeartbeatError;

    /// <summary>這顆 CLI 自己的 build id（跟心跳裡的比）。</summary>
    public string MyBuildId = "";

    /// <summary>這份讀數問的是哪一顆（TASK-0244）。⚠ 印讀數時一定要帶上它 —— 少了它，兩顆的輸出同形。</summary>
    public string ServerId = SCP_ServerIds.Default;

    public bool IsRunning => Alive != null;

    /// <summary>心跳還新鮮嗎（Server 活著但心跳停了 ＝ 卡住，不是正常）。</summary>
    public bool HeartbeatFresh
    {
        get
        {
            double? aAge = Heartbeat?.AgeSeconds();
            return aAge.HasValue && aAge.Value <= ServerHost.HeartbeatStaleSeconds;
        }
    }

    /// <summary>Server 跑的是不是跟我同一顆 exe。⚠ 只有兩邊都有 build id 才有意義；任一邊是 unversioned 也算不符（那正是 Debug vs exe 那兩本帳）。</summary>
    public bool BuildMatches => Heartbeat != null && Heartbeat.BuildId.Length > 0
                                && string.Equals(Heartbeat.BuildId, MyBuildId, StringComparison.Ordinal);

    // ===========================================================
    // 區塊職責：心跳裡的 build **是不是活著那顆自己寫的** —— 不是的話，它比不出「符不符」。
    // 物理意義：Server 啟動時**先登記進 registry、後寫心跳檔**（`RunForeground`），
    //          而 autostart 判「上線了」看的是 registry ⇒ 中間有一段「活著但心跳檔不在／
    //          還是上一顆的」的窗。
    // 🩸 TASK-0304（2026-09-25 seq 21827）：那個窗裡讀到 `build=?`，被 `BuildMatches=false`
    //    判成 build_mismatch ⇒ 發薪「沒有送出」而且不排 queue（0297 刻意不收 mismatch）。
    //    ⇒ 「還不知道」與「確定不符」處置相反（再等一下 ／ 拒絕），⛔ 不准共用一個出口。
    // 數值影響：只讀。
    // ===========================================================
    /// <summary>心跳是活著那顆 pid 寫的、而且有 build id ⇒ 才比得出符不符。</summary>
    public bool BuildKnown => Alive != null && Heartbeat != null && Heartbeat.BuildId.Length > 0
                              && Heartbeat.Pid == Alive.Pid;
}

public static class ServerHost
{
    /// <summary>
    /// registry 裡的 tag **字首**（ProcessAdminPage 那張表上看到的名字）。
    /// <para>🔴 TASK-0244 起它不再是「某一顆的 tag」—— 要某一顆的走 <see cref="TagFor"/>。
    /// ⛔ 直接拿這個常數去比對，等於只看得見 `main` 那一顆，而其餘的會**安靜地不存在**。</para>
    /// </summary>
    public const string Tag = "senate_server";

    /// <summary>
    /// 某一顆 Server 在 registry 裡的 tag。`main` 逐字沿用舊值 <c>senate_server</c>：
    /// ⚠ 那不是美觀問題 —— 改掉的話**升級當下正在跑的那顆會從新版視野裡消失**，
    /// 新版判「沒有人在跑」然後起第二顆，而那正是本檔要防的事。理由全文見 <see cref="SCP_ServerIds"/> 檔頭。
    /// </summary>
    public static string TagFor(string iServerId) => Tag + SCP_ServerIds.TagSuffix(iServerId);

    public const int HeartbeatIntervalMs = 500;

    /// <summary>心跳超過這個秒數視為停了。</summary>
    public const double HeartbeatStaleSeconds = 4.0;

    /// <summary>心跳連續寫不成時，每幾拍大聲說一次（TASK-0533）＝ 剛好到過期門檻的那一拍（4 秒 ÷ 0.5 秒）。第一拍另外說一次。</summary>
    public const int BeatFailLoudEvery = (int)(HeartbeatStaleSeconds * 1000 / HeartbeatIntervalMs);

    /// <summary>stop 請求送出後等 Server 自己退的時間；等不到才 kill。</summary>
    public const int StopGraceMs = 5000;

    // 區塊職責：收到停止請求之後，**等手上的 lane 跑完**再退（TASK-0209 A6，Tim 2026-09-14 選 (乙)）。
    // 物理意義：被切掉的那條 lane 的 `.running` 會留著，下一顆 Server 啟動時翻回 pending **續跑**
    //          ⇒ **那筆 cmd 會被再執行一次**。銀行搬進來之後，那可能正是一筆扣款。
    //          ⇒ 所以上限到了不是「切掉就走」，是**拒絕退出並指名還在跑的 lane** ——
    //            讓「誰擋著」變成讀數，而不是讓那一筆安靜地被做第二次。
    // 數值影響：重啟變慢（最壞 ＝ 最久那條 lane 的執行時間）。這是刻意換來的。
    // ⚠ 排乾期間**仍然跳心跳** —— 不跳的話 `server stop` 那側會判它掛了而去 kill，
    //   那就把「排乾」變成「硬切」，比 (甲) 還糟。
    /// <summary>收到 stop 請求後等 lane 跑完的上限；到了**不硬切**，改成拒絕退出並報告。</summary>
    public const int DrainMaxSeconds = 30;

    /// <summary>
    /// 這顆執行檔的 build id ＝ AssemblyInformationalVersion（由 build.sh 在 publish 時塞入 git SHA＋時間）。
    /// <para>⚠ `dotnet run`（Debug DLL）沒有那個屬性或是 SDK 預設的 `1.0.0` ⇒ 回 <c>unversioned</c> ——
    /// 這不是缺陷，是**定語**：它讓「Debug 在跑」跟「exe 在跑」在心跳裡分得出來。</para>
    /// </summary>
    public static string BuildId
    {
        get
        {
            string? aVer = Assembly.GetEntryAssembly()
                ?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (string.IsNullOrWhiteSpace(aVer) || aVer == "1.0.0" || aVer.StartsWith("1.0.0+", StringComparison.Ordinal))
                return "unversioned";
            return aVer;
        }
    }

    // ── status ────────────────────────────────────────────────────────

    public static ServerStatus Probe(string iRepoRoot, string iServerId)
    {
        string aServerId = SCP_ServerIds.Normalize(iServerId);
        string aTag = TagFor(aServerId);
        var aStatus = new ServerStatus { MyBuildId = BuildId, ServerId = aServerId };
        foreach (var aKv in SCP_ProcessRegistry.LoadAllWithStatus())
        {
            // ⚠ 逐字相等，⛔ 不用 StartsWith：`senate_server` 是 `senate_server.tavern` 的字首，
            //   用前綴比對會讓 `main` 把別顆算成自己的 —— 而那正好是「互相接手」的入口。
            if (!string.Equals(aKv.Key.Tag, aTag, StringComparison.Ordinal)) continue;
            if (aKv.Value == SCP_ProcessStatus.Alive) aStatus.Alive ??= aKv.Key;
            else if (aKv.Value == SCP_ProcessStatus.Unknown) aStatus.Unverifiable.Add(aKv.Key);
            // Dead / PidReused：CleanupStale 會收；這裡不列 —— 列了會讓「有一筆死的」看起來像「有東西」。
        }

        string aHb = SenatePaths.ServerHeartbeat(iRepoRoot, aServerId);
        if (!File.Exists(aHb)) { aStatus.HeartbeatError = "心跳檔不存在"; return aStatus; }
        // TASK-0533：讀的一側給 Delete 共享 ⇒ 不擋 Server 換心跳檔（File.ReadAllText 只給 Read，撞上換檔那一瞬間會讓 Server 掛掉）
        try { aStatus.Heartbeat = ServerHeartbeat.FromJson(SCP_JsonParser.Parse(SCP.Core.Io.SCP_SharedFile.ReadAllText(aHb))); }
        catch (Exception e) { aStatus.HeartbeatError = $"心跳檔讀不了：{e.GetType().Name}: {e.Message}"; }
        return aStatus;
    }


    /// <summary>
    /// 這棵樹上**看得到的所有 serverId**（registry 的 tag ∪ runtime/ 的心跳檔名）。
    /// <para>⚠ 兩個來源都收，因為它們各自會漏：registry 只看得到「登記過且還在」的，
    /// 心跳檔看得到「跑過但沒收乾淨」的。⛔ 只讀一邊的話，`server status` 不指名時會少報一顆，
    /// 而少報的那顆**還在寫檔**。</para>
    /// </summary>
    public static List<string> KnownIds(string iRepoRoot)
    {
        var aIds = new SortedSet<string>(StringComparer.Ordinal) { SCP_ServerIds.Default };
        foreach (var aKv in SCP_ProcessRegistry.LoadAllWithStatus())
        {
            string aTag = aKv.Key.Tag ?? "";
            if (string.Equals(aTag, Tag, StringComparison.Ordinal)) { aIds.Add(SCP_ServerIds.Default); continue; }
            if (aTag.StartsWith(Tag + "-", StringComparison.Ordinal))
                aIds.Add(aTag.Substring(Tag.Length + 1));
        }
        try
        {
            string aDir = SenatePaths.RuntimeDir(iRepoRoot);
            const string aStem0 = "_server_heartbeat";
            if (Directory.Exists(aDir))
                foreach (string aFile in Directory.GetFiles(aDir, aStem0 + "*.json"))
                {
                    string aStem = Path.GetFileNameWithoutExtension(aFile);
                    if (aStem.Length == aStem0.Length) { aIds.Add(SCP_ServerIds.Default); continue; }
                    if (aStem.StartsWith(aStem0 + ".", StringComparison.Ordinal))
                        aIds.Add(aStem.Substring(aStem0.Length + 1));
                }
        }
        catch (Exception) { /* 列不到就只剩 registry 那半；⛔ 不因此拋掉已經拿到的 */ }
        return new List<string>(aIds);
    }

    // ── start（前景，永駐）─────────────────────────────────────────────

    /// <summary>
    /// 前景常駐直到 Ctrl+C 或收到停止請求。回傳 exit code。
    /// <para>⚠ 已有 Alive 的 Server ⇒ 拒絕第二顆（exit 1）並印它的 pid：兩顆 Server 就是兩個寫入者，
    /// 那正是本檔存在要防的事。Unknown 的也拒絕 —— 認不出來不等於沒有。</para>
    /// </summary>
    public static int RunForeground(string iRepoRoot, string iServerId, Action<string> iOut, Action<string> iErr)
    {
        string aServerId;
        try { aServerId = SCP_ServerIds.Normalize(iServerId); }
        catch (ArgumentException e) { iErr("✗ " + e.Message); return 2; }

        // 🩸 **自己的輸出自己落檔**（TASK-0209 A5，2026-09-14 兩次實測換來的形狀）：
        //   ① 先是共用一份 `_server_start.log`，`WriteAllText` 互相**截斷覆蓋**。
        //   ② 改成一顆一份之後仍然是空的：輸出原本接成 **parent 的管線**，
        //      而 parent（CLI）跑完就退 ⇒ **非同步讀取器跟著死**，
        //      輸掉單例鎖那幾顆的「拿不到單例鎖」一個字都沒留下。
        //   ⇒ 兩次的症狀一模一樣：**要查「它為什麼沒起來」的時候，那幾行剛好不在。**
        //   ⇒ 所以落檔的責任歸 child：它活多久 log 就寫多久，跟誰拉起它無關。
        // ⚠ 手動 `senate server start` 也照寫（終端機看得到 ＋ 檔案留得住，兩者不互斥）。
        string aStartLog = StartLogPath(iRepoRoot, aServerId, Environment.ProcessId);
        var aLogLock = new object();
        void Tee(string iLine)
        {
            try { lock (aLogLock) File.AppendAllText(aStartLog, iLine + Environment.NewLine); }
            catch (Exception) { /* log 寫不進去不該把 Server 拖下水 */ }
        }
        try
        {
            Directory.CreateDirectory(SenatePaths.RuntimeDir(iRepoRoot));
            File.WriteAllText(aStartLog,
                $"# senate server　pid={Environment.ProcessId}　{DateTime.Now:yyyy-MM-dd HH:mm:ss}"
                + Environment.NewLine);
        }
        catch (Exception) { /* 建不起來就只剩終端機那一份；⛔ 不因此拒絕啟動 */ }
        Action<string> aOut0 = iOut, aErr0 = iErr;
        iOut = s => { aOut0(s); Tee(s); };
        iErr = s => { aErr0(s); Tee("⚠ " + s); };

        // ── build 進行中閘（TASK-0309）────────────────────────────────────
        // 🩸 放在**這一格**而不是只放在呼叫端：2026-09-28 09:04:47 的活體裡，
        //   一顆**沒帶守衛的 CLI** 在 build 空窗裡 spawn 了 publish/server/senate-server.exe，
        //   而它照樣起來、握住 exe ⇒ publish 撞 access denied。呼叫端的守衛只擋得住**新的**呼叫端；
        //   ⇒ 讓被拉起的那顆自己拒絕，舊 CLI、GUI 頁、延後發文匣、手動 start 全部一次涵蓋。
        // ⚠ 放在 log 落檔之後：「它為什麼沒起來」要留得住（A5）。
        BuildGuardState aBuildGuard = BuildGuard.Check(iRepoRoot, out string aBuildGuardDetail);
        if (aBuildGuard == BuildGuardState.Active)
        {
            iErr($"✗ {aBuildGuardDetail} ⇒ 拒絕啟動 Server。");
            iErr("  ⚠ 此刻起來的會是還沒被覆寫的舊 exe，而它會讓 publish 撞 access denied。build 完成後 build.sh 會把原本在跑的起回來。");
            return 3;
        }
        if (aBuildGuard == BuildGuardState.Stale) iErr(aBuildGuardDetail);

        if (!SCP_ProcessRegistry.Enabled)
        {
            iErr("✗ SCP_ProcessRegistry 沒有 Configure ⇒ Server 沒辦法登記自己，拒絕啟動（沒登記的常駐 ＝ 沒人管得到的孤兒）。");
            return 70;
        }

        // ── 單例閘（TASK-0209 A2）────────────────────────────────────────
        // 🩸 在這道鎖之前，唯一性靠的是下面那個 `Probe()` ⇒ 檢查 ⇒ `Register(iAllowMultiple: true)`，
        //    而**中間沒有任何互斥**：兩顆同時起來會雙雙通過 Probe，然後雙雙登記成功。
        //    手動啟動時幾乎踩不到（人不會在同一毫秒按兩次）——
        //    ⚠ **而自動啟動（A4）會把它變成常態**：N 顆 CLI 同時發現「沒在跑」就 N 顆一起 start。
        //    ⇒ 所以 A2 必須先落地並驗過，A4 才接得上去；反過來是自動製造我們要防的競態。
        // 設計取捨：用 **OS advisory lock（獨佔開檔）**，不是 pid 鎖檔。
        //    差別只有一格，而那一格是關鍵：**process 死掉 OS 自動放**。
        //    pid 鎖檔要靠程式記得刪 ⇒ 當機／強制關掉就留下死鎖，而銀行搬進來之後，
        //    被鎖住的是跨日保管費／領薪／發文計酬那些**沒有人在看**的自動流程。
        //    ⛔ 也不用 Named Mutex：實務上 Windows-only，而這裡沒有非它不可的理由。
        // ⚠ 鎖**握到 process 結束**（不是只包住 Probe+Register）：
        //    「誰是唯一那顆」由鎖回答，「那顆是誰」由 registry 回答 —— 兩個不同的問題，各自一個機制。
        FileStream? aSingleton = TryAcquireSingletonLock(iRepoRoot, aServerId, out string aLockWhy);
        if (aSingleton == null)
        {
            iErr($"✗ 拿不到單例鎖 ⇒ 拒絕啟動：{aLockWhy}");
            iErr("  多半是另一顆 Server 正在啟動或已在跑：senate server status（看它）／senate server stop（收掉它）。");
            return 1;
        }
        using FileStream aSingletonHold = aSingleton;

        ServerStatus aExisting = Probe(iRepoRoot, aServerId);
        if (aExisting.Alive != null)
        {
            iErr($"✗ 已有一顆 Server 在跑：pid={aExisting.Alive.Pid}　build={aExisting.Heartbeat?.BuildId ?? "?"}"
                 + $"　start={aExisting.Alive.StartTimeUtcText}");
            iErr("  出口：senate server status（看它）／senate server stop（收掉它）。⛔ 不會自動接管 —— 兩顆 Server 就是兩個寫入者。");
            return 1;
        }
        if (aExisting.Unverifiable.Count > 0)
        {
            iErr($"✗ registry 裡有 {aExisting.Unverifiable.Count} 筆 `{TagFor(aServerId)}` 身分驗不出來（pid="
                 + string.Join(",", aExisting.Unverifiable.ConvertAll(r => r.Pid.ToString())) + "）—— 認不出來不等於沒有。");
            iErr("  出口：ProcessAdminPage（`senate ui --click home/open/process`）看那幾筆，人工判斷後移除記錄再 start。");
            return 1;
        }

        // ── 資料根單例閘（TASK-0468）────────────────────────────────────
        // 🩸 上面那道鎖與 registry 都住在**本 repo 的 runtime** ⇒ 另一份 Senate（副本／worktree／測試用 exe）
        //    指向同一棵資料根時，兩邊都說「沒有別顆」⇒ 2026-10-08 兩顆 tavern 同時送 Discord、互搶 Inbound 游標。
        //    ⇒ 唯一性要量在**它們共用的那棵樹上**。Tim 2026-10-12 拍板：**同根同 id 一律擋**；
        //       測試用 Server 換一個 id（main／tavern 以外的 id 本來就不跑 Discord／酒保／結算），或指向另一棵資料根。
        // ⚠ 名片上是另一顆**活著的**也擋：拿得到鎖只代表沒有「新版」握著 —— 沒有這道鎖的舊 exe 也會在名片上留名。
        string? aEndpointDataRoot = TryResolveDataRoot(iRepoRoot);
        FileStream? aDataRootLock = null;
        if (aEndpointDataRoot != null)
        {
            aDataRootLock = SCP_ServerEndpoint.TryAcquireLock(aEndpointDataRoot, aServerId, SingletonLockWaitMs, out string aDrWhy);
            if (aDataRootLock == null)
            {
                iErr($"✗ 拿不到資料根單例鎖 ⇒ 拒絕啟動：{aDrWhy}");
                iErr($"  同一棵資料根（{aEndpointDataRoot}）上同一個 id 只能有一顆（TASK-0468）。"
                     + "測試用 Server：換一個 `--id`，或讓它的 senate.local.json 指向另一棵資料根。");
                return 1;
            }
            SCP_ServerProbe aCardNow = SCP_ServerEndpoint.Probe(aEndpointDataRoot, aServerId);
            if (aCardNow.State == SCP_ServerLiveness.Alive || aCardNow.State == SCP_ServerLiveness.Unreadable)
            {
                aDataRootLock.Dispose();
                iErr($"✗ 資料根上 `{aServerId}` 的名片{(aCardNow.Alive ? "是另一顆**活著的** Server" : "讀不開")} ⇒ 拒絕啟動："
                     + SCP_ServerEndpoint.Describe(aCardNow));
                iErr("  它沒有握資料根單例鎖 ⇒ 多半是還沒有 TASK-0468 的舊 exe。先收掉它（看名片上的 repo 根／pid），再起這一顆。");
                return 1;
            }
        }
        using FileStream? aDataRootLockHold = aDataRootLock;

        string aStopReq = SenatePaths.ServerStopRequest(iRepoRoot, aServerId);
        string aHbPath = SenatePaths.ServerHeartbeat(iRepoRoot, aServerId);
        Directory.CreateDirectory(SenatePaths.RuntimeDir(iRepoRoot));
        // 舊的停止請求是上一顆的遺物 —— 不清掉會讓這一顆起來就退，而且退得理直氣壯。
        TryDelete(aStopReq);

        using Process aSelf = Process.GetCurrentProcess();
        string aBuild = BuildId;
        // ⚠ `registered_by` 要說**真的是誰起的**：現在有兩個入口（`senate server start` 與
        //   `Senate.Server.exe`，TASK-0209 A1）。寫死一個的話，ProcessAdminPage 與 status 上
        //   那一行會**指向一個沒有發生過的動作** —— 而它讀起來完全正常，
        //   人會照著去 grep 一個不存在的呼叫端。⇒ 由執行檔名推導，不寫死。
        //   🩸 2026-09-15：這裡本來比對的是寫死的 `"Senate.Server"`，而 A7 把出貨名改成
        //     `senate-server` ⇒ **比對當場失效，登記行又開始說謊**（它回「senate server start」，
        //     而真的起它的是那顆獨立 exe）。⚠ 改名不會讓任何一層報錯，只會讓定語安靜地錯。
        //   ⇒ 判準倒過來寫：**只認 CLI 自己那個名字**，其餘一律報「實際的檔名」——
        //     那樣未來再改名時，最壞情況是印出一個新名字（真的），而不是印出一個舊動作（假的）。
        string aEntry = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "");
        string aBy = aEntry.Equals("senate", StringComparison.OrdinalIgnoreCase)
                     ? "senate server start"
                     : (Path.GetFileName(Environment.ProcessPath ?? "") is { Length: > 0 } aFile
                        ? aFile
                        : "（拿不到執行檔名）");
        SCP_ProcessRecord? aRec = SCP_ProcessRegistry.Register(aSelf, TagFor(aServerId),
            $"Senate 常駐 Server[{aServerId}]（build {aBuild}）", aBy, iAllowMultiple: true);
        if (aRec == null)
        {
            iErr("✗ 登記失敗（Warn 那條有原因）⇒ 拒絕啟動：沒登記的 Server 沒人停得掉。");
            return 70;
        }

        var aHb = new ServerHeartbeat
        {
            Pid = aSelf.Id,
            BuildId = aBuild,
            StartedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
        };

        // 身分旗標：從這一行起，本 process 裡的 ServerDelegateCmd 走「本體」那條路。
        ServerContext.InServer = true;
        ServerContext.ServerId = aServerId;   // 「我是哪一顆」—— 委派判斷要它（TASK-0296）
        ServerContext.Pid = aSelf.Id;
        ServerContext.BuildId = aBuild;
        string aServerRoot = SenatePaths.ServerRoot(iRepoRoot, aServerId);
        Directory.CreateDirectory(aServerRoot);
        var aExecutor = new ServerExecutor(aServerRoot, iOut, iErr);
        // 先把 Cmd 目錄掃好再開 lane：Discover 有鎖（正解），這一行是讓第一筆 Cmd 不必付反射那幾百毫秒。
        SCP.Core.Cmd.SCP_CmdRegistry.Discover();
        int aOrphans = aExecutor.RecoverOrphans();

        bool aCancel = false;
        ConsoleCancelEventHandler aOnCancel = (_, e) => { e.Cancel = true; aCancel = true; };
        Console.CancelKeyPress += aOnCancel;

        iOut($"⤷ senate server [{aServerId}] 啟動 @ pid={aSelf.Id}　build={aBuild}　registry={SCP_ProcessRegistry.RegistryDir}");
        iOut($"· 心跳：{aHbPath}（每 {HeartbeatIntervalMs} ms）　停止：Ctrl+C 或 `senate server stop`");
        if (aBuild == "unversioned")
            iOut("⚠ build=unversioned ⇒ 這是 `dotnet run`（Debug DLL），不是 publish 出來的 exe。CLI 那側會判成版本不符。");
        iOut($"· 執行器：{aServerRoot}（queues/<lane>/ 同 lane 串行、跨 lane 並行）"
             + (aOrphans > 0 ? $"　⚠ 翻回 {aOrphans} 條孤兒 lane" : ""));

        // ── 名片：往「我服務的那棵資料根」留下 server_root／心跳路徑（TASK-0106 第 4 步）──
        // 🩸 為什麼要這一步：只看得到資料根的一方不知道 Senate 在哪 ⇒ 由知道答案的一方（Server）把答案寫進資料根。
        // ⚠ 名片寫不出去**不擋啟動** —— Server 本身仍然是好的，只是讀名片的一方會判成「沒有 Server」。
        //   ⇒ 那時候要大聲說，⛔ 不可以靜默：靜默的話症狀會長成「委派一直說沒有 Server」，而 Server 明明開著。
        // ⚠ 心跳要先跳一次再寫名片：名片一落地，別人 Probe 它就要讀得到新鮮的心跳（否則會被判成遺體而補寫蓋掉）。
        aHb.BeatAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        string? aFirstBeatErr = TryBeat(aHbPath, SCP_JsonWriter.Write(aHb.ToJson()) + "\n");
        if (aFirstBeatErr != null)
            iErr("⚠ 第一拍心跳沒寫成（" + aFirstBeatErr + "）—— 照常啟動，服務迴圈下一拍再寫（TASK-0533）");
        SCP_ServerEndpointInfo? aCard = null;
        if (aEndpointDataRoot == null)
            iErr("⚠ 解析不出 AgentCommands 資料根 ⇒ **沒有留名片**：讀名片的一方會判成「這棵樹沒有 Server」。");
        else
        {
            aCard = new SCP_ServerEndpointInfo
            {
                ServerId = aServerId,
                Pid = aSelf.Id,
                BuildId = aBuild,
                StartedAtUtc = aHb.StartedAtUtc,
                ServerRoot = aServerRoot,
                HeartbeatPath = aHbPath,
                StaleSeconds = HeartbeatStaleSeconds,
                RepoRoot = iRepoRoot.Replace('\\', '/'),
            };
            // 蓋掉的是遺物就說出來（TASK-0527）—— 上一顆沒收工就死了，那一格要在 log 裡讀得到。
            SCP_ServerProbe aCardBefore = SCP_ServerEndpoint.Probe(aEndpointDataRoot, aServerId);
            (SCP_EndpointWrite aCardRes, string aCardMsg) = SCP_ServerEndpoint.Write(aEndpointDataRoot, aCard);
            if (aCardRes == SCP_EndpointWrite.Written)
            {
                if (aCardBefore.State == SCP_ServerLiveness.StaleHeartbeat)
                    iOut("· 名片是遺體（" + SCP_ServerEndpoint.Describe(aCardBefore) + "；" + aCardBefore.Detail + "）⇒ 已補寫");
                iOut("· 名片：" + aCardMsg + "（讀名片的一方靠它找到執行器與心跳）");
            }
            else iErr("⚠ " + aCardMsg);
        }
        // 「名片上是我」＝ 資料根單例工作（Discord／酒保／每日結算）的資格；每 OwnerCheckSeconds 重量一次（見 CheckCardOwner）。
        var aOwner = new CardOwnerState { IsOwner = aCard != null && IsCardMine(aEndpointDataRoot!, aCard) };

        // 延後發文匣（TASK-0312）只歸酒館那顆 —— alter 配對的訊息到點由它投回自己的 tavern lane。
        bool aFlushDeferred = string.Equals(aServerId, SCP_ServerIds.Tavern, StringComparison.Ordinal);

        // Discord Inbound（TASK-0316 ④）只歸酒館那顆 —— 它是酒館的唯一寫入端（Tim 2026-09-28：收發綁在酒館 Server）。
        //   開關在 discord_config.json，每一圈讀；這裡只決定「這顆有沒有資格跑」。
        bool aRunDiscordIn = aFlushDeferred && aEndpointDataRoot != null;

        // 每日結算（結帳／保管費／轉券／匯率，TASK-0315）只歸 main 那一顆 —— 扣繳是 main 的 Cmd（銀行的單一寫入端），
        //   兩顆都掛的話同一天會跑兩趟（冪等擋得住錢，擋不住多貼一則公告）。
        // ⚠ 解析不出資料根 ⇒ 不掛並**說出來**：靜默的話症狀是「今天沒有結算公告」，而 Server 明明開著。
        // 主頻道（Tim 2026-09-28，TASK-0319）：不存在就建 —— 放在 Server 啟動，⇒ 沒有人開後台時發文前它也一定在。
        if (aEndpointDataRoot != null
            && SCP.Core.Tavern.SCP_TavernChannels.EnsureMainChannel(aEndpointDataRoot, out bool aMainCreated) && aMainCreated)
            iOut($"· 主頻道 `{SCP.Core.Tavern.SCP_TavernChannels.MainChannelId}` 不存在 ⇒ 已自動建立");
        bool aRunOvernight = string.Equals(aServerId, SCP_ServerIds.Default, StringComparison.Ordinal) && aEndpointDataRoot != null;
        if (string.Equals(aServerId, SCP_ServerIds.Default, StringComparison.Ordinal) && aEndpointDataRoot == null)
            iErr("⚠ 解析不出資料根 ⇒ **每日結算沒有掛上**（今天不會有人跑保管費）");
        else if (aRunOvernight)
            iOut("· 每日結算：由本顆負責（UTC 跨日後跑一次；狀態檔在銀行根的 " + SenateOvernightJob.StateFileName + "）");
        if (aFlushDeferred)
            foreach (string aOrphan in SenateTavernDeferred.Orphans(aServerRoot))
                iErr("⚠ 延後發文匣有上次認領了、不知道送出去沒的一則：" + aOrphan
                     + " —— ⛔ 不自動重送（可能已經發了）；對照酒館後手動處理");

        if (aCard != null && !aOwner.IsOwner && (aRunDiscordIn || aRunOvernight))
            iErr("⚠ 名片上不是本顆 ⇒ Discord／酒保／每日結算**先不跑**（TASK-0468）；名片空出來或變成遺物時會補寫並接手。");

        string aExitWhy;
        var aSinceOwnerCheck = Stopwatch.StartNew();
        var aSinceRegistryCheck = Stopwatch.StartNew();
        int aBeatFails = 0;
        try
        {
            while (true)
            {
                aHb.BeatAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                // TASK-0533：這一拍寫不進去（換檔被別的行程開著擋住、重試也沒過）⇒ 跳過、記一行，下一拍再寫。
                // 🩸 原本沒接 ⇒ UnauthorizedAccessException 打穿主迴圈，整顆 Server 掛掉（10-13 七次、10-14 早上三次）。
                string? aBeatErr = TryBeat(aHbPath, SCP_JsonWriter.Write(aHb.ToJson()) + "\n");
                if (aBeatErr == null)
                {
                    if (aBeatFails > 0) iOut($"✓ 心跳恢復（之前連續 {aBeatFails} 拍沒寫成）");
                    aBeatFails = 0;
                }
                else
                {
                    aBeatFails++;
                    if (aBeatFails == 1)
                        iErr($"⚠ 心跳這一拍沒寫成，跳過、下一拍再寫：{aBeatErr}");
                    else if (aBeatFails % BeatFailLoudEvery == 0)
                        iErr($"🔴 心跳已經連續 {aBeatFails} 拍沒寫成（約 {aBeatFails * HeartbeatIntervalMs / 1000.0:0.#} 秒）"
                             + $" ⇒ 讀心跳的一方會判成過期（門檻 {HeartbeatStaleSeconds:0.#} 秒）。最後一次：{aBeatErr}");
                }
                if (aCancel) { aExitWhy = "Ctrl+C"; break; }
                // 登記檔只在啟動時寫一次；被別人刪掉的話整台機器都會說「Server 沒在跑」，直到重啟 ⇒ 自己看著、不見了就補。
                if (aSinceRegistryCheck.Elapsed.TotalSeconds >= RegistryCheckSeconds)
                {
                    aSinceRegistryCheck.Restart();
                    if (SCP_ProcessRegistry.RestoreIfMissing(aRec))
                        iErr($"⚠ 登記檔不見了 ⇒ 已補回：{aRec.SourceFile}（有人刪了它；Server 一直都在跑）");
                }
                if (aCard != null && aSinceOwnerCheck.Elapsed.TotalSeconds >= OwnerCheckSeconds)
                {
                    aSinceOwnerCheck.Restart();
                    bool aWasOwner = aOwner.IsOwner;
                    CheckCardOwner(aEndpointDataRoot!, aCard, aOwner, iOut, iErr);
                    // 失去名片那一刻主動斷 Gateway —— 不斷的話它會一直連著、照樣收訊息（Inbound 不再 Tick 也擋不住已經開著的連線）
                    if (aWasOwner && !aOwner.IsOwner && aRunDiscordIn) { try { SenateDiscordGateway.Stop("名片上不是本顆（TASK-0468）"); } catch { } }
                    // 跨主機連線同理：埠與連線不收掉的話，失去名片的這顆會繼續收對面的訊息
                    if (aWasOwner && !aOwner.IsOwner && aRunDiscordIn) { try { SenatePeerJob.Stop(); } catch { } }
                }
                if (File.Exists(aStopReq))
                {
                    // 先消費掉請求：不刪的話下一圈又命中，而使用者會看到同一段排乾訊息一直重印。
                    TryDelete(aStopReq);
                    if (DrainBeforeExit(aExecutor, aHb, aHbPath, iOut, iErr))
                    {
                        aExitWhy = "收到 `senate server stop` 的請求";
                        break;
                    }
                    // (乙)：排不乾 ⇒ **拒絕退出**，回到服務迴圈繼續跑。
                    // ⛔ 不硬切：被切的那條會在下一顆 Server 啟動時續跑 ＝ 那筆 cmd 做第二次。
                    continue;
                }
                if (aRunOvernight && aOwner.IsOwner)
                {
                    // 每日結算（TASK-0315）：這一格只看時間，到期才起背景工作 ⇒ ⛔ 不擋服務迴圈與心跳。
                    try { SenateOvernightJob.Tick(aEndpointDataRoot!, iOut, iErr); }
                    catch (Exception e) { iErr("⚠ 每日結算這一圈沒看成（" + e.GetType().Name + "：" + e.Message + "）—— 下一圈再試"); }
                    // ⛔ 任務單同步（sync.tasks）**不掛在這裡**：經 WMI 起的 Server 一跑 git 同步就被 Defender 的行為偵測整顆砍掉
                    //   （2026-10-22，Repo_Sync §0）⇒ git 一律在 CLI 那一邊（`task` 寫單、`tasks` 讀單前、`task-sync`）。
                }
                if (aFlushDeferred)
                {
                    // 先投再 Tick：投進去的那一則這一圈就會被執行器看到。單筆失敗在 FlushDue 裡回報，⛔ 不讓它打掛服務迴圈。
                    try { SenateTavernDeferred.FlushDue(aServerRoot, DateTime.UtcNow, iOut); }
                    catch (Exception e) { iErr("⚠ 延後發文匣這一圈沒掃成（" + e.GetType().Name + "：" + e.Message + "）—— 下一圈再試"); }
                }
                if (aRunDiscordIn && aOwner.IsOwner)
                {
                    // 背景執行緒做網路與寫入 ⇒ ⛔ 不擋心跳；錯誤在 Job 裡節流回報。
                    try { SenateDiscordInboundJob.Tick(aEndpointDataRoot!, iRepoRoot, iOut, iErr); }
                    catch (Exception e) { iErr("⚠ Discord Inbound 這一圈沒看成（" + e.GetType().Name + "：" + e.Message + "）—— 下一圈再試"); }
                    // Outbound（TASK-0316 ③）同一顆：酒館寫入端就在這裡，送的是它剛寫下的東西
                    try { SenateDiscordOutboundJob.Tick(aEndpointDataRoot!, iOut, iErr); }
                    catch (Exception e) { iErr("⚠ Discord Outbound 這一圈沒看成（" + e.GetType().Name + "：" + e.Message + "）—— 下一圈再試"); }
                    // 酒保（TASK-0365）同一顆：被 @／[help] 時回一句；LLM 生成在背景執行緒，⛔ 不擋心跳。開關在酒保設定檔，每一輪讀。
                    try { SenateBartenderJob.Tick(aEndpointDataRoot!, iOut, iErr); }
                    catch (Exception e) { iErr("⚠ 酒保這一圈沒看成（" + e.GetType().Name + "：" + e.Message + "）—— 下一圈再試"); }
                    // 跨主機連線（TASK-0011）同一顆：對面的訊息要寫進酒館，而酒館的寫入端就在這裡。開關在 peer_config.json，每一輪讀。
                    SenatePeerJob.NoteInServer = true;   // 這裡是酒館 Server ⇒ 收到公告／接上時可以在酒館留一則系統訊息
                    try { SenatePeerJob.Tick(aEndpointDataRoot!, iOut, iErr); }
                    catch (Exception e) { iErr("⚠ 跨主機連線這一圈沒看成（" + e.GetType().Name + "：" + e.Message + "）—— 下一圈再試"); }
                }
                aExecutor.Tick();
                Thread.Sleep(HeartbeatIntervalMs);
            }
        }
        finally
        {
            Console.CancelKeyPress -= aOnCancel;
            // Bot 轉離線要**主動**斷 Gateway —— 不斷的話 Discord 要等心跳逾時，綠點會殘留幾十秒
            if (aRunDiscordIn) { try { SenateDiscordGateway.Stop("Server 收工"); } catch { } }
            if (aRunDiscordIn) { try { SenatePeerJob.Stop(); } catch { } }   // 跨主機連線：線收掉、通道子行程關掉
            if (SenateOvernightJob.IsRunning)
                iErr("⚠ 每日結算正跑到一半就收工 —— 扣繳還沒成功的話狀態沒推進，下一顆 Server 起來會重跑那一天（冪等）；"
                     + "已經扣完的話狀態已落盤（推進在貼公告**之前**），⚠ 那一則公告可能沒貼出去 —— 看 `overnight_job_last.md`");
            // Ctrl+C 那條走到這裡時還沒排乾過（使用者要求立刻停，不能拒絕他）——
            // 仍然給它同一個上限，**但排不乾就照實說**，不假裝收尾乾淨。
            int aLeft = aExecutor.RunningLaneCount == 0
                        ? 0
                        : aExecutor.Drain(TimeSpan.FromSeconds(DrainMaxSeconds),
                                          aLanes => BeatAndReport(aHb, aHbPath, aLanes, iOut));
            if (aLeft == 0 && aExecutor.Completed > 0) iOut($"· 執行器收尾：本次共跑 {aExecutor.Completed} 筆");
            ServerContext.InServer = false;
            ServerContext.ServerId = "";
            // 三件遺物一起收；任何一件收不掉都要說 —— 留下來的心跳檔會讓下一次 status 讀到一個「剛剛還在跳」的假象。
            TryDelete(aHbPath, iErr);
            TryDelete(aStopReq, iErr);
            // 名片是第四件遺物。⚠ 刪不掉要說：留下來的名片讀起來像「有一顆 Server」，
            //   而下一個人要再去讀心跳才分得出那是遺體 —— 那一步不是每個呼叫端都會做。
            // ⚠ 只刪自己的（TASK-0468）：名片上是別顆時，刪掉的會是**還在跑的那顆**的名片。
            if (aEndpointDataRoot != null)
            {
                (bool aDelOk, string aDelMsg) = SCP_ServerEndpoint.Delete(aEndpointDataRoot, aServerId, aSelf.Id, aHb.StartedAtUtc);
                if (!aDelOk) iErr("⚠ " + aDelMsg);
                else if (aDelMsg.StartsWith("名片上是別顆", StringComparison.Ordinal)) iOut("· " + aDelMsg);
            }
            SCP_ProcessRegistry.Unregister(aSelf.Id, TagFor(aServerId));
        }
        iOut($"· Server [{aServerId}] 已停（{aExitWhy}）　pid={aSelf.Id}");
        return 0;
    }

    /// <summary>
    /// 這顆 Server 服務的 AgentCommands 資料根。<c>null</c> ＝ 解析不出來（沒設定／目錄不存在）。
    /// <para>⚠ **資料根只有一組**（Tim 2026-08-31）⇒ 這裡不挑、不猜，解析不出來就回 null 讓呼叫端出聲。</para>
    /// <para>走唯一入口 `SenatePathBinding.ResolveDataRoot`（TASK-0390）。
    /// 拿不到資料根的話：沒有端點卡、夜間結算／Discord／酒保全停。</para>
    /// </summary>
    public static string? TryResolveDataRoot(string iRepoRoot)
    {
        try
        {
            string? aRoot = SenatePathBinding.ResolveDataRoot(SenateConfig.Load(SenateConfig.DefaultPath(iRepoRoot)), out _);
            return aRoot != null && Directory.Exists(aRoot) ? aRoot : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>多久重量一次「名片上是不是我」（秒）。⚠ 不是每圈：每圈讀一次資料根上的檔是 2 次 IO／500ms，而名片幾乎不會變。</summary>
    public const double OwnerCheckSeconds = 5.0;

    /// <summary>每隔幾秒看一次自己的登記檔還在不在（見 <see cref="SCP_ProcessRegistry.RestoreIfMissing"/>）。</summary>
    public const double RegistryCheckSeconds = 5.0;

    /// <summary>「名片上是我」的狀態 —— 只在**轉換**時出聲（TASK-0468 驗收：不是名片上那顆時只警告一次）。</summary>
    public sealed class CardOwnerState
    {
        public bool IsOwner;
    }

    /// <summary>名片上是不是這一顆（pid＋啟動時刻）。讀不開 ⇒ false。</summary>
    public static bool IsCardMine(string iDataRoot, SCP_ServerEndpointInfo iMine)
    {
        SCP_ServerProbe p = SCP_ServerEndpoint.Probe(iDataRoot, iMine.ServerId);
        return p.Info != null && p.Info.IsSameServer(iMine.Pid, iMine.StartedAtUtc);
    }

    /// <summary>
    /// 重量一次名片主人，更新 <paramref name="ioState"/>；只在轉換時出聲。
    /// <para>· 名片是我 ⇒ owner。</para>
    /// <para>· 名片**不在**或是**遺體** ⇒ 握著資料根單例鎖的就是我 ⇒ 補寫回去、接手（🩸 舊 exe 收工時會一律刪名片，刪的可能是我的）。</para>
    /// <para>· 名片上是**另一顆活著的** ⇒ 不是我 ⇒ 資料根單例工作停手（防沒有資料根鎖的舊 exe）。</para>
    /// <para>· 讀不開 ⇒ 不知道 ⇒ **維持原判**（⛔ 不因為讀到半張就翻來翻去）。</para>
    /// </summary>
    public static void CheckCardOwner(string iDataRoot, SCP_ServerEndpointInfo iMine, CardOwnerState ioState,
                                      Action<string> iOut, Action<string> iErr)
    {
        SCP_ServerProbe p = SCP_ServerEndpoint.Probe(iDataRoot, iMine.ServerId);
        bool aNow;
        string aWhy = "";
        if (p.Info != null && p.Info.IsSameServer(iMine.Pid, iMine.StartedAtUtc)) aNow = true;
        else if (p.State == SCP_ServerLiveness.NoEndpoint || p.State == SCP_ServerLiveness.StaleHeartbeat)
        {
            (SCP_EndpointWrite aRes, string aMsg) = SCP_ServerEndpoint.Write(iDataRoot, iMine);
            aNow = aRes == SCP_EndpointWrite.Written;
            aWhy = (p.State == SCP_ServerLiveness.NoEndpoint ? "名片不見了" : "名片是遺體（" + SCP_ServerEndpoint.Describe(p) + "）")
                   + (aNow ? " ⇒ 我握著資料根單例鎖 ⇒ 已補寫" : " ⇒ 補寫失敗：" + aMsg);
        }
        else if (p.State == SCP_ServerLiveness.Alive) { aNow = false; aWhy = "名片上是另一顆活著的：" + SCP_ServerEndpoint.Describe(p); }
        else return;

        if (aNow == ioState.IsOwner)
        {
            if (aWhy.Length > 0 && aNow) iOut("· " + aWhy);   // 補寫了但本來就是 owner（名片被刪又補回）⇒ 說一聲
            return;
        }
        ioState.IsOwner = aNow;
        if (aNow) iOut($"· 名片上是本顆了（{aWhy}）⇒ Discord／酒保／每日結算**恢復**");
        else iErr($"⚠ {aWhy} ⇒ 本顆的 Discord／酒保／每日結算**停手**（TASK-0468：同一棵資料根上同一個 id 只跑一份）。"
                  + "收掉那一顆，或收掉本顆。");
    }

    /// <summary>單例鎖等多久（毫秒）。短 —— 這道鎖只保護「檢查＋登記」那一瞬間，等久了代表對方是**在跑**不是在啟動。</summary>
    public const int SingletonLockWaitMs = 3000;

    /// <summary>某顆 Server（pid）的啟動 log 路徑 —— 自動啟動那側要指得出**哪一份**。</summary>
    public static string StartLogPath(string iRepoRoot, string iServerId, int iPid)
        => Path.Combine(SenatePaths.RuntimeDir(iRepoRoot),
                        $"_server_start{SCP_ServerIds.Suffix(iServerId)}_{iPid}.log");

    /// <summary>
    /// 拿單例鎖：獨佔開檔（<see cref="FileShare.None"/>），**握著 handle ＝ 持有鎖**，
    /// process 死掉由 OS 釋放（⛔ 所以沒有 stale lock 要偵測，也不必猜 pid）。
    /// <para>拿不到回 null，<paramref name="oWhy"/> 一定有話說。檔案本身留著沒關係 —— 鎖是 handle 不是檔案存在。</para>
    /// </summary>
    static FileStream? TryAcquireSingletonLock(string iRepoRoot, string iServerId, out string oWhy)
    {
        oWhy = "";
        string aPath = SenatePaths.ServerSingletonLock(iRepoRoot, iServerId);
        try { Directory.CreateDirectory(SenatePaths.RuntimeDir(iRepoRoot)); }
        catch (Exception e) { oWhy = $"建不了 runtime 目錄：{e.Message}"; return null; }

        var aSw = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var aFs = new FileStream(aPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                // 寫 pid 純粹是給人看的（誰握著）—— ⛔ 互斥不靠它，靠的是這個 handle。
                try
                {
                    byte[] aBytes = System.Text.Encoding.UTF8.GetBytes(
                        Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "\n");
                    aFs.SetLength(0);
                    aFs.Write(aBytes, 0, aBytes.Length);
                    aFs.Flush();
                }
                catch (Exception) { /* 寫不進去不影響互斥；不要為了一行註解放掉鎖 */ }
                return aFs;
            }
            catch (IOException e)
            {
                if (aSw.ElapsedMilliseconds >= SingletonLockWaitMs)
                {
                    oWhy = $"{aPath} 被占用超過 {SingletonLockWaitMs} ms（{e.GetType().Name}）";
                    return null;
                }
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException e)
            {
                oWhy = $"沒有權限開 {aPath}：{e.Message}";
                return null;
            }
        }
    }

    /// <summary>
    /// 收到 stop 請求後排乾。排乾了回 true（可以退）；上限到了還沒排乾回 false（**拒絕退出**）。
    /// </summary>
    static bool DrainBeforeExit(ServerExecutor iExecutor, ServerHeartbeat iHb, string iHbPath,
                                Action<string> iOut, Action<string> iErr)
    {
        if (iExecutor.RunningLaneCount == 0) return true;

        iOut($"· 收到停止請求 ⇒ **停止收新工作**，等手上的 {iExecutor.RunningLaneCount} 條 lane 跑完"
             + $"（上限 {DrainMaxSeconds}s）…");
        int aLeft = iExecutor.Drain(TimeSpan.FromSeconds(DrainMaxSeconds),
                                    aLanes => BeatAndReport(iHb, iHbPath, aLanes, iOut));
        if (aLeft == 0)
        {
            iOut("· 已排乾（0 lane 在跑）⇒ 退出");
            return true;
        }

        // ⛔ 這裡**刻意不退**。硬切的話那條 lane 的 .running 會留著、下一顆 Server 翻回 pending 續跑
        //    ⇒ 同一筆 cmd 被執行第二次；若它是扣款而且沒帶冪等鍵，那就是扣兩次。
        iErr($"✗ **拒絕退出**：{aLeft} 條 lane 還在跑 —— {string.Join(", ", iExecutor.RunningLanes)}");
        iErr("  Server 仍在服務（已重新開始收工作）。出口三選一：");
        iErr("   ① 等那幾條跑完，再送一次 `senate server stop`");
        iErr("   ② 去看它們在跑什麼：`<Server 根>/queues/<lane>/*.running`");
        iErr("   ③ 真的要現在停 ⇒ `senate server stop` 等不到會 kill（⚠ 被切的那筆下次會**再跑一次**）");
        return false;
    }

    /// <summary>排乾期間每一圈：跳心跳（不跳會被 stop 那側判掛掉而 kill）＋ 每 2 秒印一次還在跑的是誰。</summary>
    static void BeatAndReport(ServerHeartbeat iHb, string iHbPath, IReadOnlyList<string> iLanes,
                              Action<string> iOut)
    {
        iHb.BeatAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        // 排乾期間心跳寫不出去不該打斷排乾；stop 那側會自己判過期
        TryBeat(iHbPath, SCP_JsonWriter.Write(iHb.ToJson()) + "\n");

        // 印得太密會把真正的訊息洗掉；2 秒一次夠人看見「它在動，不是卡住」。
        DateTime aNow = DateTime.UtcNow;
        if ((aNow - s_LastDrainReportUtc).TotalSeconds < 2.0) return;
        s_LastDrainReportUtc = aNow;
        iOut($"  … 還在跑 {iLanes.Count} 條：{string.Join(", ", iLanes)}");
    }

    static DateTime s_LastDrainReportUtc = DateTime.MinValue;

    // ── stop ──────────────────────────────────────────────────────────

    /// <summary>
    /// 請 Server 自己退；<see cref="StopGraceMs"/> 內沒退才 kill（身分驗證過的才 kill）。
    /// 沒有在跑 ⇒ exit 0（冪等：build 腳本每次都呼叫它）。
    /// </summary>
    public static int Stop(string iRepoRoot, string iServerId, Action<string> iOut, Action<string> iErr)
    {
        string aServerId;
        try { aServerId = SCP_ServerIds.Normalize(iServerId); }
        catch (ArgumentException e) { iErr("✗ " + e.Message); return 2; }

        ServerStatus aStatus = Probe(iRepoRoot, aServerId);
        if (aStatus.Alive == null)
        {
            if (aStatus.Unverifiable.Count > 0)
            {
                iErr($"⚠ 沒有 Alive 的 Server，但有 {aStatus.Unverifiable.Count} 筆身分驗不出來的記錄 —— 沒動它們（不能 kill 認不出來的東西）。");
                return 1;
            }
            iOut($"· Server [{aServerId}] 沒在跑（沒有東西要停）。");
            // 遺物順手清：沒有活著的 Server 而心跳檔還在 ⇒ 那是上一顆沒收乾淨的。
            if (File.Exists(SenatePaths.ServerHeartbeat(iRepoRoot, aServerId)))
            {
                TryDelete(SenatePaths.ServerHeartbeat(iRepoRoot, aServerId), iErr);
                iOut("· 清掉一份殘留的心跳檔（沒有活著的 Server 對得上它）。");
            }
            return 0;
        }

        SCP_ProcessRecord aRec = aStatus.Alive;
        string aStopReq = SenatePaths.ServerStopRequest(iRepoRoot, aServerId);
        WriteAtomic(aStopReq, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\n");
        iOut($"· 已送出停止請求 → pid={aRec.Pid}，等最多 {StopGraceMs / 1000} 秒…");

        // 🩸 (乙) 的代價落在這裡（TASK-0209 A6）：Server 那側收到請求後會**先排乾**（上限
        //    DrainMaxSeconds），而排乾期間它是活的、心跳照跳。若這裡照舊只等 StopGraceMs 就 kill，
        //    **排乾會被自己的 stop 指令硬切掉** —— 那比不排乾更糟（下一顆 Server 會把那筆重跑一次）。
        //    ⇒ 判準改成「**它還在跳心跳就繼續等**」，而不是「等夠 N 秒就砍」：
        //      · 心跳新鮮 ＝ 它活著而且在做事 ⇒ 等（最多 StopGraceMs + 排乾上限，留一點餘裕）
        //      · 心跳過期 ＝ 它真的卡死了 ⇒ 才 kill
        //    ⚠ 「還在排乾」與「卡死了」在 registry 那一層**同形**（兩者都是 Alive）——
        //      分得開它們的只有心跳的新鮮度。
        int aMaxWaitMs = StopGraceMs + (DrainMaxSeconds + 5) * 1000;
        var aSw = Stopwatch.StartNew();
        bool aSaidDraining = false;
        while (aSw.ElapsedMilliseconds < aMaxWaitMs)
        {
            Thread.Sleep(200);
            if (SCP_ProcessRegistry.Validate(aRec) == SCP_ProcessStatus.Dead)
            {
                iOut($"✓ Server 已自行退出（pid={aRec.Pid}，{aSw.ElapsedMilliseconds} ms）");
                TryDelete(aStopReq);
                return 0;
            }
            if (aSw.ElapsedMilliseconds < StopGraceMs) continue;

            // 過了基本寬限還沒退 ⇒ 看它是不是還在跳（在排乾），而不是直接砍。
            ServerStatus aNow = Probe(iRepoRoot, aServerId);
            double? aAge = aNow.Heartbeat?.AgeSeconds();
            if (aAge != null && aAge.Value <= HeartbeatStaleSeconds)
            {
                if (!aSaidDraining)
                {
                    aSaidDraining = true;
                    iOut($"· 它還在跳心跳（{aAge.Value:0.0}s 前）⇒ 判定**正在排乾**，繼續等"
                         + $"（最多再 {(aMaxWaitMs - StopGraceMs) / 1000} 秒；那一側會印還在跑的 lane）");
                }
                continue;
            }
            iErr($"⚠ 心跳{(aAge == null ? "讀不到" : $"已過期 {aAge.Value:0.0}s")} ⇒ 不是在排乾，是停住了。");
            break;
        }

        // 等不到 ⇒ kill。KillRegistered 會再做一次身分複驗，PID 易主就拒絕。
        // ⚠ 被 kill 的那條 lane 的 `.running` 會留著 ⇒ 下一顆 Server 啟動時翻回 pending **續跑**
        //   ＝ 那筆 cmd 會被執行第二次。沒帶冪等鍵的寫入端要當成「可能做了兩次」處理。
        if (SCP_ProcessRegistry.KillRegistered(aRec, out string aErr))
        {
            iOut($"✓ Server 沒在 {aSw.ElapsedMilliseconds / 1000} 秒內自退，已 kill（pid={aRec.Pid}）"
                 + "　⚠ 手上那筆 cmd 會在下一顆 Server 啟動時**再跑一次**");
            TryDelete(SenatePaths.ServerHeartbeat(iRepoRoot, aServerId), iErr);
            TryDelete(aStopReq);
            return 0;
        }
        iErr($"✗ 停不掉：{aErr}（pid={aRec.Pid}）");
        return 1;
    }

    // ── 內部 ──────────────────────────────────────────────────────────

    /// <summary>
    /// 先寫暫存再換檔 —— 讀的人不會讀到半個 json。換檔走 <see cref="SCP.Core.Io.SCP_SharedFile.Replace"/>（TASK-0533）：
    /// 目標這一瞬間被別的行程開著 ⇒ 有上限地重試；試完還是不行、或別種錯 ⇒ 丟 IOException（訊息帶路徑）。暫存檔在失敗時收掉。
    /// <para>🩸 原本是 <c>File.Move(tmp, path, overwrite: true)</c>：目標被開著又沒給 Delete 共享時丟 UnauthorizedAccessException，不重試。</para>
    /// </summary>
    static void WriteAtomic(string iPath, string iText, int iMaxAttempt = SCP.Core.Io.SCP_SharedFile.DefaultReplaceAttempts)
    {
        string aTmp = iPath + ".tmp";
        File.WriteAllText(aTmp, iText);
        try { SCP.Core.Io.SCP_SharedFile.Replace(aTmp, iPath, iMaxAttempt); }
        catch { TryDelete(aTmp); throw; }
    }

    /// <summary>
    /// 心跳換檔最多試幾次：5 次 ⇒ 間隔 10＋20＋40＋80 ＝ 150 ms 就放棄這一拍（下一拍 0.5 秒後再寫）。
    /// <para>🩸 用預設的 8 次時，心跳檔一直被開著的那一拍量到 1.7–1.9 秒（機器忙時 5.7 秒）才回來 —— 比過期門檻 4 秒還長，
    /// 而那一拍等下去也不會比下一拍好（TASK-0533 淨室 ②）。</para>
    /// </summary>
    public const int BeatReplaceAttempts = 5;

    /// <summary>
    /// 心跳寫一拍：成功回 null，寫不成回一句原因（⛔ 不丟 —— 服務迴圈不能因為一拍心跳掛掉；TASK-0533）。
    /// <para>只吞 IO 與權限這兩類（換檔被擋、暫存檔被擋）；別種例外照丟，那是程式錯，要看得到。</para>
    /// </summary>
    public static string? TryBeat(string iPath, string iText)
    {
        try { WriteAtomic(iPath, iText, BeatReplaceAttempts); return null; }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return e.GetType().Name + "：" + e.Message; }
    }

    static void TryDelete(string iPath, Action<string>? iErr = null)
    {
        try { if (File.Exists(iPath)) File.Delete(iPath); }
        catch (Exception e) { iErr?.Invoke($"⚠ 刪不掉 {iPath}：{e.GetType().Name}: {e.Message}"); }
    }
}
