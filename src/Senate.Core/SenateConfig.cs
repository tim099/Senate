// 區塊職責：Senate 的本機設定 —— 這台機器上的路徑、介面、喚醒、銀行、安裝設定。
// 物理意義：Senate 是獨立 repo，
//           所以路徑必須是資料，不能寫死。
//           ⇒ 設定檔分兩份，職責不同：
//             · SenateData/config/senate.local.example.json —— **入版控**的樣板（沒有機器路徑）
//             · senate.local.json               —— **不入版控**的實際設定（有絕對路徑）
//           🩸 為什麼一定要分開：機器路徑一旦進了版控，下一台機器 clone 下來會拿到
//             「看起來設定好了、但指向不存在的磁碟」的狀態 —— 那跟「還沒設定」不同形卻同樣安靜。
// 數值影響：純資料 + 讀寫檔。找不到設定檔**不當錯誤**（回 null 並由呼叫端說「還沒 init」），
//           但「檔在、內容壞」是錯誤 —— 這兩態不得同形。
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SCP.Core.Gui;
using SCP.Core.Reflect;

namespace Senate.Core;

/// <summary>
/// 介面顯示偏好（尺寸／文字寬）。**這台機器的事**，所以住在不入版控的 senate.local.json ——
/// 進了版控就會變成「別人的螢幕決定我的字級」。
/// <para>⚠ 這裡只存「使用者選了什麼」，不存推導值。基準尺寸與縮放規則的唯一來源是
/// <see cref="SCP_GuiStyle"/>；設定檔複製一份基準值就是第二個真相源。</para>
/// </summary>
public sealed class SenateUiSettings
{
    /// <summary>全域縮放。預設走 <see cref="SCP_GuiStyle.DefaultScale"/>（2.0 —— 1.0 實測太小）。</summary>
    public float Scale { get; set; } = SCP_GuiStyle.DefaultScale;

    /// <summary>純文字輸出寬（字元格）。⚠ 不吃 Scale —— 終端機的一格是字元不是像素。</summary>
    public int TextWidth { get; set; } = SCP_GuiTextRenderer.DefaultWidth;

    public SCP_GuiStyle ToStyle()
    {
        var aStyle = new SCP_GuiStyle();
        aStyle.SetScale(Scale);
        aStyle.TextWidth = Math.Max(40, TextWidth);
        return aStyle;
    }

    public static SenateUiSettings FromStyle(SCP_GuiStyle iStyle)
        => new() { Scale = iStyle.Scale, TextWidth = iStyle.TextWidth };
}

/// <summary>
/// 喚醒／登入相關設定 —— **persona 資料在哪台機器的哪個資料夾**。
/// <para>信件庫可以被搬走、可以是另一台的網路磁碟 ⇒ 顯式一格。</para>
/// </summary>
public sealed class AwakeningSettings
{
    /// <summary>
    /// persona 信件夾根目錄（絕對路徑），例如
    /// <c>&lt;資料根&gt;/ChatTavern/baton/letters</c>。空 ＝ 還沒設定。
    /// </summary>
    public string LettersRoot { get; set; } = "";

    /// <summary>本版不認得的欄位（含 <c>"//"</c> 註解鍵）—— 讀進來、寫回去，原樣保留。</summary>
    /// <remarks>⚠ [SCP_Ignore]：不進畫面、不進自動序列化（同 <see cref="SenateConfig.Extra"/>）。</remarks>
    [JsonExtensionData]
    [SCP_Ignore]
    public Dictionary<string, JsonElement> Extra { get; set; } = new();
}

/// <summary>
/// 銀行設定。⚠ 2026-09-17 之後這一區**沒有任何生效的欄位**了（銀行根改成推導）。
/// 區塊留著是為了讓舊檔裡的值讀得回來、能被指著說「這一格已經不生效」。
/// </summary>
public sealed class BankSettings
{
    /// <summary>
    /// ⛔ **已停用**（Tim 2026-09-17）：銀行根改成 <c>&lt;資料根&gt;/Bank</c> 的**推導值**，不再有人填它。
    /// <para>欄位沒有直接刪掉，是因為刪了之後舊檔裡那個值會掉進 <see cref="Extra"/> ——
    /// 原樣保留、原樣寫回、而且**沒有任何一層會說它不生效**。
    /// 留在這裡才有東西可以拿去比對並出聲（見 <see cref="DeadBankRootWarning"/>）。</para>
    /// </summary>
    public string BankRoot { get; set; } = "";

    /// <summary>
    /// 設定檔還留著一個**不生效**的 <c>bankRoot</c> 時回一句話（沒有就回 null）。
    /// <para>⚠ 判準是「填過東西」而不是「填得對不對」：改設定卻沒生效的症狀是**什麼都沒發生**，
    /// 而那跟「我本來就沒設」在畫面上同形。</para>
    /// </summary>
    public string? DeadBankRootWarning()
        => string.IsNullOrWhiteSpace(BankRoot)
            ? null
            : $"⚠ 設定檔的 `bank.bankRoot` 還留著 `{BankRoot}`，而它 **2026-09-17 起不生效**"
              + "（銀行根已改成 `<資料根>/Bank` 的推導值）—— 要換銀行位置請改資料根。";

    /// <summary>本版不認得的欄位（含 <c>"//"</c> 註解鍵）—— 讀進來、寫回去，原樣保留。</summary>
    /// <remarks>⚠ [SCP_Ignore]：不進畫面、不進自動序列化（同其他區塊）。</remarks>
    [JsonExtensionData]
    [SCP_Ignore]
    public Dictionary<string, JsonElement> Extra { get; set; } = new();
}

/// <summary>
/// 安裝系統的設定（TASK-0375）：套件裝進哪一份 Python、模型下載到哪裡。
/// <para>兩格都是**空白＝用預設**（系統 Python／HF 預設快取），不是「還沒設定所以不能用」。</para>
/// </summary>
public sealed class InstallSettings
{
    /// <summary>Python 環境的資料夾（安裝目錄或 venv）。空 ＝ 自動找系統安裝的 Python。</summary>
    public string PythonEnvRoot { get; set; } = "";

    /// <summary>Hugging Face 快取根（HF_HOME）。空 ＝ HF 預設（%USERPROFILE%/.cache/huggingface）。</summary>
    public string ModelsRoot { get; set; } = "";

    /// <summary>本版不認得的欄位（含 <c>"//"</c> 註解鍵）—— 讀進來、寫回去，原樣保留。</summary>
    [JsonExtensionData]
    [SCP_Ignore]
    public Dictionary<string, JsonElement> Extra { get; set; } = new();
}

/// <summary>
/// 這台機器上 Senate 的**全域路徑**（TASK-0390，Tim 2026-10-07：Senate＝Server、Valhalla＝資料 repo）。
/// <para>值的意義與解析在 <c>SCP_PathRegistry</c>；本類只負責「存在檔裡哪一格」—— 讀寫一律經 <see cref="SenatePathBinding"/>。</para>
/// </summary>
public sealed class SenatePathsSettings
{
    /// <summary>AgentCommands 資料根（`SCP_PathId.AgentCommandsRoot`）。空／<c>"auto"</c> ＝ <c>&lt;Senate 專案根&gt;/Valhalla</c>（自帶的最小資料樹）。</summary>
    public string AgentCommandsRoot { get; set; } = "";

    /// <summary>詞典根（`SCP_PathId.GlossaryRoot`）。<c>"auto"</c> ＝ <c>&lt;Senate 專案根&gt;/Glossary</c>。</summary>
    public string GlossaryRoot { get; set; } = "auto";

    /// <summary>外部漫畫庫根（`SCP_PathId.ComicRoot`）。空字串 ＝ 沒有外部漫畫庫。</summary>
    public string ComicRoot { get; set; } = "";

    /// <summary>本版不認得的欄位 —— 讀進來、寫回去，原樣保留。</summary>
    [JsonExtensionData]
    [SCP_Ignore]
    public Dictionary<string, JsonElement> Extra { get; set; } = new();
}

/// <summary>
/// 一個綁定的外部專案（Tim 2026-10-19：「讓 CLI 支援綁定外部專案&amp;文件」「把目前的Blocksail &amp; Blockside綁定吧
/// (同時跟 /scp-task 系統整合 可以知道這個task對應專案路徑在哪裡」）。
/// <para>名字跟任務單的 <c>project</c> 欄位同一把尺（不分大小寫）；<see cref="Docs"/> 有填 ⇒ 接成文件根（<c>senate cmd doc</c>、skill 的 <c>docs:</c>）。</para>
/// </summary>
public sealed class LinkedProjectSettings
{
    public string State { get; set; } = "active";
    public string Id { get; set; } = "";
    /// <summary>專案名（任務單 <c>project</c> 寫的那個名字，例 <c>Blocksail</c>）。</summary>
    public string Name { get; set; } = "";

    /// <summary>專案根（絕對路徑）。</summary>
    public string Path { get; set; } = "";

    /// <summary>文件資料夾：相對於 <see cref="Path"/>（例 <c>docs</c>）或絕對路徑；空 ＝ 沒有。</summary>
    public string Docs { get; set; } = "";

    /// <summary>本版不認得的欄位 —— 讀進來、寫回去，原樣保留。</summary>
    [JsonExtensionData]
    [SCP_Ignore]
    public Dictionary<string, JsonElement> Extra { get; set; } = new();

    /// <summary>文件資料夾的絕對路徑（空 ＝ 沒設）。</summary>
    public string DocsAbsolute()
        => string.IsNullOrWhiteSpace(Docs) ? ""
         : (System.IO.Path.IsPathRooted(Docs) ? Docs : System.IO.Path.Combine(Path, Docs)).Replace('\\', '/');
}

/// <summary>
/// 一份資料跟哪一個遠端 git repo 的哪一條 branch 同步（Tim 2026-10-22：「支援填寫git repo與branch 自動同步到遠端的git repo」）。
/// <para>兩格都填才算設定；空 ＝ 不同步（照舊只寫本機）。本機目錄**不存在這裡**——它由資料根推導（能推導的路徑不准被儲存）。</para>
/// </summary>
public sealed class SyncTargetSettings
{
    /// <summary>遠端 repo（clone 用的那個網址或路徑），例 <c>https://github.com/tim099/Tasks.git</c>。</summary>
    public string Repo { get; set; } = "";

    /// <summary>同步哪一條 branch，例 <c>master</c>。</summary>
    public string Branch { get; set; } = "";

    /// <summary>本版不認得的欄位 —— 讀進來、寫回去，原樣保留。</summary>
    [JsonExtensionData]
    [SCP_Ignore]
    public Dictionary<string, JsonElement> Extra { get; set; } = new();

    /// <summary>兩格都填了才算「要同步」—— 只填一格是沒填完，⛔ 不猜另一格。</summary>
    [JsonIgnore]
    [SCP_Ignore]
    public bool IsSet => Repo.Trim().Length > 0 && Branch.Trim().Length > 0;
}

/// <summary>哪些資料要同步到遠端（任務單、閱讀筆記、工作記憶；畫像之後照同一形狀加）。</summary>
public sealed class SyncSettings
{
    /// <summary>任務單（<c>&lt;資料根&gt;/Tasks</c>）的遠端。</summary>
    public SyncTargetSettings Tasks { get; set; } = new();

    /// <summary>閱讀筆記與書稿（<c>&lt;資料根&gt;/BookNotes</c>：閱讀庫 Library/、書的草稿）的遠端。</summary>
    public SyncTargetSettings BookNotes { get; set; } = new();

    /// <summary>工作記憶（<c>&lt;資料根&gt;/WorkMemory</c>：各主題資料夾、墓碑）的遠端。</summary>
    public SyncTargetSettings WorkMemory { get; set; } = new();

    /// <summary>本版不認得的欄位 —— 讀進來、寫回去，原樣保留。</summary>
    [JsonExtensionData]
    [SCP_Ignore]
    public Dictionary<string, JsonElement> Extra { get; set; } = new();
}

/// <summary>senate.local.json 的根物件。</summary>
public sealed class SenateConfig
{
    /// <summary>設定格式版本。讀到未知版本要**擋下並說出來**，不要盡力而為。</summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>全域路徑（資料根／詞典根／漫畫庫根）。⚠ 不屬於任何專案。</summary>
    public SenatePathsSettings Paths { get; set; } = new();

    /// <summary>
    /// 這次 Load 有沒有把舊檔「住在專案上的路徑」搬進 <see cref="Paths"/>（說明文字；空 ＝ 沒搬）。
    /// ⚠ 只在記憶體 —— 下一次 Save 才落檔（Load 不寫檔）。
    /// </summary>
    [JsonIgnore]
    [SCP_Ignore]
    public string PathsMigrationNote { get; set; } = "";

    /// <summary>介面顯示偏好。舊設定檔沒有這個區塊 ⇒ 用預設（那是「沒設過」，不是 0）。</summary>
    public SenateUiSettings Ui { get; set; } = new();

    /// <summary>
    /// 喚醒／登入設定（persona 信件庫在哪）。舊設定檔沒有這個區塊 ⇒ 用預設，
    /// 而預設的 <c>lettersRoot</c> 是空字串 ＝「還沒設定」，**不是**某個猜出來的路徑。
    /// <para>純新增欄位 ⇒ schemaVersion 不動（1）：舊檔讀得進來、寫回去會多這一段。</para>
    /// </summary>
    public AwakeningSettings Awakening { get; set; } = new();

    /// <summary>
    /// 銀行設定（新版帳本住哪）。
    /// <para>⚠ **跨專案共用同一套**就是它存在的理由（Tim 2026-09-14）：LY／Bar／Senate 指到同一個根，
    /// 錢才只有一份。舊 Treasury 從各專案自己的資料根推出來 ⇒ **一個區一本帳**，
    /// 而「別區的綁定卻在本區有餘額」（`Codex` 246／`Luna` 84，2026-09-14 實測）
    /// 沒有任何一層會喊。</para>
    /// <para>純新增欄位 ⇒ schemaVersion 不動（1）：舊檔讀得進來、寫回去會多這一段。</para>
    /// </summary>
    public BankSettings Bank { get; set; } = new();

    /// <summary>安裝系統（TASK-0375）。純新增欄位 ⇒ schemaVersion 不動；舊檔沒有這一段 ⇒ 兩格空白＝用預設。</summary>
    public InstallSettings Install { get; set; } = new();

    /// <summary>
    /// 綁定的外部專案（<see cref="LinkedProjectSettings"/>）。純新增欄位 ⇒ schemaVersion 不動；舊檔沒有 ⇒ 空清單。
    /// <para>⚠ 不叫 <c>projects</c>：那個鍵是舊的 Unity 專案清單，讀檔時會被當成舊資料拿掉（<see cref="MigrateLegacyProjects"/>）。</para>
    /// </summary>
    /// <remarks>[SCP_Ignore]：清單不進自動畫面（手改設定檔）。</remarks>
    [SCP_Ignore]
    public List<LinkedProjectSettings> LinkedProjects { get; set; } = new();

    /// <summary>
    /// 資料同步到遠端 git repo（<see cref="SyncSettings"/>）。純新增欄位 ⇒ schemaVersion 不動；舊檔沒有 ⇒ 全部不同步。
    /// </summary>
    /// <remarks>[SCP_Ignore]：在「路徑管理」頁編（同一份檔），不進自動畫面。</remarks>
    [SCP_Ignore]
    public SyncSettings Sync { get; set; } = new();

    /// <summary>
    /// 本版不認得的欄位（含 <c>"//"</c> 註解鍵）—— 讀進來、寫回去，原樣保留。
    /// <para>🩸 2026-08-23：介面尺寸寫回設定檔的第一版把使用者手寫的 <c>"//"</c> 註解整行吃掉了。
    /// 那不是「格式化差異」，是**寫入端省略不可逆**：projects 還在，所以看起來一切正常。
    /// ⇒ 反序列化丟掉的東西，序列化就再也寫不回來 —— 除非像這樣顯式接住。</para>
    /// </summary>
    /// <remarks>⚠ [SCP_Ignore]：同上 —— 不進畫面、不進自動序列化。</remarks>
    [JsonExtensionData]
    [SCP_Ignore]
    public Dictionary<string, JsonElement> Extra { get; set; } = new();


    public const int CurrentSchemaVersion = 1;

    static readonly JsonSerializerOptions s_Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,

        // 🩸 不設 Encoder 的話中文會被寫成 \uXXXX：檔案還是合法 JSON，但**人看不懂了** ——
        //    而這份檔的前提就是「使用者會自己手改」。只有機器讀得懂的註解等於沒有註解。
        //    （這裡的 Unsafe 指的是不做 HTML 轉義；本檔寫的是磁碟，不會被塞進網頁。）
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>本機設定檔的預設位置。⚠ 版面的決定點是 <see cref="SenatePaths"/>，本處只是轉呼叫。</summary>
    public static string DefaultPath(string iRepoRoot) => SenatePaths.LocalConfig(iRepoRoot);

    /// <summary>入版控的樣板位置。⚠ 同上，版面在 <see cref="SenatePaths"/>。</summary>
    public static string ExamplePath(string iRepoRoot) => SenatePaths.ExampleConfig(iRepoRoot);

    /// <summary>
    /// 讀設定。**檔案不存在 → 回 null**（那是「還沒 init」，不是錯誤）；
    /// 檔在但解析失敗或版本不認得 → 丟例外（那是真的壞了，不可靜默降級）。
    /// </summary>
    public static SenateConfig? Load(string iPath)
    {
        if (!File.Exists(iPath)) return null;
        string aText = File.ReadAllText(iPath);
        SenateConfig? aCfg;
        try { aCfg = JsonSerializer.Deserialize<SenateConfig>(aText, s_Json); }
        catch (JsonException e) { throw new InvalidDataException($"設定檔解析失敗：{iPath}\n{e.Message}", e); }

        if (aCfg == null) throw new InvalidDataException($"設定檔內容是 null：{iPath}");
        if (aCfg.SchemaVersion != CurrentSchemaVersion)
            throw new InvalidDataException(
                $"設定檔 schemaVersion={aCfg.SchemaVersion}，本版只認得 {CurrentSchemaVersion}：{iPath}");
        aCfg.MigrateLegacyProjects(HasTopLevel(aText, "paths"));
        return aCfg;
    }

    static bool HasTopLevel(string iJson, string iName)
    {
        try
        {
            using JsonDocument aDoc = JsonDocument.Parse(iJson, new JsonDocumentOptions
                { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            foreach (JsonProperty p in aDoc.RootElement.EnumerateObject())
                if (string.Equals(p.Name, iName, StringComparison.OrdinalIgnoreCase)) return true;
        }
        catch (JsonException) { }
        return false;
    }

    /// <summary>
    /// 舊檔的 `projects`（已移除的 Unity 專案清單）落在 <see cref="Extra"/> ⇒ 拿掉（下次 Save 就不寫回去）。
    /// 舊檔沒有 `paths` 區塊 ⇒ 先從**唯一啟用的那一筆**把資料根／詞典根／漫畫庫根搬進 <see cref="Paths"/>；
    /// 啟用的不唯一 ⇒ 不替人挑，留空並在 <see cref="PathsMigrationNote"/> 說明。
    /// </summary>
    void MigrateLegacyProjects(bool iHasPathsBlock)
    {
        string? aKey = Extra.Keys.FirstOrDefault(k => string.Equals(k, "projects", StringComparison.OrdinalIgnoreCase));
        if (aKey == null) return;
        JsonElement aList = Extra[aKey];
        Extra.Remove(aKey);
        PathsMigrationNote = "舊檔的 `projects`（Unity 專案清單）已不再使用 ⇒ 下次存檔拿掉";
        if (iHasPathsBlock || aList.ValueKind != JsonValueKind.Array) return;

        static string? Str(JsonElement iObj, string iName)
        {
            foreach (JsonProperty p in iObj.EnumerateObject())
                if (string.Equals(p.Name, iName, StringComparison.OrdinalIgnoreCase))
                    return p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
            return null;
        }
        static bool Enabled(JsonElement iObj)
        {
            foreach (JsonProperty p in iObj.EnumerateObject())
                if (string.Equals(p.Name, "enabled", StringComparison.OrdinalIgnoreCase)) return p.Value.ValueKind != JsonValueKind.False;
            return true;
        }

        var aEnabled = aList.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object && Enabled(p)).ToList();
        if (aEnabled.Count != 1)
        {
            if (aEnabled.Any(p => Str(p, "agentCommandsRoot") != null || Str(p, "glossaryRoot") != null || Str(p, "comicRoot") != null))
                PathsMigrationNote = $"舊檔的路徑住在專案上，但啟用的專案有 {aEnabled.Count} 個 ⇒ 不替你挑；到「路徑管理」頁填全域那幾格";
            return;
        }
        JsonElement aP = aEnabled[0];
        string? aData = Str(aP, "agentCommandsRoot");
        string? aGlo = Str(aP, "glossaryRoot");
        string? aComic = Str(aP, "comicRoot");
        // 舊的 "auto" 是「從 Unity 專案推」—— 那條路不存在 ⇒ 不搬 auto，留空（＝走 Senate 自帶的資料樹）
        if (aData != null && !string.Equals(aData.Trim(), "auto", StringComparison.OrdinalIgnoreCase)) Paths.AgentCommandsRoot = aData;
        if (aGlo != null) Paths.GlossaryRoot = aGlo;
        if (aComic != null) Paths.ComicRoot = aComic;
        if (aData != null || aGlo != null || aComic != null)
            PathsMigrationNote = $"舊檔的資料根／詞典根／漫畫庫根住在專案「{Str(aP, "name")}」上 ⇒ 已搬進全域 `paths`（下次存檔落盤）";
    }

    // Other settings pages keep a draft. Preserve project changes made after that draft was opened.
    public void SaveKeepingProjects(string path)
    {
        LinkedProjects = Load(path)?.LinkedProjects ?? LinkedProjects;
        Save(path);
    }

    public void Save(string iPath)
    {
        string? aDir = Path.GetDirectoryName(iPath);
        if (!string.IsNullOrEmpty(aDir)) Directory.CreateDirectory(aDir);
        File.WriteAllText(iPath, JsonSerializer.Serialize(this, s_Json) + "\n");
    }
}
