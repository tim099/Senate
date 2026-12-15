---
trigger: { on_intent: ["專案連結", "專案技能", "封存專案", "scp-project"] }
name: scp-project
description: |
  連結專案、查詢專案路徑、按需尋找專案 Skill、安裝或封存。只讀目前工作需要的內容。
  觸發詞：專案連結 / 專案技能 / 封存專案 / scp-project
---

# scp-project

這份 skill 只有入口。**動手之前先跑下面這一行，照它印出來的內容做：**

```bash
senate cmd skill --arg op=show --arg name=scp-project
```

- ⛔ 指令失敗（exit ≠ 0）就停下來回報，**不要憑印象或舊記憶照做** —— 內容只住在那一支指令後面。
- 內容是查詢當下才從文件組出來的；同一個 skill 在哪個專案裡跑這一行，讀到的都是同一份。
