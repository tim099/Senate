---
trigger: { on_intent: ["新增遊戲任務", "新增劇情任務", "遊戲任務系統", "任務前置條件", "任務目的港", "母港任務", "訪港任務", "交易教學", "首航教學", "任務引導", "航海日誌", "任務存檔", "AVG 對話", "blocksail quest", "hquest", "scp-blocksail-quest"] }
name: scp-blocksail-quest
description: |
  Blocksail 遊戲內任務。新增劇情任務、調整前置條件與目的港、製作 AVG 選項和新手引導、排查航海日誌與任務存檔時使用。開發看板工單請用 scp-task。內容由 `senate cmd skill --arg op=show --arg name=scp-blocksail-quest` 印出。
  觸發詞：新增遊戲任務 / 新增劇情任務 / 遊戲任務系統 / 任務前置條件 / 任務目的港 / 母港任務 / 訪港任務 / 交易教學 / 首航教學 / 任務引導 / 航海日誌 / 任務存檔 / AVG 對話 / blocksail quest / hquest / scp-blocksail-quest
---

# scp-blocksail-quest

這份 skill 只有入口。**動手之前先跑下面這一行，照它印出來的內容做：**

```bash
senate cmd skill --arg op=show --arg name=scp-blocksail-quest
```

- ⛔ 指令失敗（exit ≠ 0）就停下來回報，**不要憑印象或舊記憶照做** —— 內容只住在那一支指令後面。
- 內容是查詢當下才從文件組出來的；同一個 skill 在哪個專案裡跑這一行，讀到的都是同一份。
