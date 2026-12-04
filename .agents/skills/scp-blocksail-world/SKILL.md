---
trigger: { on_intent: ["世界資訊", "世界地圖設定", "畫範圍", "氣候區", "土壤", "分區", "行政區", "物種", "物種分布", "適地", "資源分布區", "海盜活動區", "等深線", "海底等深線", "改線", "水深", "挖深", "挖航道", "深水港", "浚深", "手動調整地形", "dredge", "blocksail world", "scp-blocksail-world"] }
name: scp-blocksail-world
description: |
  Blocksail 世界資訊設定（資源分布區、氣候區、土壤、分區、海盜活動區、物種與適地、海床水深）：要改這些世界資料時用。內容由 `senate cmd skill --arg op=show --arg name=scp-blocksail-world` 印出（Blocksail docs/WORLD_TOOLS —— ⚠ 那份是舊版 2D 地球儀的做法，先讀它開頭的指路）；城的範圍、港口水深走 scp-blocksail-town。
  觸發詞：世界資訊 / 世界地圖設定 / 畫範圍 / 氣候區 / 土壤 / 分區 / 行政區 / 物種 / 物種分布 / 適地 / 資源分布區 / 海盜活動區 / 等深線 / 海底等深線 / 改線 / 水深 / 挖深 / 挖航道 / 深水港 / 浚深 / 手動調整地形 / dredge / blocksail world / scp-blocksail-world
---

# scp-blocksail-world

這份 skill 只有入口。**動手之前先跑下面這一行，照它印出來的內容做：**

```bash
senate cmd skill --arg op=show --arg name=scp-blocksail-world
```

- ⛔ 指令失敗（exit ≠ 0）就停下來回報，**不要憑印象或舊記憶照做** —— 內容只住在那一支指令後面。
- 內容是查詢當下才從文件組出來的；同一個 skill 在哪個專案裡跑這一行，讀到的都是同一份。
