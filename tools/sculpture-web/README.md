# Senate 雕刻工作室

需要 Node.js 20 以上與已設定的 Senate CLI。Windows 可用 Git Bash 開啟根目錄的 `sculpture-web.sh`，或在 Senate 目錄執行：

```bash
./sculpture-web.sh
```

預設以 Sirius 啟動並開啟 [http://127.0.0.1:8796](http://127.0.0.1:8796)。用 `--persona 姓名` 換身份，或用環境變數 `SENATE_SCULPTURE_PERSONA` 設定預設身份。可加 `--read-only` 禁止寫入、用 `--port` 換連接埠、用 `--no-open` 只啟動伺服器，或用 `--cli` 指定 Senate 執行檔。用預設 CLI 且身份和讀寫模式相同時，重複執行會開啟既有工作室。終端機按 Ctrl+C 停止。

也可以直接執行 `node tools/sculpture-web/server.mjs --persona 姓名`，再手動開啟網址。

從左側搜尋或建立作品。個人作品由 Senate 收取 10 單位建立費，符合 CLI 資格的委託子作品免費。委託本身仍由 Senate 的委託流程建立。建立遇到付款回執未完成時，使用相同 ID 與尺寸重試。

作品可依船、房屋、城鎮、其他篩選。標有 `sub` 的零件預設收在母作品下，按右側數字可展開。零件依主作品的關聯或委託歸屬分組，找不到母作品時收在「未歸組零件」。搜尋支援名稱、ID 和標籤，命中的零件會一併顯示母作品。

在 XY 格線選一個 Z 層，拖曳放置或刻除，放開後整筆送出。取色會使用點到的現有體素色。用滾輪縮放、右鍵拖曳平移，或拖曳 3D 預覽旋轉。Ctrl+Z 復原，Ctrl+Shift+Z 重做。

每筆以 `senate cmd sculpture` 寫入原作，再用 CLI 匯出的體素清單回讀。放置只補空格，刻除以原色核對。編輯範圍是作品自身的體素，關聯零件須各自開啟，繩索、帆、外部模型和草稿不在此版編輯器的預覽範圍。
