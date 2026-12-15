# 專案與技能管理

拿到任務時，先用 `senate cmd tasks --arg index=<單號數字>` 看有效專案。子單沿用母單的規則不變。只想找專案時用 `senate cmd project`。不要把所有 Skill 和文件一起載入。

```sh
senate cmd project --arg op=skills --arg project=Blocksail
senate cmd skill --arg op=show --arg name=scp-blocksail-ui
senate cmd doc --arg op=show --arg name=blocksail/UI_STYLE
```

先看名稱和摘要，只查需要的技能。找不到來源或文件請回報原因。只要本機有連結，不必先安裝入口就能查詢。

## 連結與設定

在「任務與專案管理 → 專案管理」填絕對路徑，可以掃描下一層或直接連結。沒有設定檔時先初始化。新專案預設開發中、無本機入口。可填既有任務專案名作為本機別名。重新定位採用上方路徑並核對 ID。

專案提交 `.senate/project.json`，例如

```json
{
  "schemaVersion": 1,
  "id": "blocksail",
  "name": "Blocksail",
  "description": "航海冒險遊戲"
}
```

id 是穩定的文件前綴，限小寫英文開頭，後接英文小寫、數字或連字號。需要中文名稱可先用英文初始化，再修改 name。可選的 docs、skills 預設分別為 docs、.senate/skills，使用專案內相對路徑。本機的 senate.local.json 只記錄連結、狀態與任務名稱，沿用 linkedProjects。舊版連結仍可查文件。

## 安裝與解除安裝

在「Skill 安裝管理 → 專案技能」選平台後預覽。完整安裝會將該專案的入口換成所有專業技能，精簡模式只留一個 scp-<id> 入口。也能個別安裝或解除安裝。新入口的可見時間取決於 Agent 重新掃描的時機。共用技能仍由原本的頁面管理。

切換為參考用或封存會移除該專案管理的入口，從預設文件搜尋排除。參考用保留於一般專案頁，封存後按「顯示封存」才列出。兩者均可用完整文件名查詢。恢復為開發中後自行選擇要安裝的入口。解除連結保留專案檔與任務紀錄。手動修改或同名衝突會擋下操作，請先備份及比對差異。

以下寫入指令預設只預覽，確認後加 `--arg confirm=1`。

```sh
senate cmd project --arg op=link --arg path=D:/Unity/Blocksail
senate cmd project --arg op=install --arg project=Blocksail --arg mode=compact --arg agent=codex
senate cmd project --arg op=state --arg project=Blocksail --arg state=reference
senate cmd project --arg op=unlink --arg project=Blocksail
```

## 新增技能

在 .senate/skills/scp-<id>-<用途>/SKILL.md 使用現有 docs 格式。資料夾名與 name 相同，文件從該專案的 docs 查詢，可附章節。只會產生文字入口。請只安裝信任的專案。

```yaml
---
name: scp-ocean-ui
description: |
  介面風格與驗收
  觸發詞：Ocean UI / scp-ocean-ui
docs:
  - UI_STYLE
---
```

用 `senate cmd project --arg op=check --arg project=Ocean` 檢查後再安裝。修改文件後會即時讀取，改動入口描述後需要再同步。
