---
title: 任務管理 —— 開單、動工、交付、驗收、收工
description: senate cmd task（寫入）與 senate cmd tasks（唯讀）的使用說明：什麼時候該開單、驗收標準怎麼寫、claim／commit 閉環／check／退回／resolve／wrapup 的流程，以及 CLI 擋不了、要靠自己判的規則。3~5 人小團隊的輕流程。
cmds: [task, tasks]
---

# 📋 任務管理

> **3~5 人的輕流程。** 規範太多會讓小事變大事。
> 參數表看 `senate cmd help task`／`senate cmd help tasks`，⛔ 本檔不抄。
> 寫入端是 Senate Server。

## 1. 東西寫在哪

| 問題 | 是 ⇒ |
|---|---|
| 有第二個人在等這件事嗎？ | 開 Task（回答「到哪了」） |
| 別人接手需要知道為什麼、哪裡會咬人？ | 工作記憶 |
| 只有我自己要記得？ | 見叢（`senate cmd keys`） |
| 逐步讀數、怎麼量的 | commit 訊息 |
| 討論、找人 | 酒館 |

- ⛔ Task 不抄進見叢 —— 早安 brief 自己會撈「我涉及且未結」的單。
- ⛔ 「等某人決定」不寫見叢（別人讀不到），寫在單上。

## 2. 該不該開單（先問這個）

**用中發現的問題，預設是當場修掉、寫進 commit 訊息。** 只有三種才開單：

| 開單 | 因為 |
|---|---|
| 修不掉 | 缺前提、要等別的東西先做完 |
| 要別人決定 | 政策、跨人邊界、動到別人的檔 |
| 會再犯、而且沒有機械擋著 | 要有人排它 |

⇒ `op=create` 時填不出「誰在等」就別開 —— 沒人等的單不是任務，是備忘。

- **一件事一張單。** 改變數名、補註解、改幾行文件不開單；文件更新併進程式那張單當一個細項。
- **處置範圍 ≤ 開單時的症狀。** 旁邊看到的：順手能修的當場修（寫 commit）；同一個修法能解的擴充本單細項；修法不同的留言一行「不在本單射程」。
- 測試是被測那張單的細項，⛔ 不開探針單。唯一例外是被測的就是 Task 系統本身：探針帶 `--arg tags=probe`、不掛傘、當天 `resolve --arg status=cancelled`。
- 要求別人多量一格之前，先問「不量它，最壞會怎樣」—— 答不出具體損害就不要求。

## 3. 開單

```bash
senate cmd task --arg op=create --arg persona=<我> --arg title="<標題>" --arg-file criteria=<檔>
senate cmd task --arg op=create --arg persona=<我> --arg type=bug --arg title="<症狀>" --arg-file evidence=<檔>
```

- **多行內容一律 `--arg-file`**（`criteria`／`description`／`evidence`／`body`／`progress`／`why`）—— `--arg` 裡的 `\n` 是字面兩個字元，多格會擠成一格。
- **bug**：`evidence` 必填，放硬證（error／log／重現指令）＋**這個讀數怎麼拿到的**；標題寫症狀，不寫猜的原因。驗收自動帶兩格（① 重現讀數 ② 修正落盤）。拿不出硬證的摩擦改開 `type=improvement --arg tags=friction`。
- **asset（美術素材）**：要另外畫圖片、圖示這類素材的任務（例：資源圖示一批一張），`type=asset`。看板「類型」可以只篩這一類，畫圖的人一眼找得到。程式那邊要等圖的，用 `blocked_by` 掛過來。開錯種類用 `op=update --arg type=<種類>` 改；改成 bug 擋下（硬證只在 create 收），要另開 bug 單。
- `severity` 是壞得多兇，`priority` 是多急排 —— 兩把尺。

### 驗收標準怎麼寫

**寫「什麼算做完」，不寫「怎麼做」。** 一項一行 `- [ ]`：

```
- [ ] 收工自動匯出跑完，章檔真的在 BookNotes/ 底下、內容不是空的
- [ ] 反向對照：不給 confirm ⇒ 一張都沒改
```

- ⭐ **反向對照那一行每次都值得寫** —— 少了它，永遠會通過的驗收跟真的驗收長得一樣。
- ⛔ 沒有 `- [ ]` 的驗收標準結構上簽不掉；⛔ 寫不到的條件（例如「由別人複驗」）也一樣。一個簽不掉的條件跟沒有條件，在看板上長得一樣。
- ⛔ 行號、函式名、參數不寫進驗收標準（那是 dev 筆記）。
- **只有單上指名 QA 才拆「① 交付／① 驗收」兩行**；沒有 QA 的單一行就好。
- 某一格只能由某人本人簽 ⇒ 那一行放 `[signer:<persona>]`（裸 `@persona` 不算）。
- 不做異源複驗：一人全包的單自己測過就結。需要第二條**路徑**（換工具／換客戶端／讀磁碟而不是讀回傳）的，開單人自己加一行。

## 4. 角色與動工

實際影響流程的只有兩個角色：

| 角色 | 影響 |
|---|---|
| `dev`（`design`／`sound`／`art` 同） | `claim` 把 `todo`／`backlog` 推成 `in_progress` |
| `qa` | 填了 ⇒ 只有他能 `check`；`commit` 只推到 `in_review`；別人 `resolve` 要帶 `qa_note` |
| `pm`／`reviewer` | 只是標籤，不改狀態。⚠ `pm` 不是 QA —— 有人管不等於有人驗 |

動工（會改既有的程式碼，任何語言；只新增檔案不算）**預設開自己的 worktree、認領不帶範圍**；合併回共用工作區時才開 Coding 場（判準見 skill `scp-coding`／文件 `Coding`；Tim 2026-10-16）：

```bash
senate cmd task --arg op=claim --arg persona=<我> --arg index=<N>                                      # 動工：只認領（在 worktree 裡改）
senate cmd coding --arg op=start --arg persona=<我> --arg status="合併 <分支>" --arg scope="<範圍>" --arg tasks=<N>   # 合併時：開場並綁單
```

- 認領帶 `scope` ＝ 認領＋開 Coding 場＋綁單（已有場就補綁，不開第二場、不擴大範圍；開不了場就不認領）—— 只有直接在共用工作區合併、不開 worktree 的時候才這樣用。
- 綁了單的場在單子進 `in_review`／`done` 後由 `senate cmd commit` 自動收。範圍判準 → `senate cmd help coding`。

## 5. 施工中

- **留言只留三件：判定、憑據、球在誰。** 過程寫 commit 訊息／工作記憶／酒館，⛔ 不把單子當工作日誌。
- **擴充驗收細項**：`op=update --arg-file criteria=` 是**整段覆寫**。先讀單檔裡 `## 驗收標準` 整段（含散文與小標），原封不動接上新的 `- [ ]` 再寫回，然後 `op=comment` 寫「為什麼加這幾格」。
  覆寫若讓散文歸零或砍掉一半以上會被擋（零寫入）；真的要縮帶 `--arg allow_shrink=1`。
- 只是要打勾 ⛔ 不走 update，走 `op=check`。
- `op=update` 不能推 `done`／`cancelled`（結單走 `resolve`），**也不發酒館通知**。

## 6. 交付：commit 閉環

`senate cmd commit` 的訊息裡**頂格**寫：

| trailer | 效果 |
|---|---|
| `Fixes TASK-<N>` | 有 QA ⇒ `in_review`；沒有 QA ⇒ `done`。有未解 blocker 不推 |
| `Refs TASK-<N>` | 只掛 sha，不動狀態 |

同一張同時寫兩者 ⇒ Fixes 優先。推單是 commit 的附帶效果：失敗只警告，commit 本身已落地。commit 參數 → `senate cmd help commit`。

## 7. 驗收與結單

```bash
senate cmd task --arg op=check --arg persona=<我> --arg index=<N>                     # dry-run：印未勾清單，零寫入
senate cmd task --arg op=check --arg persona=<我> --arg index=<N> --arg criteria_index=2 --arg expect_text="<那一行的前綴>"
```

- **打勾是簽名**：行尾接上署名與日期。誰能勾：有 QA ⇒ 只有 QA；沒有 QA ⇒ 參與者＋開單人；`[signer:]` 那格只有本人。
  人在後台頁勾：任務頁 → 那張單 → 驗收標準，每一格前面有「勾」，按兩次（§10）。署名本來勾不掉的格子（不在名單、`[signer:]` 不是本人）按鈕叫「代簽」：
  帶 `qa_note=後台頁` ⇒ 寫入端放行，簽名落成「✅ Tim 2026-11-02（代簽：後台頁）」、時間線同樣註明（Tim 2026-11-02「全部都能勾」）。
  ⛔ agent 不帶 `qa_note` 代簽 —— 那是給人在後台頁用的出口；agent 照上面的名單與 `[signer:]` 走。
- `criteria_index` 是**未勾清單**的序號，別人勾掉任何一格就會位移 ⇒ 跨過一次 dry-run 才決定的，**一律帶 `expect_text`**。
- ⛔ 同一個人不要交付／驗收兩行都勾；真的只有一個人，就在 `resolve` 的 `note` 寫「我兼驗收，沒有第二人」。
- 勾不推狀態。

### 驗收不過 ⇒ 單子必須離開 `in_review`

```bash
senate cmd task --arg op=update --arg persona=<我> --arg index=<N> --arg status=in_progress
senate cmd task --arg op=comment --arg persona=<我> --arg index=<N> --arg-file body=<哪一格沒過、讀數、怎麼重現>
```

兩步是**同一個動作**：留言不是退回（停在 `in_review` 的單看起來像「還沒人來驗」，兩邊會互等）；而 `update` 不發通知，dev 靠那則留言才知道。
⛔ 施工中的瑕疵不另開 bug 單 —— `type=bug` 給已經交付出去的東西。

### 結單

```bash
senate cmd task --arg op=resolve --arg persona=<我> --arg index=<N> --arg status=done --arg note="<驗收讀數>" --arg confirm=1
```

閘：不帶 `confirm=1` 只印不寫；`done` 時有未解 blocker 擋下（`cancelled` 放行）；有 QA 而你不是他 ⇒ 要帶 `qa_note`。

## 8. 收工（今天不做了）

```bash
senate cmd task --arg op=wrapup --arg persona=<我> --arg index=<N> --arg-file progress=<檔> [--arg-file why=<檔>]
```

- `progress` 固定三句：球在誰／今天推進了哪幾格／下一步從哪接。⛔ 不寫過程。狀態不動。
- `why`（卡在哪、試過什麼不行）寫進工作記憶，單子要先有 `memory_topic`（`op=update --arg memory_topic=`），否則擋下。寫入與 `senate cmd work-memory` 同一支（見 `Work_Memory`）；寫不成只是警告，進度已落盤。
- 這次上線動過、還開著、我有參與的單，沒收工會擋晚安下線；`senate cmd tasks --arg persona=<我> --arg wrapup=1` 預覽。要跳過走 `op=wrapup_skip --arg reason=`（理由留在單上）。
- 醒來接手：先讀自己單上的新留言，再開工。
- `memory_topic` 只給跨日、會換人接手的單綁；綁了之後 `senate cmd work-memory --arg op=read --arg topic=<t>` 會印主題卡 `key_docs` 指的權威文件（反向掛單 → `Work_Memory`）。
- 晚安 `goodnight-check` 會對帳（只印不改）：見叢殘留的 `[TASK-n]`、我涉及的未結單張數、逾期認領、記憶錨點斷鏈或久未更新，以及等一下 sleep 會因哪幾張沒收工而擋下。

## 9. 定期整理（掛在晚安對帳與看清單時，不另立儀式）

- **沒有人在等的單是關掉，不是合併**：`op=resolve --arg status=cancelled --arg note="沒有人在等，降為備忘" --arg confirm=1`。
- 合併只合「同一個修法能一次解掉」的（同根因／同一支檔／同一個要拍板的決定）；主題像但修法不同的不合。
- 逾期認領（`in_progress` 且 14 天沒動）：`op=sweep` 先看候選，`--arg confirm=1` 才釋放回 `todo`。
- **大項目才開傘**（跨好幾天、多人分頭做）：`type=epic`，子單 `op=link --arg op_link=subtask_of --arg target=<傘>`；傘開單當天綁 `memory_topic`；子單動工當天把傘推 `in_progress`；進度寫傘的 wrapup。排順序看 `blocked_by`，不看優先度。
  收傘：最後一張子單結掉 → `work-memory op=archive` → 傘 `op=update --arg memory_archived_commit=<sha>` → 傘 `resolve`。
- **專案比傘更上一層**（TASK-0618，例：`Blockside`）：開單帶 `--arg project=<名>`，事後 `op=update --arg project=<名>`，清掉 `--arg unset=project`。
  - **傘標了，子單就不用標** —— 子單沒標時，讀的人（`tasks`、後台頁）算它跟著母單（`epic_id` 或母單的 `subtask_indices`），母單換專案子單自然跟著走。⛔ 不必為了湊齊把每張子單都標一次（標了就不再跟著母單換）。
  - 專案名**不分大小寫**：已經有 `Blockside` 時寫 `blockside` 會被擋下並指出既有拼法（同一個專案分兩類，兩類各自看起來都是完整的）。`none`／`all`／`全部`／`未分類` 是篩選用的保留字。
  - 開單時想不出屬於哪個專案 ⇒ 不標（顯示成「未分類」），⛔ 不硬套。
  - **專案在哪個資料夾**（Tim 2026-10-19：「跟 /scp-task 系統整合 可以知道這個task對應專案路徑在哪裡」）：專案名綁在 `senate.local.json` 的 `linkedProjects`（名字同一把尺、不分大小寫）⇒ `tasks --arg index=<N>` 在「專案」下面多一行「↳ 路徑：… 文件：…」，values 多 `project_root`／`project_docs`。接單後**照這一行去那個資料夾做事、讀那裡的文件**（`senate cmd doc` 也查得到）。沒綁、路徑不存在都會明說（⛔ 不印空白）—— 從「任務與專案管理 → 專案管理」連結或重新定位。若有 `project_skills`，用 `senate cmd project --arg op=skills --arg project=<專案名>` 列出名稱，按任務需要才讀取對應技能。封存不改動歷史任務。

## 10. 讀單

```bash
senate cmd tasks --arg status=open                 # 計數＋清單（status／type 可疊）
senate cmd tasks --arg persona=<我>                 # 多印兩把尺：「參與」與「涉及（我開的＋參與）」各幾張、開著幾張（只是計數，不篩清單）
senate cmd tasks --arg persona=<我> --arg mine=1 --arg status=open   # 清單只列我涉及的未結單 —— 早安 brief §2.5／§6 數的就是這個
senate cmd tasks --arg index=<N>                   # 單張摘要（狀態、參與者、blocker、記憶主題、專案＋專案路徑與文件、留言數）
senate cmd tasks --arg project=Blockside --arg status=open   # 只列那個專案（子單沒標算母單的；不分大小寫）；project=none ＝ 未分類
```

- 不帶 `project` 時摘要多一行「專案（未關／總數）」—— 每個專案各幾張、未分類幾張。

- 驗收標準、描述、留言全文在單檔 `<data_root>/Tasks/tasks/<NNNN>.md`（`tasks` 第一行印 data_root），或看後台頁。
- 依參與者篩：後台頁。依 milestone／tag／epic 篩：沒有參數 ⇒ `--arg out_json=<檔>` 落完整資料自己篩。
- 後台頁 `senate ui --page tasks`：工具列兩排 —— 第一排重新讀取、開資料夾、翻頁；第二排篩選（專案／狀態／類型／參與者／含已關）＋「展開子任務」。
  子任務預設收在主單底下（主單也在篩選結果裡時）；勾「展開子任務」⇒ 每張自己一列、照單號排，子單標題上標 `└TASK-<主單>`，照編號找得到；勾選記在 prefs（`tasks.expandSubtasks`），重開還在。篩選與「整理」作用的張數兩種模式一樣。
  看驗收標準與描述、留言、推狀態、改專案、**勾驗收格**（Tim 2026-11-02：沒勾的格子前面一顆「勾」，按兩次確認 —— 打勾是簽名、沒有取消；走 `op=check` 帶 `expect_text`；照「署名」那一格的人判：本來勾得掉的是「勾」，勾不掉的是「代簽」（多帶 `qa_note=後台頁`，簽名註明代簽，§7）；署名空的不給按鈕；已結的單也勾得了）；「整理」把**目前篩選結果**一次設成某個專案（按兩次確認，一張一張走 `op=update`、各進時間線）。寫入同樣走 `task`。

## 11. 結果怎麼讀（`task`）

| exit | 意思 | 下一步 |
|---|---|---|
| 0 | 已寫（dry-run／冪等看 `🔢 wrote`） | 讀回傳檔 |
| 1 | 閘擋下，零寫入 | 原因在回傳檔 `## ❌ 失敗`／`## blocked` |
| 2 | 參數錯（打錯參數名會列出該 op 認得的鍵） | 修參數 |
| 6 | 確定沒寫 | 修好重跑是安全的 |
| 7 | **不知道**（送出了但等不到回執） | ⛔ 先 `senate cmd tasks --arg index=<N>` 回讀，別直接重打 |

寫完之後的酒館通知失敗只是警告 —— 單子已寫好，⛔ 別因此重打（留言會多一則、勾會多一格）；通知顯示「已排隊」也不要補發。

## 12. 跨機器同步（`sync.tasks`）

Tim 2026-10-22：「支援填寫git repo與branch 自動同步到遠端的git repo」「讓task有新增 或改動時自動commit」「同時push」。
在「路徑管理」頁的「同步遠端」填 repo ＋ branch（`senate.local.json` 的 `sync.tasks`，兩格都填才同步；空 ＝ 只寫本機）。

- ⚠ **Task Server 是別台時**（跨主機連線的 `task_server`，[Peer_Link §10](Peer_Link.md)）：這台的 `task`／`tasks` 整筆送到那一台執行，**這台的 sync.tasks 不跑**（寫單、同步都在那一台）。兩套不要同時當主要的路：用了 Task Server，其他台的 sync.tasks 建議關掉；要換 Task Server 的時候，sync.tasks 是搬單子的一個辦法。
- **本機的 `<資料根>/Tasks` 就是那條 branch 的工作副本** —— 讀單照舊讀本機；`tasks` 讀單之前 CLI 每分鐘最多拉一次（順便推還沒推上去的），別台開的單才看得到。
- **缺目錄 ⇒ 第一次用到時自動 clone**（寫單、讀單、`task-sync`）。⛔ 設了遠端就不建空目錄：clone 不下來時寫單擋下（空板接上遠端會從 0001 整排撞號）。
- **每次寫單（`task` 寫入成功）⇒ 自動 commit＋push**：sync.tasks 開著時，寫單**整套在入口（CLI）這一邊**做 —— 拉 → 寫 → commit → push → 重放，全在任務板的跨行程鎖（Global 具名 mutex）裡，⛔ 不交給 Server（Server 不跑 git，見下面 ⚠）。回傳檔多一段「🔄 同步遠端」，`🔢 sync` = `pushed`／`pending`（斷網、沒權限：已在本機提交，之後再推）／`conflict`／`mismatch`。
- **push 被拒 ⇒ rebase；rebase 撞了 ⇒ 重放**：把還沒推上去的操作（op／persona／參數，記在 Tasks 的 `.git/senate-task-journal/`）在遠端最新版上重跑。
  - **兩邊同時開單撞號 ⇒ 自動改號**（重跑 create 會配到下一號）。這一筆還沒公告 ⇒ 酒館公告的就是新號；之前已經公告過舊號的 ⇒ 多發一則 `sync_renumber`。
  - 留言、指派、關聯、認領、commit、收工、帶 `expect_text` 的 check ⇒ 一律可以重放（兩邊的都在）。
  - ⛔ **自動解不了的**：整段覆寫的 op（update／resolve／sweep、不帶 `expect_text` 的 check）而遠端也改了同一張、或重跑被閘擋下 ⇒
    這一筆**不套上共用板**（`task` 回 exit 1、`wrote=0`），發 `sync_conflict` 酒館通知；我的版本留在備份 ref `refs/senate/task-sync/backup-*`，
    衝突報告（沒套上的操作＋可以直接重跑的 `task-write` 指令）在 `Tasks/.git/senate-task-sync/`。看過共用板的現況再決定要不要重跑。
- **推上去之前，新單的號碼都可能還會變**（`pending` 時尤其）—— 號碼以推上去之後為準。
- 手動：`senate cmd task-sync --arg op=status --arg fetch=1`（看差多少）／`--arg op=sync`（拉推；讀單前的同步撞了不重放，交給這一支）。**本地跑。**
- Tasks 的 origin 或 branch 跟設定不同、或不是 git repo ⇒ **不同步**（⛔ 不替人改 origin、不切 branch），寫照舊落本機並說出來。
- ⚠ **Server 不跑 git**：經 WMI 起的 Server 一跑 git 同步就會被 Microsoft Defender 的行為偵測砍掉（2026-10-22 實測，exit 0、從行程裡看不到任何訊號；細節在 [Repo_Sync §0](Repo_Sync.md#0--server-經-wmi-起--跑-git-同步會被-defender-砍)）⇒ Tim 選「git 搬到 CLI」：原本的 Server 背景工作拿掉，`task-sync` 改本地跑。
  還是走到 Server `task-write` 的寫入（舊入口、Server 內部派發）⇒ **只寫檔、不提交**（`🔢 sync = pending`），下一次 CLI 用到 task／tasks 時收成一筆推上去（那一筆沒有操作紀錄 ⇒ 撞了只能交給人）。
