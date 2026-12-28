// 區塊職責：**任務與專案管理頁**（TASK-0349）—— 篩選、看單、留言、推狀態、勾驗收格。
// 物理意義：**讀**走 `SCP_TaskIO`（純讀，磁碟即事實）；**寫**一律走 `cmd task`（入口 → Server `task-write`）——
//           ⛔ 本頁不直接呼叫 `SCP_TaskStore`：那等於**安靜地**多一個寫入端（同 BankAdminPage 的界線）。
//           ⇒ 本頁按下去的每一個動作，跟 agent 打 `senate cmd task` 走的是同一條路（閘、時間線、酒館通知都一樣）。
// 數值影響：讀 ＝ 列舉一次 `tasks/*.md`、只讀變過的單（s_Files；「重新讀取」那顆鈕全部重讀）；每 2 秒看一次計數檔與最大檔名，有變才重讀。
//           寫 ＝ 一次 `cmd task`（背景跑，畫面不卡）；寫完回讀磁碟再畫（判準是回讀，不是回傳字串）。
//
// ⚠ 刻意的設計：
//   · 結單（done）**走 `op=resolve` 的閘**：有未解 blocker 時按鈕不出現、寫入端也會擋；單上有 QA 而署名的人不是他 ⇒
//     帶 `qa_note=後台頁代簽（<署名>）`（⛔ 不直接寫檔繞過 QA 閘）。
//   · 推 in_progress／in_review 走 `op=update`（會進時間線；不發酒館通知 —— 與 agent 走 update 同一個規則）。
//   · 二段確認：done／cancelled 要按兩次（誤點的後果是別人的單被關）；勾驗收格也是（打勾是簽名，沒有「取消勾」）。
//   · 勾驗收格走 `op=check`（帶 expect_text）：署名本來勾不掉的（不在名單、`[signer:]` 不是本人）⇒ 按鈕叫「代簽」、
//     多帶 `qa_note=後台頁` ⇒ 簽名註明「代簽：後台頁」（Tim 2026-11-02「全部都能勾」）。
// ⚠ 視窗文字不放 emoji（ImWchar 16 位元，U+FFFF 以上畫成方框 —— TASK-0356）；單子內文裡的 emoji 是原文，照印。
#nullable enable
using System.Globalization;
using System.Threading.Tasks;
using SCP.Core.Cmd;
using SCP.Core.Gui;
using SCP.Core.Paths;
using SCP.Core.Prefs;
using SCP.Core.Tasks;

namespace Senate.Cli.Pages;

public sealed class TaskManagerPage : SCP_GuiToolPage
{
    public const string PageKey = "tasks";
    public const int PageSize = 25;
    static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    /// <summary>session 欄位：篩選、署名、待確認。</summary>
    public const string StatusId = "tasks/sel/status";
    public const string TypeId = "tasks/sel/type";
    public const string PersonaId = "tasks/sel/persona";
    public const string ProjectId = "tasks/sel/project";
    /// <summary>批次設專案：要設成哪個專案（草稿）。</summary>
    public const string BatchProjectId = "tasks/batch/project";
    const string AllProjects = "全部";
    const string NoProject = "未分類";
    public const string ClosedId = "tasks/toggle/closed";
    public const string AuthorId = "tasks/author";
    public const string PendingId = "tasks/pending";
    /// <summary>展開子任務（Tim 2026-10-25）：開 ⇒ 子任務不收進主單、每張自己一列（照單號找得到）。勾選是 session 欄位，跨重開記在 prefs。</summary>
    public const string ExpandId = "tasks/toggle/expand-subtasks";
    static readonly SCP_PrefKey<bool> ExpandPref = SCP_PrefKey.Bool("tasks", "expandSubtasks", false);

    readonly SenateModel m_Model;
    string m_DataRoot = "";
    string? m_Error;
    bool m_Loaded;
    /// <summary>讀過的單（整個 process 一份 ⇒ 關掉頁面再開也不必全部重讀）。拿到的單是共用的，本頁只讀不改。</summary>
    static readonly SCP_TaskFileCache s_Files = new();
    List<SCP_TaskEntry> m_All = new();
    Dictionary<int, List<string>> m_Blockers = new();
    /// <summary>有效專案（TASK-0618：子單沒標 ⇒ 跟著母單；判準在 SCP_TaskProjects）與每個專案的未關／總數。</summary>
    Dictionary<int, (string project, int from)> m_Eff = new();
    SortedDictionary<string, (int open, int total)> m_ProjectCounts = new(StringComparer.OrdinalIgnoreCase);
    int m_Open, m_Stale, m_Broken, m_Blocked;
    int m_Page;
    (int counter, int disk) m_Stamp;
    DateTime m_NextPollUtc = DateTime.MinValue;

    /// <summary>展開子任務的 prefs 值（null ＝ 還沒讀；存檔成功後清掉重讀 ⇒ 畫的是磁碟上的值）；讀壞了 ⇒ m_ExpandError 照印、當作關。</summary>
    bool? m_Expand;
    string? m_ExpandError;
    /// <summary>「子單 → 主單」（照**全部**的單認，主單被篩掉也認得）：展開模式在標題上標 └TASK-xxxx，展開後還看得出掛在誰底下。</summary>
    Dictionary<int, int> m_ParentOf = new();
    bool m_ExpandNow;

    // 兩條線（Tim 2026-11-24「結單&其他操作會跑有點久 讓其他操作進入 Queue」「push ⇒ 發酒館部分應該可以並行」）：
    //   ① 寫入線：按下去的每一筆排進 m_Queue，一次跑一筆（任務板有跨行程鎖，寫本來就只能一筆一筆）——
    //      會重畫的宿主帶 `push=later`＋`pull_every`：寫完、在本機提交就回來（不等網路）；佇列連寫時只有第一筆抓遠端。
    //   ② 推送線（m_Tail）：有延後的提交 ⇒ 推（一次推完全部沒推的）⇒ 再發那幾筆的酒館通知；跟下一筆寫入**並行**。
    //      推送在鎖外推（SenateTaskRepoSync.PushNow），推的時候寫入線照樣拿得到鎖。
    // ⚠ 推送線還沒跑完就關視窗 ⇒ 提交還在本機（下次寫、讀單時會推），可是那幾則**酒館通知不會再發** ⇒ 畫面上照實寫「先別關」。
    sealed class JobOut
    {
        public string Message = "";
        public bool PushDue;
        public string Persona = "";
        public List<(string Persona, string Json)> Notices = new();
    }

    readonly Queue<(string Label, Func<JobOut> Job)> m_Queue = new();
    Task<JobOut>? m_Job;
    string m_JobLabel = "";
    Task<List<string>>? m_Tail;
    int m_TailNotices;
    bool m_PushDue;
    string m_PushPersona = "";
    readonly List<(string Persona, string Json)> m_Deferred = new();
    /// <summary>最近幾筆的結果（佇列一次跑好幾筆 ⇒ 一則訊息不夠）。</summary>
    readonly List<string> m_Log = new();
    const int LogKeep = 8;
    string? m_Message;

    /// <summary>佇列連寫時抓遠端的節流（秒）：第一筆抓過，之後這麼久之內的不再抓（推的時候撞了照樣重放）。</summary>
    const int PullEverySec = 60;

    /// <summary>寫入那一步（預設 ＝ `cmd task`）。⚠ 只給自測換：淨室不能真的跑 cmd task（會發酒館通知，sync.tasks 開著還會推遠端）。</summary>
    internal Func<Dictionary<string, string>, SCP_CmdResult> TaskDispatch = a => SCP_CmdRegistry.Dispatch("task", a);
    /// <summary>推送線那一步（預設 ＝ 推上遠端 ⇒ 發延後的通知）。⚠ 只給自測換。</summary>
    internal Func<string, string, IReadOnlyList<(string Persona, string Json)>, List<string>> TaskTail =
        (root, persona, notices) => Senate.Core.Cmd_Task.FinishDeferred(root, persona, notices);

    readonly ProjectPanel projects = new();
    bool showProjects;
    IReadOnlyList<SCP_ProjectLink> linked = Array.Empty<SCP_ProjectLink>();
    public TaskManagerPage(SenateModel iModel) : base() { m_Model = iModel; }

    public override string Key => PageKey;
    public override string Title => "任務與專案管理";
    public override string? MenuGroup => "任務";

    public override void OnPush()
    {
        base.OnPush();
        m_Loaded = false;
        m_Expand = null;
    }

    bool ExpandSaved()
    {
        if (m_Expand is bool b) return b;
        SCP_PrefRead<bool> r = m_Model.Prefs.Read(ExpandPref);
        m_ExpandError = r.State == SCP_PrefState.ReadError ? r.Error : null;
        m_Expand = r.IsPresent ? r.Value : ExpandPref.Default;
        return m_Expand.Value;
    }

    void Reload()
    {
        m_Loaded = true;
        m_Error = null;
        m_DataRoot = m_Model.AgentCommandsRoot.Value;
        if (string.IsNullOrEmpty(m_DataRoot) || !Directory.Exists(m_DataRoot))
        {
            m_Error = $"找不到 AgentCommands 資料根（{m_DataRoot}）—— 到「路徑管理」頁設定";
            m_All = new(); m_Blockers = new(); m_Eff = new(); m_ParentOf = new(); m_ProjectCounts = new(StringComparer.OrdinalIgnoreCase);
            return;
        }
        var aRoot = new SCP_DataRoot(m_DataRoot);
        var aWarn = new List<string>();
        m_All = SCP_TaskIO.LoadAll(aRoot, aWarn.Add, s_Files);
        m_Eff = SCP_TaskProjects.Effective(m_All);
        linked = SCP_ProjectLinks.All();
        // 主單認法跟收合同一套（Group），只是餵全部的單
        var aAllKids = new Dictionary<int, List<SCP_TaskEntry>>();
        Group(m_All, aAllKids);
        m_ParentOf = new();
        foreach (var kv in aAllKids) foreach (SCP_TaskEntry k in kv.Value) m_ParentOf[k.index] = kv.Key;
        m_ProjectCounts = SCP_TaskProjects.Counts(m_All, m_Eff);
        m_Blockers = new();
        foreach (SCP_TaskEntry e in m_All)
            if (!e.IsClosed() && e.blocked_by.Count > 0) m_Blockers[e.index] = SCP_TaskStore.OpenBlockers(aRoot, e);
        SCP_TaskStore.CountStats(aRoot, m_All, out m_Open, out m_Stale, out m_Broken, out m_Blocked);
        m_Stamp = ReadStamp();
        m_TaskServerNote = TaskServerNote(m_DataRoot);
        if (aWarn.Count > 0) m_Error = $"有 {aWarn.Count} 張單讀取時出聲（壞欄位落回預設）：{aWarn[0]}";
    }

    /// <summary>
    /// Task Server 在別台（FAR-53）⇒ 這頁的清單讀的是本機的檔，不是最新的；按鈕的寫入會送到那一台。
    /// ⚠ 第一版清單不經連線讀（只提示）。
    /// </summary>
    string? m_TaskServerNote;

    static string? TaskServerNote(string iDataRoot)
    {
        try
        {
            Senate.Core.TaskServerRoute r = Senate.Core.SenateTaskServer.Resolve(iDataRoot);
            if (r.Blocked != null) return "[注意] Task Server 的設定有問題：" + r.Blocked + " —— 這頁的按鈕寫不進去";
            if (r.Remote) return $"[注意] Task 在 {r.Label}：這裡的清單是本機的舊資料；按鈕的寫入會送到那一台（看最新的：senate cmd tasks）";
        }
        catch (Exception) { }
        return null;
    }

    (int, int) ReadStamp()
    {
        if (m_DataRoot.Length == 0) return (0, 0);
        var aRoot = new SCP_DataRoot(m_DataRoot);
        return (SCP_TaskIO.ReadCurrentIndex(aRoot), SCP_TaskStore.MaxIndexByFileName(aRoot));
    }

    /// <summary>別人（agent）寫了單 ⇒ 自動重讀。⚠ 只看配號那兩個數：留言／改狀態不會動它們 ⇒ 那些要按「重新讀取」。</summary>
    void PollForNew()
    {
        if (m_Job != null || m_Queue.Count > 0 || DateTime.UtcNow < m_NextPollUtc) return;
        m_NextPollUtc = DateTime.UtcNow + PollInterval;
        if (ReadStamp() != m_Stamp) m_Loaded = false;
    }

    // ===========================================================
    // 區塊職責：工具列（兩排，TASK-0618；同 SculptureViewerPage TASK-0504 的做法）——
    //          第一排：重新讀取／開資料夾／翻頁；第二排：篩選（專案、狀態、類型、參與者、含已關）＋展開子任務。
    //          兩排都在 base 的 TopBar 範圍裡 ⇒ 不跟內容一起捲。
    // 🩸 以前一排塞全部，Tim 2026-10-15：「TopBar 會需要分兩排 目前太滿了」。
    // ===========================================================
    protected override void DrawTopBar(SCP_Ui iUi)
    {
        base.DrawTopBar(iUi);   // 第一排：導覽鈕 ＋ TopBarButtons
        if (!showProjects) using (iUi.Row()) FilterBar(iUi);
    }

    protected override void TopBarButtons(SCP_Ui iUi)
    {
        if (iUi.Button(showProjects ? "返回任務" : "專案管理", "tasks/btn/projects")) { showProjects = !showProjects; m_Loaded = false; }
        if (showProjects) return;
        if (iUi.Button("重新讀取", "tasks/btn/reload")) { s_Files.Clear(); m_Loaded = false; }
        // Open Folder。⚠ 路徑直接取 model —— TopBar 先於 DrawContent 畫，第一次 Reload 前 m_DataRoot 還是空的
        string aRoot = m_Model.AgentCommandsRoot.Value;
        OpenFolderButton(iUi, aRoot.Length > 0 ? SCP_TaskIO.TasksDir(new SCP_DataRoot(aRoot)) : null, "tasks/btn/open-dir");
        // 翻頁（TASK-0600）：列表照單號由舊到新 ⇒ 往前頁 ＝ 較舊、往後頁 ＝ 較新。
        // 🩸 以前兩顆字是「較新＝往前頁」⇒ 按較新其實往舊的那頭走（Tim 2026-10-15 抓到）。
        // 最新先設到底、DrawContent 量完頁數再夾回最後一頁（TopBar 比內容先畫，這時還不知道有幾頁）。
        // 圖示都在 SenateFonts 的範圍裡（U+23EE／23ED 雜項技術符號、U+25C0／25B6 幾何圖形）；缺字守衛會點名。
        if (iUi.Button("⏮", "tasks/btn/oldest")) m_Page = 0;
        if (iUi.Button("◀", "tasks/btn/older") && m_Page > 0) m_Page--;
        if (iUi.Button("▶", "tasks/btn/newer")) m_Page++;
        if (iUi.Button("⏭", "tasks/btn/newest")) m_Page = int.MaxValue;
    }

    /// <summary>第二排：篩選。專案下拉的值是專案名、畫面帶「未關／總數」（照有效專案算：子單沒標算母單的）。</summary>
    void FilterBar(SCP_Ui iUi)
    {
        var aProjects = new List<SCP_GuiOption> { new SCP_GuiOption(AllProjects), new SCP_GuiOption(NoProject, NoProject + Count("")) };
        foreach (string p in m_ProjectCounts.Keys.Union(linked.Select(x=>x.Name), StringComparer.OrdinalIgnoreCase)) if (p.Length > 0) aProjects.Add(new SCP_GuiOption(p, p + Count(p)));
        iUi.Dropdown("專案", aProjects, AllProjects, ProjectId);
        var aStatuses = new List<string> { "open", "all" };
        foreach (string s in Enum.GetNames(typeof(SCP_TaskStatus))) if (s != "all" && s != "open") aStatuses.Add(s);
        string aStatus = iUi.Dropdown("狀態", aStatuses, "open", StatusId);
        var aTypes = new List<string>(Enum.GetNames(typeof(SCP_TaskType)));
        iUi.Dropdown("類型", aTypes, "all", TypeId);
        var aPersonas = new List<string> { "全部" };
        foreach (SCP_TaskEntry e in m_All)
        {
            foreach (SCP_TaskParticipant p in e.participants)
                if (!aPersonas.Contains(p.persona, StringComparer.OrdinalIgnoreCase)) aPersonas.Add(p.persona);
            if (e.reporter.Length > 0 && !aPersonas.Contains(e.reporter, StringComparer.OrdinalIgnoreCase)) aPersonas.Add(e.reporter);
        }
        iUi.Dropdown("參與者", aPersonas, "全部", PersonaId);
        if (aStatus == "all" || aStatus == "open")
            iUi.Toggle("含已關（done／cancelled）", false, ClosedId);
        // 展開子任務：勾了就存 prefs。存失敗 ⇒ 這一場照勾的走、話印出來（⛔ 不每一輪重存同一個失敗）
        bool aSaved = ExpandSaved();
        bool aPick = iUi.Toggle("展開子任務", aSaved, ExpandId);
        if (aPick != aSaved)
        {
            var (aOk, aMsg) = m_Model.Prefs.Write(ExpandPref, aPick);
            m_Expand = aOk ? null : aPick;
            if (!aOk) m_Message = "展開子任務沒存進 prefs（這一場照勾的走、重開會回到舊值）：" + aMsg;
        }
    }

    string Count(string iProject)
        => m_ProjectCounts.TryGetValue(iProject, out (int open, int total) c) ? $"（{c.open}／{c.total}）" : "（0／0）";

    protected override void DrawContent(SCP_Ui g)
    {
        PumpJob();
        if (showProjects)
        {
            projects.Draw(g, taskActions: project =>
            {
                using (g.Row())
                {
                    if (g.Button("檢視任務" + Count(project.Name), "view-tasks"))
                    {
                        g.SetField(ProjectId + "/value", project.Name);
                        m_Loaded = false;
                        showProjects = false;
                    }
                    OpenFolderButton(g, project.Root, "root", "專案目錄");
                    if (project.Docs.Length > 0) OpenFolderButton(g, project.Docs, "docs", "文件目錄");
                    if (project.Skills.Length > 0) OpenFolderButton(g, project.Skills, "skills", "技能目錄");
                }
            });
            return;
        }
        if (!m_Loaded) Reload();
        PollForNew();
        g.Title("任務與專案管理");
        if (m_Error != null) g.Note("[注意] " + m_Error);
        if (m_TaskServerNote != null) g.Note(m_TaskServerNote);
        if (m_Job != null)
            g.Note($"執行中：{m_JobLabel}" + (m_Queue.Count > 0 ? $"｜排隊 {m_Queue.Count} 筆：{string.Join("、", m_Queue.Select(q => q.Label))}" : "")
                + "（照順序一筆一筆寫；佇列跑完自動重讀）");
        if (m_Tail != null || m_PushDue)
            g.Note($"推送與酒館通知：{(m_Tail != null ? "進行中" : "等著開始")}（{m_TailNotices + m_Deferred.Count} 則通知）—— 跟下一筆寫入並行；⚠ 跑完之前先別關視窗（通知會沒發）");
        if (m_Message != null) g.Note(m_Message);
        foreach (string l in m_Log) g.Note(l);

        string aAuthor = g.TextField("署名（留言與推狀態記在誰名下）", "Tim", AuthorId).Trim();
        g.Label($"總 {m_All.Count} 張｜未關 {m_Open}｜被阻塞 {m_Blocked}｜stale（in_progress ≥{SCP_TaskStore.STALE_DAYS} 天）{m_Stale}"
            + (m_Broken > 0 ? $"｜時戳壞掉 {m_Broken}（不算進 stale）" : ""));

        if (m_ExpandError != null) g.Note("[注意] 展開子任務的 prefs 讀不出來（當作關）：" + m_ExpandError);
        List<SCP_TaskEntry> aList = Filtered(g);
        var aKids = new Dictionary<int, List<SCP_TaskEntry>>();
        List<SCP_TaskEntry> aRoots = Group(aList, aKids);
        // 展開：每張自己一列、照篩選結果原本的順序；子單在標題上標 └TASK-xxxx（m_ParentOf）
        m_ExpandNow = g.ToggleValue(ExpandId, ExpandSaved());
        if (m_ExpandNow)
        {
            aRoots = aList;
            aKids.Clear();
        }
        int aPages = Math.Max(1, (aRoots.Count + PageSize - 1) / PageSize);
        if (m_Page >= aPages) m_Page = aPages - 1;
        if (m_Page < 0) m_Page = 0;
        g.Label(m_ExpandNow
            ? $"篩選結果 {aList.Count} 張（子任務展開：每張一列，其中掛在主單底下的 {aList.Count(e => m_ParentOf.ContainsKey(e.index))} 張）｜第 {m_Page + 1} / {aPages} 頁"
              + $"（每頁 {PageSize} 張；stale 排最前，其餘依單號由舊到新）"
            : $"篩選結果 {aList.Count} 張（{aRoots.Count} 組：子任務收在主單底下）｜第 {m_Page + 1} / {aPages} 頁"
              + $"（每頁 {PageSize} 組；stale 排最前，其餘依單號由舊到新）");
        if (aList.Count == 0)
        {
            g.Note($"（沒有符合的單。這是「篩不到」不是「系統沒東西」—— 全部有 {m_All.Count} 張）");
            return;
        }
        DrawBatch(g, aList, aAuthor);
        g.Separator();
        foreach (SCP_TaskEntry e in aRoots.Skip(m_Page * PageSize).Take(PageSize)) DrawGroup(g, e, aKids, aAuthor, 0);
    }

    /// <summary>
    /// 子任務收進主單（Tim 2026-10-15，TASK-0600）：主單**也在篩選結果裡**時，子任務不另佔一列、掛在主單底下；
    /// 主單不在結果裡（已結而沒勾含已關、類型篩掉…）⇒ 子任務照舊單獨一列 —— ⛔ 不為了湊組把篩掉的主單撈回來（那等於篩選沒生效）。
    /// 主單認兩邊：子單的 `epic_id`（`553` 或 `TASK-0553`）、主單的 `subtask_indices`；同一張有兩個主單時取 epic_id 那個。
    /// 回傳「組頭」（照篩選結果原本的順序）；oKids ＝ 主單號 → 它在結果裡的子任務（同樣照原本順序）。
    /// </summary>
    static List<SCP_TaskEntry> Group(List<SCP_TaskEntry> iList, Dictionary<int, List<SCP_TaskEntry>> oKids)
    {
        var aIn = new HashSet<int>(iList.Select(e => e.index));
        var aParent = new Dictionary<int, int>();
        foreach (SCP_TaskEntry e in iList)
            foreach (int k in e.subtask_indices)
                if (k != e.index && aIn.Contains(k) && !aParent.ContainsKey(k)) aParent[k] = e.index;
        foreach (SCP_TaskEntry e in iList)
        {
            string aDigits = new string(e.epic_id.Where(char.IsDigit).ToArray());
            if (aDigits.Length > 0 && int.TryParse(aDigits, NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p != e.index && aIn.Contains(p))
                aParent[e.index] = p;
        }
        // 環（A 是 B 的主單、B 又是 A 的）：沿著主單往上走，回到自己 ⇒ 這一張當組頭（⛔ 不然整個環都沒有組頭、從畫面上消失）
        foreach (int i in aParent.Keys.ToList())
        {
            var aSeen = new HashSet<int> { i };
            int c = i;
            while (aParent.TryGetValue(c, out int up))
            {
                if (!aSeen.Add(up)) { aParent.Remove(i); break; }
                c = up;
            }
        }
        var aRoots = new List<SCP_TaskEntry>();
        foreach (SCP_TaskEntry e in iList)
        {
            if (aParent.TryGetValue(e.index, out int p))
            {
                if (!oKids.TryGetValue(p, out List<SCP_TaskEntry>? l)) oKids[p] = l = new List<SCP_TaskEntry>();
                l.Add(e);
            }
            else aRoots.Add(e);
        }
        return aRoots;
    }

    /// <summary>一組：主單那一列＋底下一個「子任務 N 張」摺疊（預設收起；子任務自己的子任務照樣往下收）。</summary>
    void DrawGroup(SCP_Ui g, SCP_TaskEntry e, Dictionary<int, List<SCP_TaskEntry>> iKids, string iAuthor, int iDepth)
    {
        DrawTask(g, e, iAuthor);
        if (!iKids.TryGetValue(e.index, out List<SCP_TaskEntry>? aKids) || aKids.Count == 0 || iDepth > 8) return;
        int aOpenN = aKids.Count(k => !k.IsClosed());
        int aStaleN = aKids.Count(k => IsStale(k, DateTime.UtcNow));
        string aHead = $"└ {e.Id} 的子任務 {aKids.Count} 張（未關 {aOpenN}" + (aStaleN > 0 ? $"、stale {aStaleN}" : "") + "）";
        using (var aFold = g.Fold(aHead, "tasks/sub/" + e.index.ToString(CultureInfo.InvariantCulture), iDefaultOpen: false))
        {
            if (!aFold.Open) return;
            foreach (SCP_TaskEntry k in aKids) DrawGroup(g, k, iKids, iAuthor, iDepth + 1);
        }
    }

    List<SCP_TaskEntry> Filtered(SCP_Ui g)
    {
        string aStatus = g.FieldValue(StatusId + "/value", "open");
        string aType = g.FieldValue(TypeId + "/value", "all");
        string aPersona = g.FieldValue(PersonaId + "/value", "全部");
        string aProject = g.FieldValue(ProjectId + "/value", AllProjects);
        bool aClosed = g.ToggleValue(ClosedId, false);
        DateTime aNow = DateTime.UtcNow;
        IEnumerable<SCP_TaskEntry> q = m_All;
        if (aStatus == "open") q = q.Where(e => aClosed || !e.IsClosed());
        else if (aStatus == "all") q = q.Where(e => aClosed || !e.IsClosed());
        else if (SCP_TaskWire.TryParse(aStatus, out SCP_TaskStatus s)) q = q.Where(e => e.status == s);
        if (aType != "all" && SCP_TaskWire.TryParse(aType, out SCP_TaskType t)) q = q.Where(e => e.type == t);
        if (aProject == NoProject) q = q.Where(e => Project(e).Length == 0);
        else if (aProject != AllProjects) q = q.Where(e => string.Equals(Project(e), aProject, StringComparison.OrdinalIgnoreCase));
        if (aPersona != "全部")
            q = q.Where(e => e.RolesOfAnyCase(aPersona).Count > 0 || string.Equals(e.reporter, aPersona, StringComparison.OrdinalIgnoreCase));
        return q.OrderByDescending(e => IsStale(e, aNow)).ThenBy(e => e.index).ToList();
    }

    string Project(SCP_TaskEntry e) => m_Eff.TryGetValue(e.index, out var x) ? x.project : e.project;

    /// <summary>標題上的專案標記：自己標的 `［Blockside］`、跟著母單的 `［Blockside←TASK-0553］`、沒有 ⇒ 空。</summary>
    string ProjectTag(SCP_TaskEntry e)
    {
        if (!m_Eff.TryGetValue(e.index, out var x) || x.project.Length == 0) return "";
        return "　［" + x.project + (x.from > 0 ? "←TASK-" + x.from.ToString("0000", CultureInfo.InvariantCulture) : "") + "］";
    }

    static bool IsStale(SCP_TaskEntry e, DateTime iNow)
        => e.status == SCP_TaskStatus.in_progress && e.DaysSinceUpdate(iNow) >= SCP_TaskStore.STALE_DAYS;

    void DrawTask(SCP_Ui g, SCP_TaskEntry e, string iAuthor)
    {
        m_Blockers.TryGetValue(e.index, out List<string>? aBlk);
        int aBlkN = aBlk?.Count ?? 0;
        bool aStale = IsStale(e, DateTime.UtcNow);
        string aWho = e.participants.Count == 0 ? "（無參與者）" : string.Join("、", e.participants.Select(p => $"{p.persona}({p.role})"));
        string aTitle = $"{e.Id}　[{e.type}/{e.priority}" + (e.severity == SCP_TaskSeverity.none ? "" : "/" + e.severity) + $"]　{e.status}"
            + (aBlkN > 0 ? $"　[被阻塞 {aBlkN}]" : "") + (aStale ? "　[stale]" : "") + ProjectTag(e)
            + (m_ExpandNow && m_ParentOf.TryGetValue(e.index, out int aUp) ?"　└TASK-" + aUp.ToString("0000", CultureInfo.InvariantCulture) : "")
            + $"　{aWho}　{e.title}";
        using (var aFold = g.Fold(aTitle, "tasks/item/" + e.index.ToString(CultureInfo.InvariantCulture), iDefaultOpen: false))
        {
            if (!aFold.Open) return;
            using (g.IdScope("t" + e.index))
            {
                g.Label($"開單：{e.reporter}　建立 {Local(e.created_at)}　更新 {Local(e.updated_at)}" + (e.closed_at.Length > 0 ? $"　結單 {Local(e.closed_at)}" : ""));
                g.Label("參與：" + aWho);
                if (e.QaPersonas().Count == 0) g.Note("這張單沒有指名 QA ⇒ 結單由開單人或 PM 做，沒有 QA 閘會擋");
                g.Label($"blocked_by: {Ids(e.blocked_by)}　blocks: {Ids(e.blocks)}　related_to: {Ids(e.related_to)}"
                    + (e.epic_id.Length > 0 ? $"　屬於 {e.epic_id}" : "") + (e.subtask_indices.Count > 0 ? $"　子任務 {Ids(e.subtask_indices)}" : ""));
                if (aBlk != null) foreach (string b in aBlk) g.Note("未解 blocker：" + b);
                if (e.commit_shas.Count > 0) g.Label("commit：" + string.Join(" ", e.commit_shas));
                if (e.memory_topic.Length > 0) g.Label("工作記憶：" + e.memory_topic);
                DrawProject(g, e, iAuthor);
                string aPath = SCP_TaskIO.TaskPath(new SCP_DataRoot(m_DataRoot), e.index);
                using (g.Row())
                {
                    // ⚠ 在檢視頁裡**編輯**單檔 ＝ 繞過 `cmd task` 的寫入端（不進時間線、不發通知）—— 那一頁的存檔有衝突閘，但閘不了這件事本身
                    if (g.Button("開啟單檔", "tasks/btn/open-file/" + e.index)) MarkdownViewerPage.Open(g, Controller, m_Model, aPath);
                    g.Note("單檔：" + aPath);
                }

                string aCriteria = SCP_TaskStore.ReadSection(aPath, "## 驗收標準");
                int aDone = SCP_TaskStore.ListCheckedCriteria(aCriteria).Count, aOpenBox = SCP_TaskStore.ListUncheckedCriteria(aCriteria).Count;
                using (var aC = g.Fold($"驗收標準（已勾 {aDone}／未勾 {aOpenBox}）", "tasks/crit/" + e.index, iDefaultOpen: false))
                    if (aC.Open) DrawCriteria(g, e, aCriteria, iAuthor);
                using (var aD = g.Fold("任務描述", "tasks/desc/" + e.index, iDefaultOpen: false))
                    if (aD.Open)
                    {
                        string aDesc = SCP_TaskStore.ReadSection(aPath, "## 任務描述");
                        g.Paragraph(aDesc.Length == 0 ? "（未填）" : aDesc);
                    }

                if (!e.IsClosed()) DrawStatusButtons(g, e, aBlkN, iAuthor);

                g.Separator();
                g.Label($"留言（{e.comments.Count} 則）");
                foreach (SCP_TaskComment c in e.comments)
                {
                    g.Label($"#{c.id}　{c.persona}　{Local(c.at)}");
                    g.Paragraph(c.body);
                }
                string aDraftId = "tasks/draft/" + e.index;
                string aDraft = g.TextField("新留言", "", aDraftId);
                if (aDraft.Trim().Length > 0 && g.Button("送出留言", "tasks/btn/comment/" + e.index))
                {
                    if (!Sign(iAuthor)) return;
                    string aBody = aDraft.Trim();
                    g.SetField(aDraftId, "");
                    Run($"{e.Id} 留言", new Dictionary<string, string> { ["op"] = "comment", ["index"] = e.index.ToString(CultureInfo.InvariantCulture), ["body"] = aBody }, iAuthor);
                }
            }
        }
    }

    /// <summary>
    /// 驗收標準：每一行照印；沒勾的格子前面一顆「勾」（Tim 2026-11-02「TaskManagerPage 可以支援打勾功能嗎」）。
    /// 打勾是簽名、而且沒有「取消勾」的 op ⇒ 二段確認（同結單）。寫入走 `op=check`：`criteria_index` ＝ 未勾清單的序號、
    /// `expect_text` ＝ 那一行的開頭（序號位移 ⇒ 寫入端擋下、零寫入）。
    /// 署名本來勾不掉的格子（<see cref="CheckBlocker"/>）給「代簽」：送出多帶 `qa_note=後台頁`，寫入端放行、簽名註明代簽
    /// （Tim 2026-11-02「全部都能勾」）。署名是空的 ⇒ 不給按鈕。
    /// </summary>
    void DrawCriteria(SCP_Ui g, SCP_TaskEntry e, string iCriteria, string iAuthor)
    {
        if (iCriteria.Length == 0) { g.Paragraph("（未填）"); return; }
        string aIdx = e.index.ToString(CultureInfo.InvariantCulture);
        string aPending = g.FieldValue(PendingId, "");
        var aProse = new List<string>();
        void Flush() { if (aProse.Count > 0) g.Paragraph(string.Join("\n", aProse)); aProse.Clear(); }
        int aN = 0;
        foreach (string aLine in iCriteria.Replace("\r", "").Split('\n'))
        {
            // 未勾格的認法同 SCP_TaskStore.ListUncheckedCriteria（行首 `- [ ] `）⇒ aN 跟寫入端的序號是同一把尺
            if (!aLine.StartsWith("- [ ] ", StringComparison.Ordinal)) { aProse.Add(aLine); continue; }
            Flush();
            int n = ++aN;
            string aBody = aLine.Substring(6).Trim();
            string? aWhy = CheckBlocker(e, aBody, iAuthor);
            bool aProxy = aWhy != null;
            using (g.Row())
            {
                if (iAuthor.Length > 0)
                {
                    string aKey = $"check/{aIdx}/{n}";
                    bool aArmed = aPending == aKey;
                    string aVerb = aProxy ? "代簽" : "勾";
                    if (g.Button(aArmed ? $"確定{aVerb}？再按一次" : aVerb, "tasks/btn/" + aKey))
                    {
                        if (!aArmed) g.SetField(PendingId, aKey);
                        else
                        {
                            g.SetField(PendingId, "");
                            var aArgs = new Dictionary<string, string> { ["op"] = "check", ["index"] = aIdx, ["criteria_index"] = n.ToString(CultureInfo.InvariantCulture) };
                            string aAnchor = CheckAnchor(aBody);
                            if (aAnchor.Length > 0) aArgs["expect_text"] = aAnchor;
                            if (aProxy) aArgs["qa_note"] = ProxyNote;
                            Run($"{e.Id} {aVerb}第 {n} 格", aArgs, iAuthor);
                        }
                    }
                }
                g.Paragraph(aLine + (!aProxy ? "" : iAuthor.Length == 0 ? "　（先填署名）" : $"　（{aWhy} ⇒ {iAuthor} 是代簽，簽名會註明）"));
            }
        }
        Flush();
    }

    /// <summary>代簽送給寫入端的理由（`qa_note`）；簽名落成「✅ Tim 2026-11-02（代簽：後台頁）」。</summary>
    public const string ProxyNote = "後台頁";

    /// <summary>
    /// 署名 iAuthor 不代簽勾得掉這一格嗎？勾得掉回 null，否則回原因（⇒ 頁面改給「代簽」）。
    /// ⚠ 照抄寫入端 `SCP_TaskOps.OpCheck` 的閘（`[signer:]` 只認本人；有 QA ⇒ 只有 QA；沒有 ⇒ 參與者與開單人）——
    ///    兩邊對不上時自測 TaskTickCleanRoom 會叫；畫面跟寫入端說法不同時，以寫入端為準。
    /// </summary>
    public static string? CheckBlocker(SCP_TaskEntry e, string iBody, string iAuthor)
    {
        if (iAuthor.Length == 0) return "署名是空的";
        string? aSigner = SCP_TaskStore.CriteriaSigner(iBody);
        if (aSigner != null) return string.Equals(aSigner, iAuthor, StringComparison.OrdinalIgnoreCase) ? null : $"只有 {aSigner} 本人能勾";
        List<string> aQa = e.QaPersonas();
        if (aQa.Count > 0)
            return aQa.Any(q => string.Equals(q, iAuthor, StringComparison.OrdinalIgnoreCase)) ? null : "本單指名 QA，只有 " + string.Join("、", aQa) + " 能勾";
        if (e.RolesOfAnyCase(iAuthor).Count > 0 || string.Equals(e.reporter, iAuthor, StringComparison.OrdinalIgnoreCase)) return null;
        var aNames = e.participants.Select(p => p.persona).Concat(new[] { e.reporter })
            .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase);
        return "只有參與者與開單人能勾：" + string.Join("、", aNames);
    }

    /// <summary>
    /// `expect_text` 用的錨：那一格的開頭 40 個字元。寫入端把 expect_text 照 `|` 拆成多筆 ⇒ 切在第一個 `|` 之前；
    /// 不切半個代理對。空的（那一行以 `|` 開頭）⇒ 呼叫端不帶 expect_text（寫入端鎖內仍比對整行）。
    /// </summary>
    public static string CheckAnchor(string iBody)
    {
        string a = iBody.Split('|')[0].Trim();
        if (a.Length <= 40) return a;
        int n = char.IsHighSurrogate(a[39]) ? 39 : 40;
        return a.Substring(0, n).TrimEnd();
    }

    /// <summary>
    /// 這張單的專案（TASK-0618）：看得到自己標的／跟著哪一張母單／未分類；改 ＝ `op=update project=`、清 ＝ `unset=project`。
    /// ⚠ 清掉之後若母單有專案，它會變成「跟著母單」—— 不是「未分類」（照實寫在按鈕旁）。
    /// </summary>
    void DrawProject(SCP_Ui g, SCP_TaskEntry e, string iAuthor)
    {
        m_Eff.TryGetValue(e.index, out (string project, int from) x);
        string aNow = e.project.Length > 0 ? e.project
            : x.project.Length > 0 ? $"{x.project}（自己沒標，跟著母單 TASK-{x.from.ToString("0000", CultureInfo.InvariantCulture)}）"
            : "未分類";
        string aIdx = e.index.ToString(CultureInfo.InvariantCulture);
        var link = linked.FirstOrDefault(p=>string.Equals(p.Name,x.project,StringComparison.OrdinalIgnoreCase));
        if (link!=null)
        {
            g.Note(link.State+" · "+link.Root);
            using (g.Row())
            {
                OpenFolderButton(g, link.Root, "tasks/root/"+aIdx,"專案目錄");
                if (link.Docs.Length>0) OpenFolderButton(g,link.Docs,"tasks/docs/"+aIdx,"文件目錄");
                if (link.Skills.Length>0) OpenFolderButton(g,link.Skills,"tasks/skills/"+aIdx,"技能目錄");
            }
        }
        using (g.Row())
        {
            g.Label("專案：" + aNow);
            string aDraftId = "tasks/project/" + aIdx;
            string aDraft = g.TextField("改成", e.project, aDraftId).Trim();
            if (aDraft.Length > 0 && !string.Equals(aDraft, e.project, StringComparison.Ordinal)
                && g.Button("設定專案", "tasks/btn/project/" + aIdx) && Sign(iAuthor))
                Run($"{e.Id} 專案 → {aDraft}", new Dictionary<string, string> { ["op"] = "update", ["index"] = aIdx, ["project"] = aDraft }, iAuthor);
            if (e.project.Length > 0 && g.Button("清掉專案", "tasks/btn/unproject/" + aIdx) && Sign(iAuthor))
                Run($"{e.Id} 清掉專案", new Dictionary<string, string> { ["op"] = "update", ["index"] = aIdx, ["unset"] = "project" }, iAuthor);
        }
    }

    /// <summary>
    /// 整理（TASK-0618）：把**目前篩選結果**一次設成某個專案 —— 二段確認；一張一張打 `op=update`，每張各進時間線。
    /// 已經是那個專案（自己標的）的單跳過；跟著母單的子單也會被標上自己的（標了就不再跟著母單換）。
    /// </summary>
    void DrawBatch(SCP_Ui g, List<SCP_TaskEntry> iList, string iAuthor)
    {
        using (var aFold = g.Fold($"整理：把篩選結果 {iList.Count} 張設成同一個專案", "tasks/batch/fold", iDefaultOpen: false))
        {
            if (!aFold.Open) return;
            string aName = g.TextField("專案", "", BatchProjectId).Trim();
            List<SCP_TaskEntry> aTodo = iList.Where(e => !string.Equals(e.project, aName, StringComparison.Ordinal)).ToList();
            g.Note(aName.Length == 0 ? "先填專案名（既有的：" + string.Join("、", m_ProjectCounts.Keys.Where(k => k.Length > 0)) + "）"
                : $"會改 {aTodo.Count} 張（{iList.Count - aTodo.Count} 張本來就是 `{aName}`）；寫入照舊走 cmd task，名字跟既有專案只差大小寫會被擋");
            if (aName.Length == 0 || aTodo.Count == 0) return;
            string aKey = "batch/" + aName + "/" + aTodo.Count;
            bool aArmed = g.FieldValue(PendingId, "") == aKey;
            if (!g.Button(aArmed ? $"確定把 {aTodo.Count} 張設成 {aName}？再按一次" : $"設成 {aName}", "tasks/btn/batch")) return;
            if (!aArmed) { g.SetField(PendingId, aKey); return; }
            g.SetField(PendingId, "");
            if (!Sign(iAuthor)) return;
            var aIdx = aTodo.Select(e => e.index).ToList();
            Start($"{aIdx.Count} 張設成專案 {aName}", () =>
            {
                var o = new JobOut();
                int aOk = 0; var aFail = new List<string>();
                foreach (int i in aIdx)
                {
                    SCP_CmdResult r = TaskDispatch(WriteArgs(new Dictionary<string, string>
                    {
                        ["op"] = "update", ["index"] = i.ToString(CultureInfo.InvariantCulture), ["project"] = aName,
                    }, iAuthor));
                    Collect(r, iAuthor, o);
                    if (r.ExitCode == 0) aOk++;
                    else aFail.Add($"TASK-{i:0000}（exit {r.ExitCode}）");
                    // 第一張就被擋（撞名、名字不合法）⇒ 後面每張都會一樣被擋 ⇒ 停
                    if (r.ExitCode == 1 && aOk == 0) { aFail.Add("⇒ 第一張就被擋下，後面沒有再打（原因見回傳檔）"); break; }
                }
                o.Message = $"專案 {aName}：成功 {aOk} 張" + (aFail.Count > 0 ? "；沒成功：" + string.Join("、", aFail) : "");
                return o;
            });
        }
    }

    void DrawStatusButtons(SCP_Ui g, SCP_TaskEntry e, int iBlockers, string iAuthor)
    {
        string aIdx = e.index.ToString(CultureInfo.InvariantCulture);
        using (g.Row())
        {
            foreach (SCP_TaskStatus s in new[] { SCP_TaskStatus.todo, SCP_TaskStatus.in_progress, SCP_TaskStatus.in_review })
            {
                if (e.status == s) continue;
                if (g.Button("改為 " + s, $"tasks/btn/{s}/{aIdx}") && Sign(iAuthor))
                    Run($"{e.Id} 改為 {s}", new Dictionary<string, string> { ["op"] = "update", ["index"] = aIdx, ["status"] = s.ToString() }, iAuthor);
            }
            // 結單：二段確認。有未解 blocker 時 done 不給按（寫入端也會擋 —— 這裡是讓人先看到為什麼）。
            string aPending = g.FieldValue(PendingId, "");
            foreach (SCP_TaskStatus s in new[] { SCP_TaskStatus.done, SCP_TaskStatus.cancelled })
            {
                if (s == SCP_TaskStatus.done && iBlockers > 0) continue;
                string aKey = $"{s}/{aIdx}";
                bool aArmed = aPending == aKey;
                if (!g.Button(aArmed ? $"確定 {s}？再按一次" : $"結單 {s}", $"tasks/btn/{aKey}")) continue;
                if (!aArmed) { g.SetField(PendingId, aKey); continue; }
                g.SetField(PendingId, "");
                if (!Sign(iAuthor)) continue;
                var aArgs = new Dictionary<string, string>
                {
                    ["op"] = "resolve", ["index"] = aIdx, ["status"] = s.ToString(), ["confirm"] = "1",
                    ["note"] = $"後台頁結單（{iAuthor}）",
                };
                List<string> aQa = e.QaPersonas();
                if (aQa.Count > 0 && !aQa.Any(q => string.Equals(q, iAuthor, StringComparison.OrdinalIgnoreCase)))
                    aArgs["qa_note"] = $"後台頁代簽（{iAuthor}；本單 QA：{string.Join(" / ", aQa)}）";
                Run($"{e.Id} 結單 {s}", aArgs, iAuthor);
            }
        }
        if (iBlockers > 0) g.Note($"有 {iBlockers} 個未解 blocker ⇒ 不能結 done（cancelled 可以 —— 取消一張被卡的單是合理的）");
    }

    bool Sign(string iAuthor)
    {
        if (iAuthor.Length > 0) return true;
        m_Message = "署名是空的 ⇒ 這次沒有動作（時間線要記在誰名下，⛔ 不猜）";
        return false;
    }

    // ── 寫入：一律 `cmd task`（背景跑）──────────────────────────

    /// <summary>
    /// 一筆 `cmd task` 的參數：署名、資料根；會重畫的宿主再帶 `push=later`（推送與通知交給推送線）＋ `pull_every`。
    /// 不會重畫的宿主（CLI 單次 render、自測）⇒ 照舊整筆同步跑完（推送、通知都在 cmd task 裡）。
    /// </summary>
    Dictionary<string, string> WriteArgs(Dictionary<string, string> iArgs, string iAuthor)
    {
        iArgs["persona"] = iAuthor;
        iArgs["data_root"] = m_DataRoot;
        if (SCP_GuiHost.RedrawsContinuously)
        {
            iArgs["push"] = "later";
            iArgs["pull_every"] = PullEverySec.ToString(CultureInfo.InvariantCulture);
        }
        return iArgs;
    }

    static string Val(SCP_CmdResult r, string iKey) => r.Values.LastOrDefault(kv => kv.Key == iKey).Value ?? "";

    /// <summary>寫完那一筆留下給推送線的東西：有延後的提交 ⇒ 要推；有延後的通知 ⇒ 推完發。</summary>
    static void Collect(SCP_CmdResult r, string iAuthor, JobOut o)
    {
        bool aNotify = Val(r, "notify_deferred") == "1";
        if (Val(r, "push_deferred") != "1" && !aNotify) return;
        o.PushDue = true;
        o.Persona = iAuthor;
        string aJson = Val(r, "notices_json");
        if (aNotify && aJson.Length > 2) o.Notices.Add((iAuthor, aJson));
    }

    void Run(string iLabel, Dictionary<string, string> iArgs, string iAuthor)
    {
        Dictionary<string, string> aArgs = WriteArgs(iArgs, iAuthor);
        Start(iLabel, () =>
        {
            var o = new JobOut();
            SCP_CmdResult r = TaskDispatch(aArgs);
            Collect(r, iAuthor, o);
            string aHead = r.Lines.LastOrDefault(l => l.StartsWith("✓", StringComparison.Ordinal) || l.StartsWith("·", StringComparison.Ordinal)
                                                      || l.StartsWith("✗", StringComparison.Ordinal) || l.StartsWith("⛔", StringComparison.Ordinal)) ?? "";
            string aTail = r.ExitCode switch
            {
                0 => "",
                1 => "　⇒ 被閘擋下（零寫入）—— 原因見回傳檔" + (r.Outputs.Count > 0 ? "：" + r.Outputs[0] : ""),
                7 => "　⇒ **結果不明**（等不到寫入端回執）—— 先重新讀取看單子，⛔ 別直接再按一次",
                _ => $"　⇒ exit {r.ExitCode}（確定沒寫）",
            };
            o.Message = $"{iLabel}：{(aHead.Length > 0 ? aHead : "exit " + r.ExitCode)}{aTail}";
            return o;
        });
    }

    void Start(string iLabel, Func<JobOut> iJob)
    {
        if (SCP_GuiHost.RedrawsContinuously)
        {
            // 同一個動作已經在跑或在排 ⇒ 不重排（連點兩下 ≠ 要做兩次）
            if (m_Job != null && m_JobLabel == iLabel || m_Queue.Any(q => q.Label == iLabel))
            {
                m_Message = $"「{iLabel}」已經在跑或在排了 ⇒ 這次沒有再排一筆";
                return;
            }
            m_Queue.Enqueue((iLabel, iJob));
            m_Message = null;
            StartNext();
            return;
        }
        // 不會重畫的宿主（CLI 單次 render）：背景跑等於把答案丟掉 —— 這裡同步。
        try { Log(iJob().Message); }
        catch (Exception e) { Log("那一步炸了：" + e.GetType().Name + ": " + e.Message); }
        m_Loaded = false;
    }

    void StartNext()
    {
        if (m_Job != null || m_Queue.Count == 0) return;
        (string aLabel, Func<JobOut> aJob) = m_Queue.Dequeue();
        m_JobLabel = aLabel;
        m_Job = Task.Run(aJob);
    }

    void Log(string iLine)
    {
        m_Log.Add(iLine);
        while (m_Log.Count > LogKeep) m_Log.RemoveAt(0);
    }

    void PumpJob()
    {
        // ① 寫入線：收結果 ⇒ 接著跑下一筆；佇列空了才重讀（重讀要掃全部單檔，排隊中每筆都重讀只是拖慢）
        if (m_Job != null && m_Job.IsCompleted)
        {
            Task<JobOut> aJob = m_Job;
            m_Job = null;
            try
            {
                JobOut o = aJob.Result;
                Log(o.Message);
                if (o.PushDue) { m_PushDue = true; m_PushPersona = o.Persona; m_Deferred.AddRange(o.Notices); }
            }
            catch (Exception e) { Log("那一步炸了：" + e.GetType().Name + ": " + e.Message); }
            if (m_Queue.Count == 0) m_Loaded = false;   // 回讀磁碟才是判準
            StartNext();
        }
        // ② 推送線：跑完收結果；有新的延後提交 ⇒ 再開一輪（這一輪開始之前提交的都會一起推；之後的等下一輪）
        if (m_Tail != null && m_Tail.IsCompleted)
        {
            Task<List<string>> aTail = m_Tail;
            m_Tail = null;
            m_TailNotices = 0;
            try { foreach (string l in aTail.Result) Log(l); }
            catch (Exception e) { Log("推送與通知那一步炸了：" + e.GetType().Name + ": " + e.Message + " —— 提交還在本機（下次寫、讀單時會推）"); }
        }
        if (m_Tail == null && m_PushDue)
        {
            var aNotices = new List<(string Persona, string Json)>(m_Deferred);
            m_Deferred.Clear();
            m_PushDue = false;
            m_TailNotices = aNotices.Count;
            string aRoot = m_DataRoot, aWho = m_PushPersona;
            m_Tail = Task.Run(() => TaskTail(aRoot, aWho, aNotices));
        }
    }

    static string Ids(List<int> iList)
        => iList.Count == 0 ? "—" : string.Join(" ", iList.Select(i => "TASK-" + i.ToString("0000", CultureInfo.InvariantCulture)));

    /// <summary>UTC ISO → 本地 `MM-dd HH:mm`（顯示層才轉當地）。解析不了原樣印。</summary>
    static string Local(string iIso)
    {
        if (!DateTime.TryParse(iIso, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime aUtc)) return iIso;
        return DateTime.SpecifyKind(aUtc, DateTimeKind.Utc).ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
    }
}
