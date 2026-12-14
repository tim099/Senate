---
trigger: { on_intent: ["新增船長", "生成船長", "船長立繪", "船長指定色", "船長換色", "船長換裝", "船長更衣室", "船長配件", "船長帽飾", "船長眼鏡", "船長耳飾", "新增固定船長", "船長手帳", "hcaptain", "scp-blocksail-captain"] }
name: scp-blocksail-captain
description: |
  Blocksail 船長手帳，新增船長、製作五色全身立繪、調整換色和眨眼、製作或定位帽飾、眼鏡與耳飾、擴充配件欄位或新增固定招募人選時使用。操作正本在 Blocksail docs/HCAPTAIN_WARDROBE.md。內容由 `senate cmd skill --arg op=show --arg name=scp-blocksail-captain` 印出。
  觸發詞：新增船長 / 生成船長 / 船長立繪 / 船長指定色 / 船長換色 / 船長換裝 / 船長更衣室 / 船長配件 / 船長帽飾 / 船長眼鏡 / 船長耳飾 / 新增固定船長 / 船長手帳 / hcaptain / scp-blocksail-captain
---

# scp-blocksail-captain

這份 skill 只有入口。**動手之前先跑下面這一行，照它印出來的內容做：**

```bash
senate cmd skill --arg op=show --arg name=scp-blocksail-captain
```

- ⛔ 指令失敗（exit ≠ 0）就停下來回報，**不要憑印象或舊記憶照做** —— 內容只住在那一支指令後面。
- 內容是查詢當下才從文件組出來的；同一個 skill 在哪個專案裡跑這一行，讀到的都是同一份。
