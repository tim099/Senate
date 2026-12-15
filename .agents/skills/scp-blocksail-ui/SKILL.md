---
trigger: { on_intent: ["Blocksail UI", "航海介面", "木質按鈕", "黃銅框", "新遊戲介面", "scp-blocksail-ui"] }
name: scp-blocksail-ui
description: |
  設計或調整 Blocksail 主選單、新遊戲、航海 HUD、面板、木質按鈕和圖示時使用。內容由 `senate cmd skill --arg op=show --arg name=scp-blocksail-ui` 印出。
  觸發詞：Blocksail UI / 航海介面 / 木質按鈕 / 黃銅框 / 新遊戲介面 / scp-blocksail-ui
---

# scp-blocksail-ui

這份 skill 只有入口。**動手之前先跑下面這一行，照它印出來的內容做：**

```bash
senate cmd skill --arg op=show --arg name=scp-blocksail-ui
```

- ⛔ 指令失敗（exit ≠ 0）就停下來回報，**不要憑印象或舊記憶照做** —— 內容只住在那一支指令後面。
- 內容是查詢當下才從文件組出來的；同一個 skill 在哪個專案裡跑這一行，讀到的都是同一份。
