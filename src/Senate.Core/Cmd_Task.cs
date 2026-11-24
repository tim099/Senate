// 區塊職責：`senate cmd task` —— 任務單**寫入**的入口（TASK-0349）。讀取（list／show／kanban）走 `senate cmd tasks`。
// 物理意義：形狀同酒館那條（`tavern-post` 組訊息 → `tavern-write` 寫入）：
//             ① 本入口：驗參數（每個 op 的必填＋白名單）、claim 帶 scope 時先開 Coding 場
//             ② `task-write`（Senate Server，唯一寫入端）：配號、讀改寫、閘與狀態機（`SCP_TaskOps`）
//             ③ 本入口：落回傳檔、發酒館通知（`SCP_ITavernPostGateway`）、wrapup 的 why 寫進工作記憶（`SCP_WorkMemory`）
//           ⇒ `senate cmd commit` 推單、晚安寫 skip、後台頁全部走這一支。
// 數值影響：一次呼叫 ＝ 一次 Server round-trip ＋ 每則通知一次酒館寫入 ＋（有 why 時）一筆工作記憶。
//           回傳檔 `letters/<P>/cmd/task_<op>.md`。
//
// ⚠ 結果四態（照 `tavern-post`）：exit 0 已寫（或 dry-run／冪等零寫入，看 `🔢 wrote`）／
//   exit 1 被閘擋下（**零寫入**，原因在回傳檔）／exit 6 **確定沒寫**（寫入端沒收到，重跑安全）／
//   exit 7 **不知道**（送出了但等不到回執）⇒ ⛔ 先 `senate cmd tasks --arg index=<n>` 回讀，別直接重打。
// ⚠ Task Server 在別台（`peer_config.json` 的 `task_server` 是別台的節點 id，FAR-53）⇒ ② 之後改走 `peer-rpc`：
//   整筆 `task` 送到那一台跑（寫單、通知、記憶都在那一台），結果傳回來；⛔ 本機不寫、不跑 sync.tasks、不再發一次通知。
//   送不到 ⇒ exit 6（確定沒寫）；送出了沒等到 ⇒ exit 7（不知道）；那一台擋下 ⇒ exit 1。claim 帶 scope 的 Coding 場照樣開在本機。
// ⚠ 寫完之後的附帶效果（通知、記憶）失敗**只是警告**：單子已經寫好了，⛔ 不能讓 exit code 說「失敗」
//   （照直覺重打會再寫一次 —— 留言多一則、勾選多一格）。
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SCP.Core.Cmd;
using SCP.Core.WorkMemory;
using SCP.Core.Letters;
using SCP.Core.Paths;
using SCP.Core.Session;
using SCP.Core.Tasks;

namespace Senate.Core;

public sealed class Cmd_Task : SCP_Cmd
{
    public override string Name => "task";
    public override string Category => SCP_CmdCategory.Task;

    public override string Summary =>
        "任務單寫入（create／claim／assign／unassign／update／comment／check／link／resolve／commit／sweep／wrapup）"
        + "—— 寫入端是 Senate Server；讀取走 `tasks`";

    public override string Details =>
        "打錯參數名 ⇒ exit 2 並列出該 op 認得的鍵（⛔ 不靜默吃掉）。\n"
        + "⚠ 結果四態：0 已寫（dry-run／冪等看 🔢 wrote）／1 閘擋下（零寫入）／6 確定沒寫（重跑安全）／7 **不知道**（⛔ 先回讀）。\n"
        + "⚠ 長內文（criteria／description／evidence／body／progress／why）一律 `--arg-file`。\n"
        + "⚠ claim 帶 `scope` ＝「我現在要動工」：先開 Coding 場（或綁到現有那一場），開不了就**不認領**。\n"
        + "⚠ 寫完才發酒館通知與寫工作記憶 —— 那兩件失敗只是警告，單子已經寫好了（⛔ 別因此重打）。";

    public override string Example =>
        SCP_CmdRegistry.Invoke("task --arg op=comment --arg persona=Template --arg index=349 --arg-file body=D:/tmp/c.md");

    // 參數聯集（每個 op 認得哪幾格在 SCP_TaskOps.Known；這裡宣告全部 ⇒ CLI 的未知參數預檢擋得住拼錯的名字）
    static readonly (string name, string desc)[] OpArgs =
    {
        ("index", "單號（收 TASK-0008 / 8 / 0008）"),
        ("title", "標題（create 必填；update 改寫）"),
        ("type", "feature|improvement|refactor|spike|subtask|bug|epic|asset（create；預設 feature；asset ＝ 美術素材：要另外畫圖片、圖示的任務；update 可以改，改成 bug 要另開 create）"),
        ("priority", "urgent|high|normal|low"),
        ("severity", "none|blocking|wrong|annoying（bug 預設 wrong）"),
        ("status", "create／update 設定值；resolve 用 done|cancelled"),
        ("criteria", "驗收標準（create 必填、bug 可省；update ＝ **整段覆寫**）。走 --arg-file"),
        ("description", "任務描述（update ＝ 整段覆寫）。走 --arg-file"),
        ("evidence", "bug 單的硬證＋讀數怎麼拿到的（type=bug create 必填）。走 --arg-file"),
        ("milestone", "里程碑"),
        ("project", "專案（create／update；比母單更上一層，例：Blockside）。跟既有專案只差大小寫會被擋；子單沒標時讀的人算它跟著母單（TASK-0618）"),
        ("epic_id", "父單（create；之後改用 op=link subtask_of）"),
        ("tags", "逗號分隔"),
        ("memory_topic", "工作記憶主題"),
        ("memory_archived_commit", "update：記憶歸檔後的 commit sha"),
        ("unset", "update：顯式清空欄位（memory_topic / memory_archived_commit / milestone / project，逗號分隔）"),
        ("allow_shrink", "update：criteria／description 整段縮水時的顯式放行（1）"),
        ("role", "dev|design|qa|pm|reviewer|sound|art（claim／assign 預設 dev）"),
        ("scope", "claim：施工範圍（絕對路徑，多段用 |）—— 給了＝認領＋開 Coding 場＋綁單"),
        ("target_persona", "assign／unassign 的對象"),
        ("replace", "assign：1 ＝ 換角色（先拿掉這個人既有的其他角色）"),
        ("body", "comment 內容。走 --arg-file"),
        ("criteria_index", "check：**未勾清單**的 1-based 序號（逗號分隔）；不帶 ＝ dry-run"),
        ("expect_text", "check：序號那一行的前綴（多筆用 | 分隔）—— 序號會位移、文字不會"),
        ("target", "link 的對方單號"),
        ("op_link", "link：blocked_by|blocks|subtask_of|has_subtask|related_to（預設 blocked_by）"),
        ("remove", "link：1 ＝ 解除該關聯"),
        ("note", "resolve 的結單說明"),
        ("qa_note", "resolve：代 QA 結單時的驗收紀錄；check：代簽的理由（名單與 [signer:] 放行、簽名註明代簽 —— 給人在後台頁用，⛔ agent 不帶）"),
        ("confirm", "resolve／sweep：1 才真的寫"),
        ("sha", "commit：commit SHA"),
        ("mode", "commit：fixes|refs（預設 fixes —— 會推狀態）"),
        ("assignee", "sweep：只看某人參與的單"),
        ("progress", "wrapup：還剩什麼、下一步從哪接（必填）。走 --arg-file"),
        ("why", "wrapup：為什麼卡住／試過什麼不行 ⇒ 寫進工作記憶（選填）。走 --arg-file"),
        ("memory_type", "wrapup 的 why：pitfall|decision|knowhow（預設 pitfall）"),
        ("reason", "wrapup_skip：跳過收工的理由（晚安用）"),
    };

    public override IReadOnlyList<SCP_CmdArgSpec> ArgSpecs
    {
        get
        {
            var aSpecs = new List<SCP_CmdArgSpec>
            {
                new SCP_CmdArgSpec("op", "寫入 op", iRequired: true, iChoices: SCP_TaskOps.WriteOps),
                new SCP_CmdArgSpec("persona", "動手的人。⚠ **一律顯式**（時間線與署名是它）", iRequired: true),
                new SCP_CmdArgSpec("data_root", "直接指定 AgentCommands 資料根（給了就不解析 project；commit／晚安這類已經知道資料根的呼叫端用）"),
                new SCP_CmdArgSpec("timeout", "等任務寫入端回執的秒數（預設 60）"),
                new SCP_CmdArgSpec("push", "now（預設）｜later ＝ 寫完在本機提交就回來：推送與酒館通知交給呼叫端（回 `notices_json`、`notify_deferred=1`，"
                    + "之後叫 `Cmd_Task.FinishDeferred`）—— 給後台頁排隊連寫用，⛔ agent 不帶（不帶 ⇒ 通知沒人發）", iChoices: new[] { "now", "later" }),
                new SCP_CmdArgSpec("pull_every", "秒：距上次抓遠端不到這麼久就不抓（排隊連寫時只抓第一筆）。create 一律照抓（配號要看到遠端最新號碼）"),
            };
            foreach (var (n, d) in OpArgs) aSpecs.Add(new SCP_CmdArgSpec(n, d));
            return aSpecs;
        }
    }

    public override SCP_CmdResult Execute(SCP_CmdArgs iArgs)
    {
        string aOp = iArgs.Get("op").Trim();
        string aPersona = iArgs.Get("persona").Trim();
        if (aPersona.Length == 0) return SCP_CmdResult.Fail(2, "✗ persona 是空的 —— 不知道要署誰的名（⛔ 不猜）");

        // ── ① 每個 op 的參數閘（寫入端的 Known／Required 是同一份表）──────────
        var aOpArgs = new Dictionary<string, string>(StringComparer.Ordinal);
        var aUnknown = new List<string>();
        string[] aKnown = SCP_TaskOps.Known[aOp];
        foreach (var (n, _) in OpArgs)
        {
            if (!iArgs.IsExplicit(n)) continue;
            if (Array.IndexOf(aKnown, n) < 0) { aUnknown.Add(n); continue; }
            aOpArgs[n] = iArgs.Get(n);
        }
        if (aUnknown.Count > 0)
            return SCP_CmdResult.Fail(2,
                $"✗ op={aOp} 不吃這些參數：{string.Join(", ", aUnknown)}　—— ⛔ 不靜默吃掉（🩸 打錯的參數名被丟掉 ⇒ 走預設 ⇒ 做了另一件事）",
                $"  op={aOp} 認得的：{(aKnown.Length == 0 ? "（無）" : string.Join(", ", aKnown))}");
        var aMissing = SCP_TaskOps.Required[aOp].Where(k => !aOpArgs.TryGetValue(k, out string? v) || v.Trim().Length == 0).ToList();
        if (aMissing.Count > 0)
            return SCP_CmdResult.Fail(2, $"✗ op={aOp} 缺必填：{string.Join(", ", aMissing)}（長內文走 --arg-file）");

        // ── ② 資料根 ───────────────────────────────────────────────
        if (!TryResolveRoots(iArgs, out string aDataRoot, out string aWhere, out SCP_CmdResult? aFail))
            return aFail!;
        var aResult = new SCP_CmdResult();
        // Task Server 在哪一台（FAR-53）。不知道 ⇒ ⛔ 不寫（寫在本機的話，那一筆會跟 Task Server 上的單分家）
        TaskServerRoute aRoute = SenateTaskServer.Resolve(aDataRoot);
        if (aRoute.Blocked != null)
        {
            aResult.ExitCode = 6;
            aResult.Lines.Add("✗ 任務寫入**確定沒寫**：" + aRoute.Blocked + " —— 修好後重跑是安全的");
            aResult.Lines.Add("  ⛔ 不改寫在本機（那一筆會跟 Task Server 上的單分家）。看設定：" + SCP_CmdRegistry.Invoke("peer"));
            aResult.AddValue("delegate_failure", "task_server_unknown");
            return aResult;
        }
        // sync.tasks 開著 ⇒ 入口在本行程（CLI）自己寫＋git（⛔ 不交給 Server：經 WMI 起的 Server 跑 git 會被 Defender 砍，Repo_Sync §0）。
        //   已經在 Server 裡（內部派發）⇒ 照舊交給 task-write，那一支只寫檔、不碰 git。
        //   Task Server 在別台 ⇒ 本機的 sync.tasks 不跑（單子在那一台）
        TaskRepoTarget? aSyncTarget = ServerContext.InServer || aRoute.Remote ? null : TaskRepoTarget.From(SenateConfigSource.Provider?.Invoke().Config);
        aResult.Lines.Add(aRoute.Remote
            ? $"⤷ 任務寫入：Senate 入口驗參數 → 經跨主機連線送到 Task Server {aRoute.Label} @ {aWhere}"
            : aSyncTarget != null
            ? $"⤷ 任務寫入：Senate 入口驗參數 → 本機寫單＋同步（sync.tasks：{aSyncTarget.Repo} {aSyncTarget.Branch}）@ {aWhere}"
            : $"⤷ 任務寫入：Senate 入口驗參數 → Senate Server 寫單 @ {aWhere}");
        var aLetters = SCP_DataPaths.Letters(new SCP_DataRoot(aDataRoot));
        string aPayload = SCP_LettersPaths.CmdPayload(aLetters, aPersona, "task_" + aOp);

        // ── ③ claim 帶 scope ⇒ 先開場（開不了就不認領）──────────────
        var aPre = new List<string>();
        bool aStartedSession = false;
        if (aOp == "claim" && aOpArgs.TryGetValue("scope", out string? aScope) && aScope.Trim().Length > 0)
        {
            int aIdx = SCP_TaskStore.ParseTaskRef(aOpArgs["index"]);
            if (aIdx <= 0) return SCP_CmdResult.Fail(2, $"✗ index 認不得：'{aOpArgs["index"]}'（收 TASK-0008 / 8 / 0008）");
            if (!OpenCodingSession(aDataRoot, aPersona, aIdx, aScope.Trim(), aPre, out aStartedSession))
            {
                var aBlock = new StringBuilder();
                aBlock.AppendLine($"# Task op=claim persona={aPersona}");
                aBlock.AppendLine();
                aBlock.AppendLine("## ⛔ 沒有認領 —— 開場被擋");
                foreach (string l in aPre) aBlock.AppendLine(l);
                aBlock.AppendLine();
                aBlock.AppendLine("⚠ **認領一個位元組都沒寫** —— 帶了 `scope` 的意思是「我現在要動工」，而動不了。只想記錄「我在做這件事」就拿掉 `--arg scope=` 再跑一次。");
                SCP_CmdPayload.Write(aPayload, aBlock.ToString());
                aResult.ExitCode = 1;
                aResult.Lines.Add("⛔ 沒有認領 —— 開場被擋（零寫入）");
                aResult.Lines.AddRange(aPre.Select(l => "  " + l));
                aResult.AddValue("wrote", "0");
                return aResult.AddOutput(aPayload);
            }
        }

        // ── ④ 交給寫入端 ─────────────────────────────────────────────
        string aTimeout = iArgs.Get("timeout").Trim();
        if (aRoute.Remote)
            return WriteOnTaskServer(aRoute, aDataRoot, aOp, aPersona, aOpArgs, aTimeout, aPayload, aPre, aStartedSession, aResult);
        bool aLater = iArgs.Get("push").Trim() == "later";
        int aPullEvery = aOp != "create" && int.TryParse(iArgs.Get("pull_every").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pe) && pe > 0 ? pe : 0;
        SCP_CmdResult aWrite = aSyncTarget != null
            ? WriteHere(aDataRoot, aSyncTarget, aOp, aPersona, aOpArgs, !aLater, aPullEvery)
            : SCP_CmdRegistry.Dispatch("task-write", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["data_root"] = aDataRoot,
                ["op"] = aOp,
                ["persona"] = aPersona,
                ["args_json"] = JsonSerializer.Serialize(aOpArgs),
                ["timeout"] = aTimeout.Length > 0 ? aTimeout : "60",
            });
        string aWrote = Value(aWrite, "wrote");
        string aFailure = Value(aWrite, "delegate_failure");
        if (aWrote.Length == 0)
        {
            // 寫入端**沒有回一個判定**（它的判定一定帶 wrote）⇒ 三態的後兩態：確定沒寫／不知道
            bool aUnknownOutcome = aFailure == "timeout" || aFailure == "unknown";
            if (aStartedSession && !aUnknownOutcome) aPre.Add(RollbackCodingSession(aDataRoot, aPersona));
            aResult.ExitCode = aUnknownOutcome ? 7 : 6;
            aResult.Lines.Add(aUnknownOutcome
                ? $"✗ 任務寫入**結果不明**（delegate_failure={aFailure}）—— ⛔ 別直接重打，先回讀：{SCP_CmdRegistry.Invoke("tasks --arg index=<單號>")}"
                : $"✗ 任務寫入**確定沒寫**（delegate_failure={(aFailure.Length > 0 ? aFailure : "exit " + aWrite.ExitCode)}）—— 修好後重跑是安全的");
            foreach (string l in aWrite.Lines) aResult.Lines.Add("  │ " + l);
            aResult.Lines.AddRange(aPre.Select(l => "  " + l));
            if (aFailure.Length > 0) aResult.AddValue("delegate_failure", aFailure);
            return aResult;
        }

        // 寫入端的回報（它的第一行是定語，其餘是 markdown 回傳檔本體；委派層會加兩格縮排）
        var aReport = new StringBuilder();
        foreach (string l in aWrite.Lines)
        {
            string t = l.StartsWith("  ", StringComparison.Ordinal) ? l.Substring(2) : l;
            if (t.StartsWith("⤷ 任務單寫入端", StringComparison.Ordinal)) { aResult.Lines.Add(t); continue; }
            if (t.StartsWith("⏱ ", StringComparison.Ordinal)) continue;
            aReport.AppendLine(t);
        }
        foreach (string l in aPre) aReport.AppendLine(l);
        aResult.ExitCode = aWrite.ExitCode;
        if (aWrite.ExitCode != 0 && aStartedSession) { string rb = RollbackCodingSession(aDataRoot, aPersona); aReport.AppendLine(rb); aResult.Lines.Add(rb); }
        aResult.Lines.Add(Value(aWrite, "headline"));
        foreach (var kv in aWrite.Values)
            if (kv.Key is "wrote" or "index" or "comment_id" or "status" or "from_status" or "heal_attempts" or "sync" or "sync_conflict_file" or "push_deferred")
                aResult.AddValue(kv.Key, kv.Value);

        // ── ⑤ 寫完之後：通知、記憶（失敗只是警告）──────────────────
        if (aWrite.ExitCode == 0 && aLater)
        {
            // push=later：通知等推上去之後才發（FinishDeferred）—— ⛔ 在這裡發的話，酒館說「有新留言」而那一筆可能還會在重放時被擋下
            aResult.AddValue("notices_json", Value(aWrite, "notices_json"));
            aResult.AddValue("notify_deferred", "1");
            aReport.AppendLine("- ⏳ 酒館通知延後（push=later）：推上遠端之後由呼叫端發");
            RunMemory(aDataRoot, Value(aWrite, "memory_json"), aReport, aResult);
        }
        else if (aWrite.ExitCode == 0)
        {
            PostNotices(aDataRoot, aPersona, Value(aWrite, "notices_json"), aReport, aResult);
            RunMemory(aDataRoot, Value(aWrite, "memory_json"), aReport, aResult);
        }
        else
            // 同步衝突（這一筆沒套上共用板）也是「失敗」，可是要人處理 ⇒ 只有 sync_ 那幾則照發（Tim：「不能自動解的要抱錯通知手動處理」）
            PostNotices(aDataRoot, aPersona, Value(aWrite, "notices_json"), aReport, aResult, iSyncOnly: true);
        string aSyncState = Value(aWrite, "sync");
        if (aSyncState == "pending" && Value(aWrite, "push_deferred") == "1")
            aResult.Lines.Add("· 任務同步：已在本機提交，推送延後（push=later）—— 呼叫端接著推");
        else if (aSyncState is "pending" or "conflict" or "mismatch" or "failed")
            aResult.Lines.Add(aSyncState switch
            {
                "pending" => "⚠ 任務同步：已在本機提交、還沒推上遠端（之後會再推；推上去之前新單的號碼可能還會變）",
                "conflict" => "✗ 任務同步衝突，要手動處理 —— 報告：" + Value(aWrite, "sync_conflict_file"),
                "mismatch" => "⚠ 任務同步：本機的 Tasks 跟設定（sync.tasks）對不上 ⇒ 這一筆只寫在本機",
                _ => "⚠ 任務同步失敗 —— 細節在回傳檔的「同步遠端」",
            });
        try { SCP_CmdPayload.Write(aPayload, aReport.ToString()); aResult.AddOutput(aPayload); }
        catch (Exception e) { aResult.Lines.Add($"⚠ 回傳檔沒寫成（{e.Message}）—— 單子的寫入不受影響"); }
        if (aWrite.ExitCode != 0) aResult.Lines.Add("  ⇒ 原因在回傳檔的 `## ❌ 失敗`／`## blocked`／`## ❌ 同步衝突`");
        return aResult;
    }

    // ===========================================================
    // 區塊職責：Task Server 在別台（FAR-53）⇒ 整筆 `task` 經跨主機連線送到那一台跑，結果傳回來。
    // 物理意義：那一台跑的是完整的 `task`（寫單、酒館通知、工作記憶都在那一台）⇒ 這裡 ⛔ 不再發通知、不寫記憶；
    //           只落本機的回傳檔（內文是那一台的回傳檔）、claim 剛開的 Coding 場沒寫成就收掉。
    // 數值影響：一次呼叫 ＝ 一筆 `peer-rpc`。exit：那一台跑完 ⇒ 它的 exit；擋下 ⇒ 1；沒送到 ⇒ 6；不知道 ⇒ 7。
    // ===========================================================
    static SCP_CmdResult WriteOnTaskServer(TaskServerRoute iRoute, string iDataRoot, string iOp, string iPersona,
        Dictionary<string, string> iOpArgs, string iTimeout, string iPayload, List<string> iPre, bool iStartedSession, SCP_CmdResult oResult)
    {
        var aArgs = new Dictionary<string, string>(iOpArgs, StringComparer.Ordinal) { ["op"] = iOp, ["persona"] = iPersona };
        // claim 帶 scope：Coding 場已經開在這台（③）⇒ ⛔ scope 不送過去（送了那一台會用這台的路徑再開一場）
        bool aScopeKept = aArgs.Remove("scope");
        int aWait = int.TryParse(iTimeout, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) && w > 0 ? w : 60;
        // 那一台的寫入端照同一個秒數等它自己的 Server；這邊多等一點，不然它回來之前這邊先放棄（⇒ 誤判成「不知道」）
        aArgs["timeout"] = aWait.ToString(CultureInfo.InvariantCulture);
        SCP_CmdResult aRpc = SenateTaskServer.Send(iRoute, "task", aArgs, aWait + 20);
        int aExit = SenateTaskServer.ExitOf(aRpc, out string aOutcome);
        string aWhere = SenateTaskServer.Label(iRoute, aRpc);
        oResult.AddValue("task_server", iRoute.Id);
        oResult.ExitCode = aExit;

        if (aOutcome != "done")
        {
            // 沒寫（6、擋下）⇒ 剛開的場收掉；不知道（7）⇒ 留著（可能已經認領了）
            if (iStartedSession && aExit != 7) iPre.Add(RollbackCodingSession(iDataRoot, iPersona));
            oResult.Lines.Add(aOutcome switch
            {
                "refused" => $"⛔ Task Server {aWhere} **擋下這一筆**（什麼都沒寫）—— 原因在下面",
                "unknown" => $"✗ 任務寫入**結果不明**（Task Server {aWhere}）—— ⛔ 別直接重打，先回讀：{SCP_CmdRegistry.Invoke("tasks --arg index=<單號>")}",
                _ => $"✗ 任務寫入**確定沒寫**（Task Server {aWhere} 沒收到）—— 修好後重跑是安全的；⛔ 也沒有改寫在本機",
            });
            foreach (string l in aRpc.Lines) oResult.Lines.Add("  │ " + l);
            oResult.Lines.AddRange(iPre.Select(l => "  " + l));
            oResult.AddValue("delegate_failure", "peer_" + aOutcome);
            if (aOutcome == "refused") oResult.AddValue("wrote", "0");
            return oResult;
        }

        // 那一台跑完了：它的輸出照原樣接回來（第一行說是在哪一台跑的）
        oResult.Lines.Add($"⤷ 於 Task Server {aWhere} 執行（寫單、酒館通知、工作記憶都在那一台）");
        oResult.Lines.AddRange(aRpc.Lines);
        if (aScopeKept)
            iPre.Add("- ⓘ scope 沒有送到 Task Server：Coding 場開在**這台**（那一台回報裡「沒有開 Coding 場」那句說的是那一台）");
        foreach (var kv in SenateTaskServer.RemoteValues(aRpc))
            if (kv.Key is "wrote" or "index" or "comment_id" or "status" or "from_status" or "heal_attempts" or "sync" or "sync_conflict_file"
                       or "notify_sent" or "notify_failed" or "notify_queued" or "memory" or "delegate_failure")
                oResult.AddValue(kv.Key, kv.Value);
        if (aExit != 0 && iStartedSession) { string rb = RollbackCodingSession(iDataRoot, iPersona); iPre.Add(rb); oResult.Lines.Add(rb); }

        var aReport = new StringBuilder();
        aReport.AppendLine($"> ⤷ 這一筆在 Task Server {aWhere} 執行；下面是那一台的回傳檔。");
        aReport.AppendLine();
        string aRemote = SenateTaskServer.Value(aRpc, "peer_report");
        aReport.AppendLine(aRemote.Length > 0 ? aRemote.TrimEnd() : "（那一台沒有回傳檔）");
        foreach (string l in iPre) aReport.AppendLine(l);
        try { SCP_CmdPayload.Write(iPayload, aReport.ToString()); oResult.AddOutput(iPayload); }
        catch (Exception e) { oResult.Lines.Add($"⚠ 本機的回傳檔沒寫成（{e.Message}）—— 單子的寫入不受影響"); }
        return oResult;
    }

    // ===========================================================
    // 區塊職責：sync.tasks 開著 ⇒ 在本行程（CLI）寫＋同步（拉 → 寫 → commit → push → 重放，全在任務板的跨行程鎖裡）。
    // 物理意義：回的形狀跟 Server `task-write` 一模一樣（同一支 BuildResult）⇒ 入口後面的通知、記憶、回傳檔不分兩條。
    //           半路炸掉 ⇒ 不知道寫了沒（可能寫了、可能已提交）⇒ 照「結果不明」回（不帶 wrote ＋ delegate_failure=unknown ⇒ exit 7）。
    // ===========================================================
    static SCP_CmdResult WriteHere(string iDataRoot, TaskRepoTarget iTarget, string iOp, string iPersona, Dictionary<string, string> iArgs,
                                   bool iPush = true, int iPullEverySec = 0)
    {
        try
        {
            (SCP_TaskOpResult r, TaskSyncReport s) = SenateTaskRepoSync.RunWrite(iDataRoot, iTarget, iOp, iPersona, iArgs,
                iPush: iPush, iPullEverySec: iPullEverySec);
            return Cmd_TaskWrite.BuildResult(r, s, iTarget, "⤷ 任務單寫入端：本機 CLI（sync.tasks 開著 ⇒ 寫單與 git 都在這一邊，任務板的跨行程鎖裡）");
        }
        catch (Exception e)
        {
            var aR = new SCP_CmdResult { ExitCode = 70 };
            aR.Lines.Add($"✗ 本機寫單＋同步炸了：{e.GetType().Name}: {e.Message}");
            aR.AddValue("delegate_failure", "unknown");
            return aR;
        }
    }

    // ===========================================================
    // 區塊職責：資料根 —— 給了 `data_root` 就直接用；沒給 ⇒ **唯一入口** `SenatePathBinding.ResolveDataRoot`（TASK-0390）。
    // ===========================================================
    static bool TryResolveRoots(SCP_CmdArgs iArgs, out string oDataRoot, out string oWhere, out SCP_CmdResult? oFail)
    {
        oDataRoot = ""; oWhere = ""; oFail = null;
        string aExplicit = iArgs.Get("data_root").Trim();
        if (aExplicit.Length > 0)
        {
            oDataRoot = aExplicit.Replace('\\', '/').TrimEnd('/');
            if (!Directory.Exists(oDataRoot)) { oFail = SCP_CmdResult.Fail(2, "✗ data_root 不存在：" + oDataRoot); return false; }
            oWhere = "資料根 " + oDataRoot;
            return true;
        }
        if (SenateConfigSource.Provider == null)
        { oFail = SCP_CmdResult.Fail(70, "✗ 宿主沒有裝上設定來源（SenateConfigSource.Provider）—— 程式錯誤，不是用法錯"); return false; }
        (SenateConfig? aConfig, string aConfigPath) = SenateConfigSource.Provider();
        string? aRoot = SenatePathBinding.ResolveDataRoot(aConfig, out string? aErr);
        if (aRoot == null)
        { oFail = SCP_CmdResult.Fail(2, "✗ 資料根解不出來：" + aErr, "  到 `senate ui` 的「路徑管理」頁設定 AgentCommands 資料根（" + aConfigPath + "）"); return false; }
        oDataRoot = aRoot.Replace('\\', '/').TrimEnd('/');
        oWhere = "資料根 " + oDataRoot + "（設定檔）";
        return true;
    }

    // ===========================================================
    // 區塊職責：claim 帶 scope ⇒ 開一場新的，或綁到現有那一場。
    // 物理意義：每人一場 ⇒ 已經有場的人**補綁**，⛔ 不開第二場；⛔ 也不自動擴大現有場的範圍
    //           （靜默擴大會擋掉別人，而被擋的人看到的是一個我從來沒宣告過的路徑）。
    //           開新場走 `coding op=start`（守衛與被擋時的出口都在那一支，⛔ 不在這裡重造）。
    // ===========================================================
    static bool OpenCodingSession(string iDataRoot, string iPersona, int iIndex, string iScope, List<string> oLines, out bool oStarted)
    {
        oStarted = false;
        var aRoot = new SCP_DataRoot(iDataRoot);
        SCP_CodingSession? aMine = SCP_ActivitySessionStore.Load<SCP_CodingSession>(aRoot, iPersona, SCP_ActivitySessionKind.Coding);
        if (aMine != null && aMine.active && aMine.IsRunningAt(DateTime.Now, out _))
        {
            string? aRead = SCP.Core.Cmd.SCP_Cmd_Coding.BindTasks(aRoot, iPersona, iIndex.ToString(CultureInfo.InvariantCulture));
            if (aRead == null)
            {
                oLines.Add("- 妳已經有一場 Coding，但**補綁沒有落檔**（回讀不到那一場）—— 先查：" + SCP_CmdRegistry.Invoke("coding"));
                return false;
            }
            oLines.Add($"- 🛠 **綁到妳現有的場**（⛔ 沒有開第二場）：`{aMine.session_id}`　回讀 tasks = **{aRead}**");
            string aHave = SCP_ActivitySessionStore.ScopeOf(aMine);
            if (!string.Equals(aHave, iScope, StringComparison.OrdinalIgnoreCase))
                oLines.Add("- ⚠ 現有場的範圍**沒有變**：" + (aHave.Length > 0 ? $"`{aHave}`" : "**（沒宣告 ⇒ 整棵樹）**")
                    + $"；這次給的 `{iScope}` **沒有被套用**（要換範圍得先收掉現在那一場）。");
            return true;
        }
        SCP_CmdResult aStart = SCP_CmdRegistry.Dispatch("coding", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["data_root"] = iDataRoot,
            ["op"] = "start",
            ["persona"] = iPersona,
            ["status"] = $"TASK-{iIndex:0000}（由 op=claim 開場）",
            ["scope"] = iScope,
            ["tasks"] = iIndex.ToString(CultureInfo.InvariantCulture),
        });
        foreach (string l in aStart.Lines) oLines.Add("  " + l);
        if (!aStart.Ok) return false;
        oStarted = true;
        oLines.Insert(0, "- 🛠 **已開 Coding 場**並綁定本單 ⇒ 它離開施工狀態（`in_review`／`done`）時本場自動收");
        return true;
    }

    /// <summary>認領沒寫成而場是剛開的 ⇒ 收掉它（⛔ 不留一個沒有單的孤兒場擋住所有人）。回捲本身失敗要說出來。</summary>
    static string RollbackCodingSession(string iDataRoot, string iPersona)
    {
        try
        {
            var aRoot = new SCP_DataRoot(iDataRoot);
            SCP_CodingSession? aS = SCP_ActivitySessionStore.Load<SCP_CodingSession>(aRoot, iPersona, SCP_ActivitySessionKind.Coding);
            if (aS == null || !aS.active) return "（剛開的場已經不在了）";
            SCP_ActivitySessionStore.Close(aRoot, iPersona, aS, "task-claim-rollback");
            SCP_ActivitySession? aBack = SCP_ActivitySessionStore.Load(aRoot, iPersona);
            return aBack != null && !aBack.active
                ? "（認領沒寫成 ⇒ 剛開的場已回捲收掉，回讀確認=True）"
                : "（⚠ **回捲失敗：那一場還開著** —— 請手動 " + SCP_CmdRegistry.Invoke("coding --arg op=end --arg persona=" + iPersona) + "）";
        }
        catch (Exception e) { return "（⚠ **回捲丟例外，那一場可能還開著**：" + e.GetType().Name + "）"; }
    }

    // ===========================================================
    // 區塊職責：寫完之後發酒館通知（寫入端組好的本體 ＋ meta tag=task）。
    // ⚠ 失敗**只是警告**：單子已經寫好了。但一定要印 ——「我以為他知道了」是最貴的那種靜默失敗。
    // ===========================================================
    // ===========================================================
    // 區塊職責：push=later 那幾筆的後半段 —— 推（一次推完全部沒推的）⇒ 發那幾筆的酒館通知（Tim 2026-11-24「push ⇒ 發酒館」）。
    // 物理意義：後台頁的第二條線在跑（跟下一筆寫入並行）：推送鎖外推、失敗才退回有鎖的同步（SenateTaskRepoSync.PushNow）。
    //           同步衝突（有一筆沒套上共用板）⇒ ⛔ 那一批的通知不發（不知道是哪一筆沒套上；發了會說「有新留言」而留言不在板上）——
    //           只發同步自己的 sync_ 通知（衝突報告），交給人處理。推不上去（斷網）⇒ 照舊發（同 push=now：已在本機提交就算寫好）。
    // 回傳：給人看的幾行（推送結果＋每則通知的結果）。iPersona ＝ 同步自己的通知（重放改號、衝突）署誰的名。
    // ===========================================================
    public static List<string> FinishDeferred(string iDataRoot, string iPersona, IReadOnlyList<(string Persona, string Json)> iNotices)
    {
        var aOut = new List<string>();
        var aDummy = new SCP_CmdResult();
        var aReport = new StringBuilder();
        bool aConflict = false;
        TaskServerRoute aRoute = SenateTaskServer.Resolve(iDataRoot);
        TaskRepoTarget? aTarget = ServerContext.InServer || aRoute.Remote || aRoute.Blocked != null ? null : TaskRepoTarget.From(SenateConfigSource.Provider?.Invoke().Config);
        if (aTarget != null)
        {
            TaskSyncReport s = SenateTaskRepoSync.PushNow(iDataRoot, aTarget);
            aOut.Add(s.State switch
            {
                TaskSyncState.Pushed => "推送：✓ 已推上遠端",
                TaskSyncState.UpToDate => "推送：本機沒有要推的",
                TaskSyncState.Conflict => "推送：✗ 同步衝突，要手動處理 —— 報告：" + s.ConflictFile,
                _ => "推送：⚠ 還沒推上去（已在本機提交，下次寫或讀單時再推）—— " + (s.Lines.LastOrDefault() ?? ""),
            });
            aConflict = s.State == TaskSyncState.Conflict;
            if (s.Notices.Count > 0)
            {
                string aSyncJson = JsonSerializer.Serialize(s.Notices
                    .Select(n => new Dictionary<string, string> { ["kind"] = n.Kind, ["task"] = n.TaskId, ["body"] = n.Body }).ToList());
                PostNotices(iDataRoot, iPersona, aSyncJson, aReport, aDummy);
            }
        }
        if (aConflict)
            aOut.Add($"⛔ 有 {iNotices.Count} 筆的酒館通知沒發：同步衝突時不知道是哪一筆沒套上 —— 處理完衝突報告再自己講一聲");
        else
            foreach (var (aPersona, aJson) in iNotices) PostNotices(iDataRoot, aPersona, aJson, aReport, aDummy);
        aOut.AddRange(aDummy.Lines);
        return aOut;
    }

    static void PostNotices(string iDataRoot, string iPersona, string iJson, StringBuilder ioReport, SCP_CmdResult ioResult, bool iSyncOnly = false)
    {
        List<Dictionary<string, string>>? aNotices = null;
        try { if (iJson.Length > 0) aNotices = JsonSerializer.Deserialize<List<Dictionary<string, string>>>(iJson); }
        catch (Exception e) { ioResult.Lines.Add("⚠ 寫入端交回的通知清單解析不了（" + e.Message + "）—— **沒有發通知**"); return; }
        if (iSyncOnly && aNotices != null)
            aNotices = aNotices.Where(n => n.TryGetValue("kind", out string? k) && k.StartsWith("sync_", StringComparison.Ordinal)).ToList();
        if (aNotices == null || aNotices.Count == 0) return;
        SCP_ITavernPostGateway? aGate = SCP_TavernPostGatewayHost.Create(iDataRoot);
        if (aGate == null)
        {
            ioResult.Lines.Add("⚠ 本宿主沒有登記發文閘 ⇒ **酒館通知沒發**（單子已寫好）—— 相關的人還不知道這件事");
            ioReport.AppendLine("- ⚠ **酒館通知沒發出去**（本宿主沒有發文閘）—— 相關的人**還不知道這件事**，要自己去講一聲。");
            return;
        }
        int aSent = 0, aFailed = 0, aQueued = 0;
        foreach (Dictionary<string, string> n in aNotices)
        {
            var aMeta = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["tag"] = "task",
                ["task"] = n.TryGetValue("task", out string? t) ? t : "",
                ["kind"] = n.TryGetValue("kind", out string? k) ? k : "",
            };
            var aLines = new List<string>();
            SCP_TavernPostVerdict aV = aGate.Post(iPersona, n.TryGetValue("body", out string? b) ? b : "", aMeta, aLines);
            if (aV.Outcome == SCP_TavernPostOutcome.Posted)
            {
                aSent++;
                ioResult.Lines.Add($"📣 酒館通知已發（{aMeta["task"]} {aMeta["kind"]}）seq {aV.Seq}");
                ioReport.AppendLine($"- 📣 酒館通知已發：seq **{aV.Seq}**（{aMeta["kind"]}）");
                continue;
            }
            if (aV.Outcome == SCP_TavernPostOutcome.Queued)
            {
                // 已排隊（TASK-0372）：酒館 Server 起來後送出 ⇒ ⛔ 不算沒發、不要補發。
                aQueued++;
                ioResult.Lines.Add($"📥 酒館通知已排隊（{aMeta["task"]} {aMeta["kind"]}）—— Server 起來後送出，還沒有 seq");
                ioReport.AppendLine($"- 📥 酒館通知**已排隊**（{aMeta["kind"]}）：{aV.Detail} —— ⛔ 不要補發");
                continue;
            }
            aFailed++;
            // ⛔ 逐態寫明：認不得的判定當成「不知道」，不准落進「確定沒發」（那會叫人補發）。
            string aWhy = aV.Outcome == SCP_TavernPostOutcome.NotPosted
                ? $"**確定沒發**（{aV.Detail}）"
                : $"**結果不明**（{aV.Detail}）—— ⛔ 別補發，先回讀：{aV.RecheckHint}";
            ioResult.Lines.Add($"⚠ 酒館通知 {aWhy}（單子已寫好）");
            foreach (string l in aLines) ioResult.Lines.Add("  │ " + l);
            ioReport.AppendLine($"- ⚠ **酒館通知沒發成**：{aWhy} —— 單子已經寫好了；相關的人可能**還不知道這件事**。");
        }
        ioResult.AddValue("notify_sent", aSent.ToString(CultureInfo.InvariantCulture));
        if (aFailed > 0) ioResult.AddValue("notify_failed", aFailed.ToString(CultureInfo.InvariantCulture));
        if (aQueued > 0) ioResult.AddValue("notify_queued", aQueued.ToString(CultureInfo.InvariantCulture));
    }

    // ===========================================================
    // 區塊職責：wrapup 的 `why` ⇒ 寫進工作記憶（`SCP_WorkMemory.Add`，與 `senate cmd work-memory --arg op=add` 同一支）。
    // 數值影響：寫一份 fragment ＋重建該主題的 `_index.md`；失敗是警告（進度已落盤），並印手動補的指令。
    // ===========================================================
    static void RunMemory(string iDataRoot, string iJson, StringBuilder ioReport, SCP_CmdResult ioResult)
    {
        if (iJson.Length == 0) return;
        Dictionary<string, string>? m;
        try { m = JsonSerializer.Deserialize<Dictionary<string, string>>(iJson); }
        catch (Exception e) { ioResult.Lines.Add("⚠ 寫入端交回的記憶請求解析不了（" + e.Message + "）—— **記憶那半沒寫**"); return; }
        if (m == null) return;
        string G(string k) => m.TryGetValue(k, out string? v) ? v : "";
        string aManual = SCP_CmdRegistry.InvokeOf<SCP_Cmd_WorkMemory>(
            $"--arg op=add --arg topic={G("topic")} --arg type={G("type")} --arg id={G("id")} --arg title=\"{G("title")}\" --arg-file body=<檔> --arg by={G("by")}");
        try
        {
            var aWm = new SCP_WorkMemory(iDataRoot);   // 具名根由宿主宣告（TASK-0390）
            SCP_WorkMemoryResult aR = aWm.Add(G("topic"), G("type"), G("id"), G("title"), G("body"), "", "", G("by"));
            if (aR.Exit != 0) throw new InvalidOperationException(string.Join(" ", aR.Lines));
            ioResult.Lines.Add($"🧠 已寫進工作記憶：{G("topic")} / {G("type")} / {G("id")}");
            ioReport.AppendLine($"- 🧠 已寫進工作記憶：`{G("topic")}` / `{G("type")}` / `{G("id")}`");
            ioResult.AddValue("memory", "written");
        }
        catch (Exception e)
        {
            ioResult.Lines.Add("⚠ **記憶那半沒寫成**（" + e.Message + "）—— 進度已落盤");
            ioReport.AppendLine($"- ⚠ **記憶那半沒寫成**（{e.Message}）—— 進度已落盤。手動補：`{aManual}`");
            ioResult.AddValue("memory", "failed");
        }
    }

    static string Value(SCP_CmdResult r, string k)
    {
        foreach (var kv in r.Values) if (kv.Key == k) return kv.Value;
        return "";
    }
}
