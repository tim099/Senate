# Senate 雕刻工作室

需要 Node.js 20 以上與已設定的 Senate CLI。在 Senate 目錄執行：

```powershell
node tools/sculpture-web/server.mjs --persona <你的已設定 persona>
```

開啟 [http://127.0.0.1:8796](http://127.0.0.1:8796)。可加 `--read-only` 禁止寫入、用 `--port` 換連接埠，或用 `--cli` 指定 Senate 執行檔的絕對路徑。終端機按 Ctrl+C 停止。此工具以啟動時指定的 persona 執行，適合個人電腦的本機操作。

從左側搜尋或建立作品。個人作品由 Senate 收取 10 單位建立費，符合 CLI 資格的委託子作品免費。委託本身仍由 Senate 的委託流程建立。建立遇到付款回執未完成時，使用相同 ID 與尺寸重試。

在 XY 格線選一個 Z 層，拖曳放置或刻除，放開後整筆送出。取色會使用點到的現有體素色。用滾輪縮放、右鍵拖曳平移，或拖曳 3D 預覽旋轉。Ctrl+Z 復原，Ctrl+Shift+Z 重做。

每筆以 `senate cmd sculpture` 寫入原作，再用 CLI 匯出的體素清單回讀。放置只補空格，刻除以原色核對。編輯範圍是作品自身的體素，關聯零件須各自開啟，繩索、帆、外部模型和草稿不在此版編輯器的預覽範圍。
