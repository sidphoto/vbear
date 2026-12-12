# VBear 2.0（Studio Floor）進度

由 VBear 2.0 負責人維護。董事長 2026-12-09 核准規劃書 Phase 0～4。

## 角色
- 負責人：VBear 2.0 負責人（拆單、派工、驗收、回報 CEO 馬斯克）
- 唯一寫入者：VBear 2.0 寫入者
- 審查：審查員（Gemini 4 Hydrogen high）；備援：備援審查員。最多退回兩輪，第二輪沒過交回 CEO 馬斯克。

## 規矩
- 只在本機；不 push、不 force-push、不發版。
- Editkin 只走外部 MCP，不嵌原始碼（GPL）。
- 不用 OpenMausBot enterprise/、商標、吉祥物。
- 第三方套件依 docs/DEPENDENCIES.md 白名單；新增要先提議。

## Phase 0：骨架與安全封存（完成，commit 74e3c1b）
- 2026-12-09 22:15 任務單 P0 開立，派寫入者。
- 已知：本機 .NET SDK 10.0.301（Homebrew），Editkin.app 在 /Applications。
- v1 封存點：6845827（v0.26.1-agy-1.5.9）→ 分支 v1-legacy、tag v1.0-legacy-final（本機）。
- v2 分支採孤兒分支 v2-csharp-studio，worktree ~/projects/vbear-v2。

- 2026-12-09 審查員第 2 輪 PASS（第 1 輪退回：loopback 綁定、AllowedHosts、STATE 不實，已修）；本機 commit，未 push。內容：VBear.sln 骨架、v1-legacy、v1.0-legacy-final、worktree。細節見 docs/INVENTORY-P0.md、docs/DEPENDENCIES.md、docs/evidence/p0-window.png。
- 已知事項：`dotnet run` 視窗模式用固定埠 5248（launchSettings）；P1-a 之前被佔用會直接失敗，現已自動改用空埠。
- 注意：前端測試用 Node 內建 `node --test`（`npm test`，不加套件），另用 `npm run build`（tsc 型別檢查 + vite build）。

## 董事長決定（2026-12-09 22:57）
1. 舊版封存點維持 6845827（v1-legacy、v1.0-legacy-final）。
2. v2 換成主線的方式，到 Phase 4 再決定。
3. IT 每晚備份帶上 v2-csharp-studio，推到私人備份庫；由 CEO 馬斯克交給 IT 工程師處理，VBear 專案的 bot 不自行 push。
4. Phase 1 先生 8 張小黑熊（B01–B08），畫風定了再生其餘 8 張；生圖用董事長瀏覽器，由 CEO 馬斯克安排（Google Flow 登入目前過期）。
5. 白名單以外的套件（如 Tailwind、MCP SDK）到時逐一提案，附授權、最近更新、維護者、安裝時會執行什麼，交 CEO 馬斯克轉董事長。
6. Editkin（含 GPL 的 FFmpeg）只透過外部 MCP 呼叫，不放程式碼進 VBear。

## Phase 1：進行中（P1-a 已過審；程式線與美術線並行）
- 2026-12-09 任務單 P1-a：寫入董事長決定；修 5248 埠被佔用時的啟動行為。
- 已修：埠被佔用時自動改用 127.0.0.1 空埠並印繁中說明；其他綁定失敗印繁中訊息、結束碼 3（loopback 拒絕仍為 2）。見 docs/ARCHITECTURE.md「Exit codes and port fallback」、docs/evidence/p1a-port-fallback.png。
- 2026-12-09 審查員第 1 輪 PASS（ea30f74、cb35341）；本機 commit，未 push。非阻擋建議（HostStartup 註解位置、HeartbeatService 的 OperationCanceledException 過濾）併入 P1-b。

### P1-b 實作結果（2026-12-12，審查員第 1 輪 PASS）
- Core：`StudioObject`／`StudioLayout`／驗證／預設佈局、`BearDefinition`（B01–B08）、`BearStateMachine` 轉移表與 `BearRoster`；Data：`StudioLayoutStore`（`$VBEAR2_HOME/studio-layout.json`，原子寫入、壞檔改名保留）、`StudioAssetCatalog`（keyed 優先、佔位圖備援）；Host：REST、SignalR `LayoutChanged`／`BearStateChanged`、Development 限定的 dev 狀態端點。
- 契約見 docs/ARCHITECTURE.md「Studio data and REST」與「SignalR events」；前端型別在 `src/VBear.Studio.Web/src/contracts.ts`。
- 佔位圖與 `assets/studio/manifest.json` 已入庫；真圖去背後放進 `assets/studio/builtin/keyed/<id>.png` 即自動替換。
- P1-a 兩項小修已併入。整窗截圖：docs/evidence/p1b-bears.png。
- 已知取捨：熊的初始狀態在「用戶端連線時」逐隻推送（開機當下沒有用戶端可收）；佈局移動不檢查物件重疊（只檢查網格邊界）。

### P1-e 實作結果（2026-12-12，審查員第 1 輪 PASS）
- `tools/VBear.AssetTool`（BCL 自寫 PNG 讀寫）全圖逐像素 RGB 距離去背：<=60 透明、邊緣帶 alpha 漸變＋去藍溢色、底色可設或取四角估計。用法與演算法見 docs/ASSET-PIPELINE.md。
- raw/ 實跑（唯讀，sha256 前後相同，見 docs/evidence/p1e-raw-sha256.txt）：B01、B03–B08 七張＋B02-c2（auto 底色）全部乾淨，沒有藍邊、V 字完整；候選 17 張只有 B06-c1 的 V 字尖端被挖掉 6 px。
- 總覽圖：docs/evidence/p1e-overview-checker.png、p1e-overview-magenta.png、p1e-candidates-magenta.png；摘要 docs/evidence/p1e-report.json。
- B02 結論：可去背（綠底 #0CFA04 用 `@auto`，V 字與毛邊完整），不需為去背重生；是否為統一底色重生由美術線決定。

### P1-c 實作結果（2026-12-12，審查員第 1 輪 PASS）
- 前端：`StudioProvider` 單一 /hubs/studio 連線（useStudio／useHeartbeat 併入）；`OfficeCanvas` 24×14 網格隨視窗等比縮放；編輯模式拖曳 → PUT，失敗退回原位並顯示繁中錯誤，`LayoutChanged` 同步其他視窗；小黑熊由 `BearStateChanged` 驅動（工作中＝坐下＋微彈跳、閒置＝站立、等待審核＝「! 完成」、交接＝「交給X」、接收方 3 秒「收到！」）。純 CSS，沒有新套件。
- 合併審查項：(a) dev endpoint 只收狀態名稱，數字字串（"0"、"1"）回 400，已加測試；(b) REST 快照晚到不覆蓋較新的推播狀態，有測試；(c) KeyRunner 輸出夾檢查改 OrdinalIgnoreCase，已加測試。
- 測試：`npm test`（Node 內建）、`dotnet test`、`npm run build`，結果見交件回報。
- 整窗截圖（docs/evidence/）：p1c-normal.png、p1c-states.png（工作中／等待審核／交接中／前往休息點）、p1c-ack.png（收到！）、p1c-edit.png、p1c-restart-after.png（重開 App 後咖啡機仍在拖曳後位置、第 5 版）。拖曳前後：p1c-drag-before.png、p1c-drag-after.png。
- 誠實註記：Photino 視窗收不到背景合成的拖曳座標（工具限制，未使用前景模式搶游標），所以拖曳是在瀏覽器以派發 PointerEvent 驗證（p1c-drag-*.png、p1c-browser-drag-*.png 為頁面截圖，非整窗）；重開 App 的位置保留則是在真實視窗驗證。
- 已知：P1-c 時伺服器不檢查物件重疊；P1-d 已決定並實作最小限制（見下）。

### P1-d 實作結果（2026-12-12，審查員第 1 輪 PASS）
- 自訂物件：`POST /api/studio/custom-objects`（PNG／WebP，檔頭與副檔名都要對，≤10 MB、1–4096 px、SVG 一律拒絕，Origin 必須是本機），存到 `$VBEAR2_HOME/assets/custom/`，登錄成 StudioObject（行為不是 none 就是互動錨點）；重開 App 仍在（真視窗驗證）。編輯模式有上傳表單。
- Waypoint 由物件自動產生（工位前、錨點前、走廊），Dijkstra 最短路徑；`BearBehaviorEngine`：閒置超過 30 秒（`TimeProvider`，可測）挑最久沒去過的空錨點→`walkingToAnchor`（含 path）→`atAnchor`→走回座位→`idle`；前端依 path 與時間在 CSS 上走動；視窗看不到時前端回報 `ReportVisibility(false)`，後端把輪詢從 1 秒降到 10 秒。
- 頂部 HUD：今日花費、模型配額、KPI 三格；目前沒有任何資料來源，三格都顯示「未知／尚無資料來源」，不編數字。
- **重疊決定（P1-c 審查建議 b）**：工位與互動錨點不能互相重疊（移動與新增都會被拒絕，前端紅色虛框＋退回原位）；裝飾與 HUD 元件可自由重疊；已存的舊佈局仍可載入。理由：小熊站位點在工位／錨點正前方，兩個阻擋物重疊會讓站位點含糊或被蓋住；裝飾沒有站位點，限制它只會讓排版更難。已寫入 docs/ARCHITECTURE.md。
- 審查建議 (a)：編輯模式 `.object-tag` 移到物件左上角，不再壓住佔位圖底部的字（p1d-edit-browser.png）。
- 整窗截圖（docs/evidence/，Photino 視窗，暫存 VBEAR2_HOME）：p1d-normal.png（HUD 三格未知、自製咖啡機在場）、p1d-walk-1-start.png／p1d-walk-2-midway.png／p1d-walk-3-arrived.png（圖文熊走去「自製咖啡機」三個畫格，重開 App 後拍）。範例圖 p1d-sample-coffee-machine.png（Python 自繪的 256×256 PNG）。編輯模式（含上傳表單、物件標籤）p1d-edit-browser.png 是**瀏覽器整頁**截圖，不是 Photino 視窗：背景自動化被另一條工作占用，沒辦法點視窗內的「編輯佈局」。
- 誠實註記：(1) 檔案選擇器無法在 Photino 自動化，上傳用 curl（REST）驗證，瀏覽器表單只驗了拒收 SVG 的訊息；(2) REST 的 bears 快照沒有 path，中途連線的視窗會先把小熊畫在座位，下個事件才修正；(3) 閒置站位與坐下公式差 0.5 格；(4) 小熊圖不翻面（衣服號碼是圖的一部分，翻了會變鏡像字），只做上下晃動；(5) 自訂物件圖沒有文字標籤（內建圖的標籤是圖內的字），名稱只在編輯模式標籤顯示。

### P1-f 實作結果（2026-12-12，審查員第 1 輪 PASS）
- B01～B08 真圖入庫：`assets/studio/builtin/raw/B01–B08.png`（B02 由 `raw/candidates/B02-c2.png` **複製**，候選檔留在原處且不入版控）→ `keyed/B01–B08.png`（全部 1024×1024、各 ≤1 MB，沒有縮圖）。來源、sha256、底色、審查紀錄見 `assets/studio/builtin/SOURCES.md`；美術續作 B09～B16 的規格在 `docs/ART-B09-B16.md`。
- 去背工具新增 `install` 子命令（`dotnet run --project tools/VBear.AssetTool -c Release -- install`）：只寫 `keyed/` 與 `report.json`，絕不寫 `raw/`（`keyed` 與 `raw` 相同、巢狀或經由連結指向 raw 一律拒絕）；B01、B03–B08 底色 `#0047BB`，B02 `@auto`；`--low 60`，≥66 一律拒絕（B06 最小不透明距離 65.7，所以上限訂 65）；`--review` 產生深色 #1E1E2E／淺色 #F5F5F5 總覽與邊緣放大圖。另加去色溢（despill）：只對邊緣帶與半透明像素動手，避免殘留藍／綠邊。
- 驗收圖（docs/evidence/）：p1f-overview-dark.png、p1f-overview-light.png（八張在兩種底色）、p1f-edges-dark.png、p1f-edges-light.png（邊緣 ×4 放大），p1f-report.json（最小距離、封閉區域數、損失的光暈像素=0）。封閉區域：B01 1、B03 1、B07 2，其餘 0。（上列特寫截圖只存在本機，不入庫：熊圖本身）
- 整窗截圖（Photino 視窗，暫存 VBEAR2_HOME）：p1f-normal.png（一般模式）、p1f-states-working-review-handoff.png（工作中、等待審核、交接中）、p1f-states-walking-atanchor.png（前往休息點、休息中）、p1f-sitting-closeup.png（坐姿對位放大，由整窗截圖裁切）。前端 CSS 未改：坐姿小熊落在工位椅子位置、站姿小熊腳底在格線基準，目測對位正常。（上列特寫截圖只存在本機，不入庫：熊圖本身）
- P1-d 審查四項建議已併入，各有測試：(a) `WaypointGraph.ByDistanceThenId` 先把距離固定 6 位小數再比，距離相同才比 Id（具遞移性）；(b) `CustomAssetStore.Resolve` 先檢查 `assets/custom` 與其上層 `assets` 不是連結／reparse point；(c) 上傳端點明確設定 `MaxRequestBodySize`，分塊（chunked）超過 10 MB 一律 413；(d) `BearStateMachine` 保存目前 anchorId／path，`Snapshot()` 與 REST 的 bears 快照都帶出，中途連線的視窗可直接畫在路線上（P1-d 註記 (2) 已解決）。
- 誠實註記：(1) B02 去背後邊緣仍有約 1 px 的淺灰邊與少數綠色小點，放大才看得到，沒有藍／綠光暈；(2) (c) 的測試在改程式前就通過（原本行為已是 413），測試用來固定行為、防止退步，並非先紅後綠；(3) 小熊在整窗截圖裡比桌子小（站姿約桌高一半多），這是圖本身比例，沒有縮放調整；(4) 編輯模式沒有重拍整窗圖（P1-f 沒改編輯模式）；(5) 走路中途畫格沒有重拍（P1-d 的 p1d-walk-*.png 是佔位圖版本）。

### P2-a 實作結果（2026-12-12，審查員第 1 輪 PASS；本機 commit `d56f392`，未 push）
- `VBear.Mcp`：`EditkinLocator`（唯讀：列 bundle、`plutil` 讀版本、讀 agent 合約 JSON）、`IMcpClient`＋`StdioMcpClient`（BCL only，initialize／tools/list／tools/call，逾時，乾淨環境，整個程序樹 kill，結束時回收子程序）、`EditkinPreflight`（Ready／Outdated／NotInstalled／Unknown）＋`EditkinStatusCache`（60 秒）。細節與實機盤點見 `docs/EDITKIN-INTEGRATION.md`。
- `GET /api/integrations/editkin[?refresh=1]`：非 loopback 的 `Origin` 回 403；前端剪輯工位上方有燈號，Unknown 顯示「未知」。
- 測試：假 MCP 伺服器（`tests/VBear.Mcp.FakeServer`）契約測試涵蓋正常／缺工具／逾時／子程序崩潰；`dotnet test` 335 全過（Core 77、Mcp 39、AssetTool 58、Data 52、Host 109），`npm test` 42 全過，`npm run build` 成功。
- 實機唯讀探測（headless Host、暫存 VBEAR2_HOME、真實 /Applications/Editkin.app）：`status: unknown`、`version: 0.30.0`，原因＝Editkin 尚未產生 `agent-runtime-v3` 啟動資料。Editkin 的支援資料夾探測前後檔案清單與 mtime 一致。
- 截圖：`docs/evidence/p2a-lamp-unknown.png`（整窗，剪輯工位上方「剪輯軟體 未知」）。
- SDK 提案：`docs/proposals/MCP-SDK.md`（未核准、未安裝）。
- 併入 P1-f 審查兩項建議：(a) ARCHITECTURE.md 的 bears snapshot 補 `anchorId`、`path`；(b) `keyed/report.json` 每個檔案記錄實際使用的 `low`／`high`（B02 為 high=300），PNG 雜湊不變，有測試。
- 未驗證：經官方 launcher 的 `tools/list`（本機無啟動資料）；state root 預設路徑為推論；沒有做過任何 `tools/call`。探索性直接執行 bundled `node mcp.mjs`（HOME／TMPDIR 指到暫存）回報 16 個工具、含全部 11 個必要工具，但那不是官方路徑，產品沒有採用，是否當備援待負責人決定。
- 決定（2026-12-12，負責人）：**不採用**直接執行 Editkin 自帶 node 的 `mcp.mjs` 當備援；官方啟動資料不在時維持 `unknown`（fail-closed）。

### P2-b 實作結果（2026-12-12 審查員第 1 輪 PASS，request dc32ae33，無必修；本機 commit，未 push）
- 目標：丟影片給剪輯熊 → 熊轉 Working → 完成轉 WaitingReview 並跳「! 完成」→ 點熊開工作台看預覽。整條先用假執行器跑通，不碰真 AI、不花錢。
- 後端：`VBear.Core/Jobs`（`Job`、`Artifact`、`JobRules` 狀態轉移 Queued→Running→WaitingReview→Delivered，Running 可轉 Failed，WaitingReview 可重跑；Delivered／Failed 為終點）；`VBear.Data/Jobs`（`JobStore` 純 JSON 檔放 `$VBEAR2_HOME/jobs/<id>/`、原子寫入；`VideoSniffer` 檢查 magic bytes）；`VBear.Agents`（`IAgentRunner`、`FakeEditorRunner` 只把輸入複製成 `preview.<ext>`、`Orchestrator` 以 `Channel<T>` 排隊，一次一個工作，重啟時 Queued 重排、Running 標失敗）；`VBear.Host`（`/api/jobs*`、`OrchestratorService`、`BearWorkSink` 帶動熊的 Working／WaitingReview、SignalR `JobChanged`）。
- 前端：把影片拖到剪輯工位或剪輯熊 → 串流上傳；工位上有工作狀態標籤；點熊或工位打開工作台（`<video>` 播已登記成品、Esc 關閉、「選擇影片」檔案按鈕、「在 Editkin 精修」在 P2-a 探測非 Ready 時停用並顯示原因、「交付下一位」只呼叫骨架 API）。
- 儲存：依派工單用 JSON 檔，**沒有**引入 SQLite（需另寫提案）；沒有寫 SQLite 提案。
- 併入 P2-a 審查四點：ARCHITECTURE.md 舊句、EDITKIN-INTEGRATION.md ping／-32601 說明、`StdioMcpClient` 共用靜態空物件、`EditkinLocator` 以真實路徑（symlink）做契約路徑前綴檢查（含測試）。
- 測試：`dotnet test VBear.sln` 465 全過（Core 123、Mcp 43、AssetTool 58、Data 90、Host 151）；`npm test` 56 全過（含新增 14 個 jobs 測試）、`npm run build` 成功。
- 整窗截圖（Photino 視窗，暫存 VBEAR2_HOME，自製 4 秒 `testsrc2` .mp4，ffmpeg 只在本機產生樣本、不納入版控）：`docs/evidence/p2b-1-working.png`、`p2b-2-waiting-review.png`、`p2b-3-workbench-playing.png`。
- 誠實註記：(1) 三張整窗圖的上傳是用 `curl` 把檔案 POST 到同一個 `/api/jobs`，沒有在 Photino 視窗裡真的拖檔（背景自動化無法從 Finder 拖進 WKWebView）；拖放手勢用瀏覽器合成的 `drop` 事件驗過（接受 mp4、`.txt` 被擋、落點高亮與提示），不是真人拖檔。(2) 播放用 `<video>` 在 WKWebView 實播到第 2.875 秒。(3) 沒有真的 Editkin 連線：Editkin 為 Ready 時按鈕只回報「還沒接上」。(4) 「交付下一位」回 501，Phase 3 才接走動交接與核准鎖。(5) 熊轉 WaitingReview 後沒有「關閉」動作，會停到下一支影片或 Phase 3。(6) 全域一次只跑一個工作。(7) 假執行器的「預覽」就是輸入檔的複本。(8) 路徑穿越測試沒有另做 mutation 檢查。

### 2026-12-12 首次 push 前的歷史去個資（董事長以卡片核准，只推 `v2-csharp-studio` 一次）
- 原因：docs/INVENTORY-P0.md 第 13～15 行含本機絕對路徑（家目錄下的帳號名），推上公開倉庫前改成 `~/` 開頭：`~/.local/bin/node`、`~/.local/bin/npm`、`~/.hermes/node/bin/pnpm`。其他內容一律不變。
- 做法：從根 commit 起用 `git filter-branch --index-filter` 只改這個檔案的這三行；改寫前後 tree 比對（`git diff backup/pre-scrub-20261212 HEAD --stat`）只有這個檔案、3 行。
- 備份：本機分支 `backup/pre-scrub-20261212`（指向改寫前的 HEAD `4a21fe6`），不推、不刪。filter-branch 另留下本機 `refs/original/refs/heads/v2-csharp-studio`，同樣不推。
- 新舊 commit 對照（舊 → 新）：

| 舊 hash | 新 hash | 訊息 |
| --- | --- | --- |
| `74e3c1b` | `ab6c50b` | feat: VBear 2.0 Phase 0 skeleton (Photino.NET + SignalR + React 19), l |
| `ea30f74` | `63cc71c` | docs(state): record chairman decisions of 2026-12-09 |
| `cb35341` | `8d935ba` | fix(host): fall back to a free loopback port when 5248 is busy |
| `1e084ca` | `31ee7dc` | docs(state): mark P1-a reviewed, add 2026-12-12 plan |
| `c3c2693` | `045863f` | feat(studio): core contracts, layout store, bears state machine, REST  |
| `9bc8c03` | `af66043` | feat(tools): chroma-key asset tool with whole-image RGB distance keyin |
| `8ef5315` | `643cea9` | feat(studio): office canvas, drag-to-place layout editing, bear state  |
| `4a21fe6` | `023aec3` | feat(studio): waypoint graph, idle bear behaviour, custom image upload |

### 2026-12-12 董事長指示：架構先做、趕工；程式與美術分兩條線並行
- 程式線不等小黑熊圖：角色先用佔位圖（B01–B08 同檔名、透明底 PNG），真圖去背後直接替換。
- 美術線（CEO 馬斯克安排、YT 專案負責人在 Flow 生圖）：B01、B03、B06、B07、B08 第一輪通過；B05 換較佳候選；B04 重生中；底色藍幕 #0047BB，畫風照 B02-c2；B02（綠底）要不要重生等去背試驗結果。素材在 assets/studio/builtin/raw/，尚未 commit，程式線不動 assets/ 既有檔案。
- 任務單順序（唯一寫入者依序做，一張過審才開下一張）：

| 單號 | 內容 | 狀態 |
| --- | --- | --- |
| P1-b | 核心契約：角色/狀態機/辦公室物件模型、studio-layout.json 儲存、REST + SignalR 事件、佔位圖與 manifest；P1-a 小修 | 2026-12-12 審查員第 1 輪 PASS |
| P1-e | 去背工具（build 腳本，RGB 距離 ≤60 邊緣填色、整張圖處理）＋試驗報告 | 2026-12-12 審查員第 1 輪 PASS；B02 綠底可去背，不需為去背重生 |
| P1-c | 前端 2D 辦公室：24×14 網格、物件與小黑熊渲染、拖曳擺放並保存、即時狀態 | 2026-12-12 審查員第 1 輪 PASS |
| P1-d | 自訂物件上傳（PNG/WebP，含互動錨點）、Waypoint 尋路與待機行為、頂部 HUD | 2026-12-12 審查員第 1 輪 PASS |
| P1-f | B01～B08 真圖替換佔位圖（去背、入庫、整窗截圖）；併入 P1-d 審查的四項非必修建議 | 2026-12-12 審查員第 1 輪 PASS |
| P2-a | VBear.Mcp：Editkin 探測（路徑/版本/tools/list）與 MCP 用戶端介面、降級 | 2026-12-12 審查員第 1 輪 PASS |
| P2-b | 拖檔投餵管線：Job/Artifact 模型、Orchestrator 骨架、剪輯工作台外框 | 2026-12-12 審查員第 1 輪 PASS |

### Phase 1–2 任務單全數完成（2026-12-12）
P1-a～P1-f、P2-a、P2-b 都已過審查員並本機 commit（P1 系列與 P2-a 已含在已 push 的／本機的歷史中，P2-b 為本機 commit，未 push）。下張單要帶的 5 點（P2-b 審查的非必修建議，這次只記錄、沒有改程式）：
1. `JobEndpoints` 上限小於 1 MB 時，錯誤訊息的 MB 數會被整數除法截成 0 MB。
2. 補一個 416（無效 Range）的測試。
3. `jobs.ts` 遇到 `updatedAt` 同一毫秒的兩個狀態時，加狀態權重排序，避免狀態倒退。
4. `JobStore` 讀到壞掉的 `job.json` 時，記警告或把檔案標成 `.corrupt`。
5. `EditkinLocator` 直接回傳 `realLauncher`（真實路徑），消除檢查與使用之間的 TOCTOU 空窗。

## Phase 3：完成（2026-12-12，驗收：自媒體流程端對端跑完，且在發布前停在人類核准關卡）

### P3-a 實作結果（2026-12-12 審查員第 1 輪 PASS，request 13c1e18d，無必修；本機 commit，未 push）
- 目標：剪輯熊→圖文熊→發布熊→客服熊→歸檔變成有規則、有存檔、fail-closed 的流水線；`POST /api/jobs/{id}/deliver` 從 501 變成真的交接。全部是假執行器、成本 0，沒有任何網路、發文或付費 AI。
- 後端：`VBear.Core/Handoff`（`HandoffGraph` 五條允許邊、`BearRole`、`ApprovalGate`）、`VBear.Data/Guard/SpendGuard`（`$VBEAR2_HOME/ledger/spend-<日>.json`）、`VBear.Agents`（`Orchestrator` 重寫、`ApprovalService`、`FakePassThroughRunner`、`IAgentRunner.EstimateCostNtd`）。`Job` 增 `OwnerBearId`／`Stage`／`History`／`Inherited`／`Approval`，狀態增 `AwaitingApproval`、`Blocked`；舊 `job.json` 讀得進來（有測試）。
- REST：`POST /api/jobs/{id}/deliver`（202／400／403／404／409）、`POST /api/jobs/{id}/approve`（200／400／403／404／409）、`GET /api/guard/spend`。SignalR：`HandoffRequested`、`GuardBlocked`，沿用 `JobChanged`。事件表已與 C# record、`contracts.ts` 對齊。
- 前端：工位標籤依各熊持有的工作顯示（發布熊「等你核准」、核准後「已核准（模擬，未實際發布）」、歸檔「已歸檔」）；工作台「交付下一位」依交接圖列出可交的熊；`approveJob`／`loadSpend` 已寫進 `api.ts` 並有測試，核准按鈕與花費 HUD 留給 P3-c／P3-d。
- P2-b 審查 5 點：(1) 上限 <1 MB 顯示 KB／bytes；(2) 416 無效 Range 測試；(3) `jobs.ts` 同 `updatedAt` 依狀態權重；(4) 壞 `job.json` 警告並改名 `.corrupt-<utc>`；(5) `EditkinLocator` 直接回 `realLauncher`。各有測試。
- 整窗截圖（Photino，暫存 VBEAR2_HOME，用 curl 上傳與呼叫 deliver／approve）：`docs/evidence/p3a-1-editor-waiting-review.png`、`p3a-2-publish-awaiting-approval.png`、`p3a-3-publish-approved-simulated.png`。
- 已知限制／誠實註記：(1) 抵達只是固定延遲（`Studio:Jobs:HandoffDelayMs`），沒有走位動畫，P3-b 才做；延遲在假 `TimeProvider` 下沒有單元測試（沒有可推進計時器的假時鐘，又不能加套件），由整合測試用真時鐘驗證。(2) `Blocked` 目前是終點，被擋下的工作不能重跑。(3) 核准按鈕沒有 UI，截圖是用 curl 呼叫 approve；PublishWorkbench 在 P3-c。(4) HUD「今日花費」仍是「未知」，P3-d 才接帳本。(5) 熊的氣泡在發布熊等核准時仍是通用的「！完成」（熊狀態沿用 WaitingReview），文字以工位標籤為準。(6) 沒有真的 Editkin 連線。(7) 全域一次只跑一個工作。

### P3-b 實作結果（2026-12-12；審查員第 1 輪 PASS，已本機 commit，已派 P3-c；基底 06e0418）
- 後端：新 `HandoffChoreographer`（`VBear.Core/Handoff`）。送件熊 `WalkingHandoff`（`anchorId`＝接棒熊工位物件 id，`path`＝`WaypointGraph` 最短路徑 `desk-送件`→`desk-接棒`），走完後 `HandoffAcknowledged`（`toBearId`、2000 ms；歸檔不送），送件熊 `WalkingToAnchor` 走回自己工位（路徑反向），再回 `Idle`，手上還有等人看的工作就回 `WaitingReview`。轉移表新增 `Idle→WalkingHandoff`、`WalkingHandoff→WalkingToAnchor`、`WalkingToAnchor→WaitingReview`。
- 衝突：接棒熊或送件熊正在 Working、交接走路、或還在走回程時，交接排隊（先到先做，不中斷，最久等 60 秒）；待機中（前往休息點／休息中）的熊被叫去接棒會被拉回 Idle（`TryTransitionIf`，若期間被別的狀態改走就不覆蓋）。
- 前端：沿 `path` 走（`walk.ts`）、手上帶 📁、工位標籤「交給 xx 熊中」、接棒熊「收到！」＋跳一下、回程氣泡「回座位」。中途連線的視窗用快照（`path`／`anchorId`／`stateSince`）畫在正確位置。「交付下一位」沿用 P3-a（依 HandoffGraph 列出、按下後關閉工作台）。
- P3-a 審查四點建議：(a) `ManualTimeProvider`（tests/VBear.Core.Tests，只用 BCL，Host.Tests 以連結檔共用）；延遲、抵達、2 秒「收到！」、回程都不真的等待；(b) `ApprovalService` 重算雜湊也涵蓋 `Inherited` 且有 `Sha256` 的成品；(c) `RegisterArtifacts` 拒絕與 `Inherited` 同名的產出（另外執行器改動上一棒檔案，工作失敗）；(d) 壞帳本測試改用 `SpendGuard.LedgerPath`，不再用 `DateTime.Now`。
- 整窗截圖（Photino，暫存 VBEAR2_HOME，curl 上傳並 deliver）：`docs/evidence/p3b-1-departure.png`、`p3b-2-mid-corridor.png`、`p3b-3-arrival-received.png`。
- 已知限制／誠實註記：(1) 走回程用真實時間，`HandoffDelayMs` 只改「去程」等待；(2) 一次只處理一份工作，所以排隊是佇列順序而非多隻熊並行；(3) 重開 App 後熊都是 Idle，但工作可能仍是 WaitingReview，已用 `Idle→WalkingHandoff` 處理；(4) 「收到！」從視窗收到事件起算 2 秒，中途才連線的視窗看不到；(5) 底部狀態列對回程仍寫「前往休息點」（狀態文字只依狀態）；(6) 回座位氣泡與接棒熊名牌在抵達瞬間會部分重疊；(7) 截圖的上傳與 deliver 用 curl，不是在視窗內點「交付下一位」（按鈕流程由 npm 測試與 P3-a 的整合測試涵蓋，Photino 背景點擊仍不穩）；(8) 核准、HUD 花費是 P3-c／P3-d。

### P3-c 實作結果（2026-12-12；審查員第 1 輪 PASS，已本機 commit `2b43147`；基底 dc8858b）
- 後端：`FakeDesignRunner`（封面佔位 PNG、3 張輪播卡、文案）、`FakePublishRunner`（排程草稿，停在核准鎖）、`FakeSupportRunner`（關鍵字規則與私訊腳本，完成後由人手歸檔）取代 `FakePassThroughRunner`（該檔保留、不再註冊，仍有幾個測試用它）。全部離線、成本 0、輸出標 `simulated: true`，不呼叫 AI、社群平台或 ffmpeg（刻意一律不用 ffmpeg，封面是程式產生的佔位圖，圖說寫明「不是影片的畫面」）。
- 新 `PUT /api/jobs/{id}/artifacts/{name}`（`ArtifactEditService`）：只能改 `design-copy.json`（圖文熊 `waitingReview` 時）與 `publish-draft.json`（發布熊 `awaitingApproval` 時）；403 外來 Origin、413 超過 64 KB、400 格式或內容不合、404、409 狀態不對。存檔後重新登記大小與 sha256，所以 `contentHash` 會跟著文字變，核准一定涵蓋剛存的內容。
- 前端 `src/workbenches/`：`DesignWorkbench`（封面、輪播卡、可改文案與標籤）、`PublishWorkbench`（四平台勾選、排程時間、紅色「核准發布（模擬）」、明寫「不會真的發出去」）、`SupportWorkbench`（規則與腳本預覽）；剪輯工作台搬進同資料夾（`git mv`，歷史保留）。熊的點擊改成 `onOpenWorkbench(bearId)`，依熊 id 開對應工作台；拖檔上傳仍只限剪輯熊。有未儲存修改時核准與交付按鈕停用。
- P3-b 審查三點建議併入：(1) 底部狀態列：走向工位時寫「回座位」，走向咖啡機等仍寫「前往休息點」（`stateLabelFor`，有測試）；(2) 走路中與跳「收到！」的熊提高圖層、走路氣泡上移，不再壓到接棒熊名牌（整窗圖已看過）；(3) `WaitUntilFreeAsync` 超過 `MaxBusyWait`（60 秒）改為丟 `HandoffBusyException`，工作 `Failed` 並帶繁中原因，單元測試用 `ManualTimeProvider` 推進 60 秒。
- 測試：`dotnet test` Core 165、Data 109、Mcp 43、AssetTool 58、Host 206，全過（共 581），`dotnet build` 0 警告 0 錯誤；`npm test` 80 通過（本單新增 12）；`npm run build` 成功。每個 runner 有產出與檔名防穿越測試；PUT 有 403／413／400／404／409／200 測試。
- 整窗截圖（Photino，暫存 VBEAR2_HOME，`/tmp/vbear2-p3c-run`，自製 4 秒 `testsrc2` mp4）：`docs/evidence/p3c-1-design-workbench.png`、`p3c-2-publish-workbench-lock.png`、`p3c-3-publish-approved-simulated.png`、`p3c-4-support-workbench.png`，都已打開看過。
- 視窗內真的點過：開圖文工作台、改文案並按「儲存文案」（檔案內容確認已變）、「交付下一位」交給發布熊、開發布工作台、**按紅色「核准發布（模擬）」**（`publish-plan.json` 寫入 `已核准（模擬，未實際發布）`、`simulated: true`）、交給客服熊、按「歸檔」（歷史 4 筆都是 human，狀態 delivered／archived，帳本花費 0）。只有「上傳 mp4」和第一次「剪輯熊→圖文熊」交付是用 curl，沒有在視窗內做（Finder 檔案無法拖進 WKWebView）。
- 已知限制／誠實註記：(1) 全部是假輸出，沒有真的 AI、沒有真的發布；(2) 發布熊等核准時氣泡仍是通用的「！完成」，以工位標籤「等你核准」為準；(3) 最右邊工位的標籤文字在畫布邊緣會被切掉（已歸檔／已核准那串較長的字），P3-d 順手處理或接受；(4) 核准後只能再交給客服熊，不能收回；(5) 時間欄用 `datetime-local`，以電腦時區轉成 UTC；(6) HUD「今日花費」仍「未知」，P3-d 接帳本；(7) 全域一次只跑一個工作；(8) `FakePassThroughRunner.cs` 未使用但沒刪，等負責人與董事長同意再刪；(9) 沒有真的 Editkin 連線。

### P3-d 實作結果（2026-12-12；只 stage、未 commit，待審查員；基底 2b43147）
- 端對端測試 `tests/VBear.Host.Tests/EndToEndTests.cs`（WebApplicationFactory＋真的 SignalR client）：`The_media_pipeline_runs_end_to_end_and_stops_at_the_human_approval_before_anything_is_published`（上傳 mp4→剪輯→圖文（含改文案）→發布停在 AwaitingApproval，此時沒有 `publish-plan.json`、交給客服 409、錯雜湊 409→核准後才寫計畫檔→客服→歸檔；事件順序全程斷言，帳本 4 筆都是 0 元）、`With_the_cap_at_zero_a_run_that_costs_money_is_blocked_announced_and_the_HUD_says_so`（上限 0、預估 NT$5 的測試 runner→Blocked＋`GuardBlocked spend`，runner 一次都沒跑）、`A_damaged_ledger_makes_the_HUD_say_unknown_instead_of_zero_and_costly_runs_stay_blocked`、`With_a_cap_set_the_HUD_shows_the_cap_and_the_running_total`。
- HUD「今日花費」接 SpendGuard 帳本：新 `SpendHudSource`（來源「本機帳本」，說明列「上限 NT$x」或「上限未設定」，被擋的工作加「・N 項被擋」；帳本壞掉顯示「未知」不是 0）。`HudMetric` 增 `note`；前端工作狀態一變就重讀 HUD，另外每 30 秒。模型配額、KPI 沒來源，照舊「未知」。
- P3-c 審查四點建議：(a) 交付鈕可帶 `disabledReason`，圖文工作台有未存的文案時寫「先儲存文案再交付」；(b) `ArtifactEditService` 寫檔前用 `store.ResolveArtifact` 確認檔案可信（被換成連結、不見、大小或雜湊不符回 409）；(c) 工位標籤靠近畫布左右邊緣時貼邊（`deskLabelEdge`），不再被切；(d) 發布熊在核准鎖前的氣泡改「等你核准」。
- 測試：`dotnet build` 0 錯誤；`dotnet test` Core 165、Data 109、Mcp 43、AssetTool 58、Host 211，共 586 全過；`npm test` 82 通過；`npm run build` 成功。
- 實機 Photino（暫存 VBEAR2_HOME，自製 mp4）整窗截圖 `docs/evidence/p3d-1` 到 `p3d-11`：剪輯熊等看、圖文工作台、有未存文案時擋交付、發布熊等核准（辦公室）、核准鎖畫面、核准後（模擬）、最右工位標籤、客服工作台、歸檔、HUD 設了上限、HUD 帳本壞掉顯示未知。每一棒的按鈕都在視窗內點過。
- 已知限制／誠實註記：(1) 實機的 mp4 是用 curl 帶 Origin 上傳（檔案無法拖進 WKWebView），上傳之後每一步都是在視窗內點的；(2) 假執行器預估都是 0，所以真視窗看不到 Blocked，花費停損以 xunit 端對端驗證；(3) 封面是產生的佔位圖；(4) 沒有連 Editkin（剪輯軟體狀態顯示未知）；(5) 全 app 一次只處理一份工作；(6) `Blocked` 目前是終點（P4-a 已解）。

### Phase 3 完成總結
- 驗收達成：自媒體流程（剪輯→圖文→發布→客服→歸檔）端對端跑完，發布前一定停在人類核准關卡，核准後只寫模擬計畫檔，沒有任何真實對外動作。
- P3-a `06e0418`、P3-b `dc8858b`、P3-c `2b43147` 已本機 commit；P3-d 待審後 commit；全部未 push（origin 仍在 9fae559）。

### P3-d 審查與收尾（2026-12-12）
- 審查員第 1 輪 PASS，Phase 3 全部完成：P3-a `06e0418`、P3-b `dc8858b`、P3-c `2b43147`、P3-d 本筆 commit。`FakePassThroughRunner.cs` 刪除與否已由負責人交回 CEO 馬斯克請董事長決定，同意前不動。

### 待決／可清理（刪任何東西都要先列清單，經負責人交 CEO 轉董事長同意）
- `src/VBear.Agents/FakePassThroughRunner.cs`：P3-c 起不再接進正式流程，保留當測試替身（相關測試照舊，不改名、不刪）。是否刪除，P3-d 收尾時由負責人一併提出，同意前不動。（負責人 2026-12-12 13:42 決定）

## Phase 4：進行中（P4-a 已本機 commit `3158edf`；P4-b 已本機 commit `654b50c`；P4-c 已本機 commit `8a817af`；P4-d 已本機 commit `954733a`；P4-e 已本機 commit `a51154a`；P4-f 已實作、只 stage、待審查員）

### P4-a 實作結果（2026-12-12；審查員第 2 輪 PASS，本機 commit；基底 fcf3b2b）
- 多工作並行：`Orchestrator` 每隻熊一條處理線（Channel＋worker），不同熊同時做不同工作、同熊排隊、同一份工作仍依 HandoffGraph 一步一步走；並行上限 `Studio:Jobs:MaxParallel`（預設 4，夾在 1–64）。`HandoffChoreographer` 改成以 jobId 記路程並加出發閘門，兩份交接同時進行互不覆蓋。
- 花費停損在並行下仍正確：`SpendGuard.Check` 在鎖內讀帳本、判斷、寫入一筆才回傳，這筆就是預留，不退還；有競爭測試（64 個檢查、16 條執行緒，總和不超過上限）。
- `Blocked` 不再是終點：新增最終狀態 `Cancelled`；`POST /api/jobs/{id}/retry`（重跑，重新過花費停損與核准鎖，上限調高或成本降下才會過，否則再被擋並多一筆紀錄）、`POST /api/jobs/{id}/cancel`（解除，保留檔案與歷史）；非 Blocked 回 409、外來 Origin 403；`Job.Log` 記 blocked／retried／cancelled；前端四個工作台共用 `StoppedJob.tsx` 顯示原因、紀錄與兩顆按鈕。重開 App：Queued 重新排隊、Running 轉 Failed、Blocked／Cancelled 維持原樣（有測試）。
- 測試（第 1 輪審查修正後）：xunit AssetTool 58、Core 173、Data 110、Host 230、Mcp 43（共 614）；`dotnet test VBear.sln` 整個方案連跑 3 次＋`--blame-hang-timeout 60s` 1 次，全過、無掛死；`npm test` 87；`npm run build` 成功；`dotnet build` 0 警告 0 錯誤。
- 整窗截圖（Photino，自己看過）：`docs/evidence/p4a-1-two-bears-working.png`（兩隻熊同時工作中）、`p4a-2-blocked-retry-cancel.png`（Blocked 工作與重跑／解除按鈕）、`p4a-3-retry-blocked-again-log.png`（按重跑後再次被擋，紀錄多一筆）、`p4a-4-cancelled-after-restart.png`（按解除後重開 App，仍是已解除，紀錄完整）。
- 第 1 輪審查（REVISE，3 必修）已修：(1) `RunAsync` 改為先做完 `RecoverAsync` 再啟動各熊處理線，啟動期間交入的工作不再被誤判成閃退而 Failed，且已在線上排隊的工作不會被重複入列（`Enqueue` 回 false）、復原也不會殺掉自己正在跑的工作；(2) 開工前（在花費預留之前）先等熊結束交接走動（新增 `IOrchestratorSink.WaitUntilBearCanWorkAsync`＋`HandoffChoreographer.WaitUntilCanWorkAsync`），等超過 60 秒才失敗且不扣款；(3) `StartReturn` 改成在進背景前同步武裝走回程計時器，修掉 `HandoffChoreographerTests` 會讓整個方案測試掛死的競爭。另補：`JobStore.Read` 補 `Log = job.Log ?? []`、ARCHITECTURE 兩處過時句。
- 已知限制／誠實註記：(1) 花費預留不退還：開跑前就記帳，之後失敗或中止仍算進去；(2) 重跑不重播走位動畫；(3) 送件熊自己還在 Working 時不走位，工作直接到達；(4) 假執行器預估都是 0，真視窗的 Blocked 是用示範／測試用設定 `Studio:Jobs:FakeEstimateNtd:<bearId>` 做出來的（沒有真的花錢）；(5) 真視窗中要讓重跑通過，必須重啟並調高 `Studio:Guard:DailySpendCap`（上限是設定檔，沒有 UI），本次只拍到「再次被擋」；(6) 只有 Blocked 能重跑／解除，Running 不能取消，也沒有批次操作；(7) 兩熊同時工作的截圖是先交一份給圖文熊、再上傳另一份給剪輯熊（目前只有剪輯熊收上傳），上傳用 curl 不是 Finder 拖檔；(8) 工作台切換時「已重跑」這則提示會因元件重新掛載而消失（紀錄仍在）；(9) 阻擋原因在段落與紀錄各出現一次。

### P4-b 實作結果（2026-12-12；審查員 PASS 後本機 commit `654b50c672966e026b49fe3ee441aca55cdfc981`；基底 3158edf）
- 核准後、交給客服熊之前可以收回：`POST /api/jobs/{id}/revoke`（body `{confirm:true}`）。`ApprovalService.RevokeAsync` 整段在 `JobStore.Update` 裡（持鎖）檢查狀態、把 `publish-plan.json` 改名成 `publish-plan.revoked-<UTC 時間>.json`（保留、不刪，已登記進檔案清單，名稱重複時加 `-n`）、工作回到 `AwaitingApproval`、清掉 `approval`，`Job.Log` 多一筆 `revoked`（寫明被收回的內容摘要前 12 碼與作廢檔名）；核准時也補記 `approved`。改名後若 `Update` 失敗會把檔案搬回再重丟。
- 重新核准一定是新的內容摘要：作廢紀錄留在檔案清單裡，`ApprovalGate.ContentHash` 把它算進去，所以收回後即使文案沒改，舊摘要也會 409；改文案後用新摘要核准才會過。
- 已交給客服熊或已歸檔、或根本沒核准過的工作收回一律 409；外來 Origin 403；沒帶 `confirm:true` 400；找不到 404；計畫檔被動過或不見 409（fail closed）。收回與交付同時送，因為都在 `Update` 鎖內判斷狀態，只會有一方成功（`RevokeApprovalTests` 的競爭測試）。
- 前端：發布工作台核准後出現「收回核准」→ 行內確認（「確定收回」／「先不要」），收回後狀態標籤是「已收回，尚未重新核准」（橘色）、顯示收回提示與「作廢的核准紀錄」清單（每個作廢檔旁有「已作廢」）；核准按鈕恢復可按、交付按鈕鎖住。沒有新的 SignalR 事件型別，沿用 `JobChanged`。
- 測試：`dotnet build --no-incremental` 0 警告 0 錯誤；xunit AssetTool 58、Core 183、Data 110、Host 239、Mcp 43（共 633，P4-a 為 614）；`dotnet test VBear.sln` 整個方案連跑 3 次全過、無掛死；`npm test` 93；`npm run build` 成功。
- 整窗截圖（Photino，自己看過）：`docs/evidence/p4b-1-approved-revoke-button.png`（已核准、出現收回核准）、`p4b-1b-revoke-confirm.png`（行內確認）、`p4b-2-revoked-back-at-lock.png`（已收回，回到核准關卡，顯示作廢紀錄）、`p4b-3-reapproved-new-hash.png`（改文案、存草稿後重新核准）。
- 已知限制：(1) 只有「已核准、還在發布熊手上」能收回；(2) 作廢紀錄會留在檔案清單，之後交給客服熊時會跟著被繼承成檔案；(3) 因為作廢紀錄在清單裡，收回後內容摘要必然改變；(4) 競爭測試在 REST 層，不是真的雙視窗；(5) 截圖時上傳、交付用 curl，核准／收回／存草稿是在視窗內點的；(6) 工作台內容較長時 Photino 視窗內要捲動才看得到最底下的訊息列；(7) 收回後 `GET /api/jobs/{id}` 的 `contentHash` 只在 AwaitingApproval 有值。

### P4-c 實作結果（2026-12-12；審查員 PASS 後本機 commit `8a817af18ae9c25ae95f10b19b64e08b395b585b`；基底 654b50c）
- 封面改用影片真實影格：`VBear.Agents/Cover/`＝`FfmpegLocator`（只「偵測」：設定的路徑 `Studio:Cover:FfmpegPath` 優先，設了卻不存在就明講、不偷換；否則依序找 PATH、/opt/homebrew/bin、/usr/local/bin、/usr/bin；不安裝、不下載、不內嵌任何 FFmpeg 原始碼）、`ICoverFrameSource`（`FfmpegCoverFrameSource`／`NoCoverFrameSource`）。`FakeDesignRunner` 取到影格就用，否則寫佔位圖，並多寫一個 `design-cover.json`（第 4 個檔案）記錄 `frameSource`（`ffmpeg`／`placeholder`）、`ffmpegVersion`（`ffmpeg -version` 第一行）、`atSeconds`、失敗原因。
- 外部程式的限制（`FfmpegCoverFrameSource`）：`ProcessStartInfo.ArgumentList`（不經 shell）、`-nostdin`、`-protocol_whitelist file`（只讀本機檔）、`-fs <上限>`、逾時（預設 20 秒，到了砍整個行程樹）、stdout／stderr 只讀有上限的量；輸入必須是工作資料夾裡的真檔（不是連結、不是相對路徑）；輸出只寫進該工作自己的 output 資料夾，先寫 `design-cover.partial.png`，檢查大小（預設上限 8 MB）與 PNG 檔頭後才改名成 `design-cover.png`，任何失敗都清掉暫存檔；`ffmpeg -version` 第一行不像 ffmpeg 就不用。先取第 1 秒，影片太短取不到再取第 0 秒；縮到最寬 720。
- 設定：`Studio:Cover:Enabled`（預設 true）、`FfmpegPath`、`TimeoutMs`（1–120 秒）、`MaxOutputBytes`（64 KB–64 MB）。測試夾具預設把它關掉（`Enabled=false`），所以測試結果不依賴這台機器有沒有 ffmpeg。
- 誠實說明：真影格的說明不再說「不是影片的畫面」，改成「影片第 N 秒的真實畫面，用本機 ffmpeg 取出」並顯示 ffmpeg 版本；佔位圖仍寫「模擬封面：佔位圖，不是影片的畫面」並顯示原因；沒有 `design-cover.json` 的舊工作（或讀不到）顯示「來源未知」，不猜。前端 `parseCoverInfo`／`coverCaption`。
- 也併進 P4-b 審查的建議：`ApprovalService.RevokeAsync` 的計畫檔摘要沒有登記（`Sha256` 為 null）時一律 409（fail closed），有測試（已確認改回舊寫法測試會紅）。
- 測試：`dotnet build --no-incremental` 0 警告 0 錯誤；xunit AssetTool 58、Core 183、Data 110、Host 257、Mcp 43（共 651，P4-b 為 633）；`dotnet test VBear.sln` 整個方案連跑 3 次全過、無掛死；`npm test` 95（P4-b 為 93）；`npm run build` 成功。新增 `CoverFrameTests`（16）：用暫存資料夾裡自己產生的 sh 假 ffmpeg 腳本測有→真影格、沒有→佔位圖、失敗→佔位圖加原因、逾時→佔位圖加原因、超過大小上限→拒絕、輸出不是 PNG、`-version` 不像 ffmpeg、連結輸入／壞輸出名、惡意檔名不經 shell、短片退回第 0 秒、設定經 Host 到達圖文熊。另有靜態檢查：Agents 專案裡只有 `Cover/FfmpegCoverFrameSource.cs` 會啟動外部程式。
- 實機：這台有 ffmpeg（`/opt/homebrew/bin/ffmpeg`，`ffmpeg version 8.1.2`），Photino 視窗裡真的取到影格（640×360 的 testsrc2 影片，第 1 秒）。整窗截圖（自己看過）：`docs/evidence/p4c-1-real-frame-ffmpeg.png`（真影格＋「影片畫面（ffmpeg）」標籤＋版本）、`p4c-2-placeholder-with-reason.png`（把 `FfmpegPath` 設成不存在的路徑，退回佔位圖並顯示原因）。
- 已知限制：(1) 只「偵測」本機 ffmpeg，沒有的話永遠是佔位圖，不會安裝；(2) 只取一張，固定第 1 秒（太短取第 0 秒），不挑「好看」的畫格；(3) 每份圖文工作各啟動一次 ffmpeg（先 `-version` 再取影格）；(4) 影格縮到最寬 720，不裁切（封面框改成 `object-fit: contain`，直式影片上下左右會有黑邊，佔位圖在方框裡也變成置中縮放）；(5) 佔位圖的原因文字會含設定的路徑（本機資訊，只在本機顯示）；(6) `design-cover.json` 會跟著交接成為發布熊繼承的檔案；(7) 沒做 Windows 的 ffmpeg 偵測（只找類 Unix 路徑；Windows 靠 PATH 或設定路徑，沒實測）；(8) 逾時殺行程樹用 `Kill(entireProcessTree)`，沒有另測孫行程；(9) 截圖的上傳與交付用 curl。

### P4-d 實作結果（2026-12-12；審查員第 1 輪 PASS 後本機 commit `954733a6e1ac7d713477fb7a1d27cca8a9c9894b`；基底 8a817af）
- 真實執行器的介面與登記（預設完全不啟用）：`Studio:Runners:Mode` = `fake`（預設；空值或看不懂的值也是 fake，並在狀態列出問題）／`dryrun`／`real`。`VBear.Agents/Real/`：`IRealRunner`、`RealModeRunner`（閘門：執行器沒準備好、沒設費用預估、預估 ≤ 0 → 全部列為拒絕原因）、`DryRunRunner`（只寫 `dry-run-plan.json`，`externalCalls: 0`，費用 0，不碰任何外部工具）。`IAgentRunner.RefuseReason`（預設 null）在費用預估之前被問；有拒絕原因（或丟例外）→ 工作 `Blocked` 並寫原因、不保留花費額度、不啟動任何東西；其後的花費停損預留與核准鎖維持 P4-a 原樣。
- 費用預估：real 模式用 `Studio:Runners:EstimateNtd:<bearId>`（文字，讀不懂＝沒設，並在狀態回報）；缺或 0 一律拒絕，不得用假值。
- Editkin：`EditkinEditorRunner` 只透過既有 `IEditkinLocator`／`IEditkinPreflight`（→ `IMcpClient`），不內嵌原始碼。**找不到 Editkin 時的行為（已明確選定）：拒絕執行並寫原因，不退回假執行器**。找到了也還是拒絕（真實剪輯流程還沒做）；其 `RunAsync` 若被呼叫，只做唯讀握手（initialize＋tools/list），絕不 tools/call，然後丟「尚未實作」。設計熊／發布熊／客服熊沒有真實執行器，一律維持假執行器，狀態如實顯示。
- UI：頂欄 `RunnerBadge`＋`GET /api/runners`（唯讀、外站 Origin 403）：預設「真實執行器：停用」；dry-run 顯示「真實執行器：dry-run（只產生計畫，不呼叫外部）」；讀不到顯示「真實執行器：未知」，不當作停用。剪輯工作台遇到只有計畫檔的 dry-run 工作，說明「沒有真的剪，所以沒有預覽」並附計畫檔連結。
- 文件：ARCHITECTURE 新增 P4-d 一節，並寫明「下游只能以精確檔名 `publish-plan.json` 判斷已核准，不得讀檔內 `status` 欄位；`publish-plan.revoked-*` 一律視為作廢」（P4-b 審查建議）。
- 測試：xunit 新增 `RealRunnerTests`（25 個，含 Theory 展開）：預設只用假執行器且不去找 Editkin；real 模式缺／0／負預估一律拒絕且內層沒被執行；有預估時把預估交給花費停損；找不到 Editkin → 拒絕並說明不改用假執行器；dry-run 用假 `IMcpClient` 計數：Initialize／ListTools／CallTool／工廠建立皆 0 次，只留 `dry-run-plan.json`；Editkin 握手只 1 次 Initialize＋1 次 ListTools、0 次 CallTool；整個 App 下 fake／real／dry-run／未知模式的端到端與 `/api/runners`。前端 `npm test` 新增 5。
- 實機（Photino，整窗截圖，自己看過）：`docs/evidence/p4d-1-runner-disabled-badge.png`（預設「真實執行器：停用」）、`p4d-4-dryrun-badge-plan-job.png`、`p4d-5-dryrun-workbench-plan-link.png`（dry-run 黃燈、計畫檔連結）。這台電腦有裝 Editkin，但「還沒產生 Agent 啟動資料」，所以燈號是「未知」。
- **Finder 拖檔：這次沒有成功（誠實記錄）**。開了 Finder 視窗（資料夾 `/tmp/vb2-p4d/drop`，內有 demo.mp4），VBear 視窗在另一個螢幕；用 `mcp__computer__drag` 試了三次：背景模式 2 次（座標換算修正後第 2 次落點正確）、前景模式 1 次（會移動實體滑鼠）。Finder 的檔案有被點選（`p4d-3-finder-file-selected-after-drag.png`，**只存在本機，不入庫：畫面含個人資訊**），但沒有產生真正的拖放工作階段，放開後 VBear 沒收到任何上傳（`GET /api/jobs` 為 `[]`，`p4d-2-finder-drag-attempt-no-drop.png`）。原因判斷：自動化送的是合成滑鼠事件，不會讓 Finder 啟動 macOS 的拖放工作階段。**沒有用 curl 假冒**。P2-b 起前端的 drop 處理只有以程式送事件和 curl 上傳驗證過；真人 Finder 拖入仍未驗證，需要董事長手動拖一次確認。
- 已知限制：(1) 沒有任何真實執行器可以真的跑（Editkin 流程未做），real 模式對剪輯熊永遠拒絕；(2) 費用預估是設定值，不是量測值；(3) 只有剪輯熊有真實執行器位置；(4) P4-c 審查的選用建議「輸出資料夾上層 symlink 檢查」沒做（macOS 暫存資料夾本來就在 symlink 後，會誤擋）；「檔案大小剛好等於上限」現況就是拒絕（`>=`），不用改；(5) dry-run 計畫檔會跟著交接成為下一隻熊繼承的檔案；(6) Finder 拖檔未能自動化驗證（見上）。

### P4-e 實作結果（2026-12-12；審查員第 1 輪 PASS 後本機 commit `a51154a0351061034c08ad938bac5358d890c987`；基底 954733a）
- 第二批真圖 B09–B16 入庫（同 B01–B08 做法：`raw/` 唯讀、`keyed/` 由 `tools/VBear.AssetTool install` 產生、`keyed/report.json`、`SOURCES.md` 逐列 sha256）。B09 喝咖啡熊、B10 滑手機熊、B11 充電熊（四隻熊通用待機姿勢）；B12 工位桌＝desk、B13 沙發＝sofa、B14 咖啡機＝coffee、B15 充電座＝charger、B16 盆栽＝plant。`manifest.json` 這五個物件的第一候選改成 keyed PNG，原佔位 SVG 保留當退路；B09–B11 同樣「keyed 優先、佔位 SVG 退路」。
- 去背：背景 #0047BB。B10、B11、B12、B16 的深色輪廓線之間有窄縫，預設門檻會留下藍邊，所以 `InstallEntry` 新增單檔 `Low`（上限 90，超過在寫任何檔之前就拒絕），這四張用 85；其他維持全域預設。每張最小保留距離（report.json）：B09 117.3、B10 100.3、B11 102.7、B12 102.5、B13 140.0、B14 110.5、B15 96.0、B16 86.3，全部 ≥ 80；封閉背景殘留區：B09 0、B10 0、B11 3、B12 7、B13 0、B14 0、B15 0、B16 10（逐一放大看過，都是真實的透空縫隙，沒有藍色殘留）。深／淺底總覽與邊緣放大圖已看過。
- 待機姿勢：熊在 Coffee／Lounge／Charge 錨點上（`atAnchor`，不是走動中）時畫 B09／B10／B11，不論是哪一隻熊；名牌（`.bear-name`，底色＝該熊的角色色）在這三種姿勢下放大並加白框，整窗截圖看得到是誰。其餘狀態維持原本站姿／坐姿。`placement.ts` 新增 `idlePoseFor`。
- 整合測試：real 模式 Blocked → `/retry` 仍 Blocked（紀錄多一筆、不扣款、花費 0）→ `/cancel` 變 Cancelled → 再重跑 409。順手把一個既有不穩的測試（`Reporting_visibility_over_the_hub…` 固定等 300 ms）改成輪詢最多 5 秒（只改測試）。
- 測試：`dotnet build` 0 警告 0 錯誤；xunit AssetTool 62、Core 183、Data 110、Host 283、Mcp 43（共 681，P4-d 為 676）；`dotnet test VBear.sln` 整個方案連跑 3 次（其中 1 次 `--blame-hang-timeout 60s`）全過、無掛死；`npm test` 102；`npm run build` 成功。
- 整窗截圖（Photino，自己看過）：`docs/evidence/p4e-office-all-objects.png`（五種真物件都看得到）、`p4e-office-idle-anchors.png`（三隻熊分別在充電座／沙發／咖啡機，名牌清楚）；去背檢視：`p4e-keyed-overview-dark.png`、`p4e-keyed-overview-light.png`、`p4e-keyed-edges-dark.png`、`p4e-keyed-edges-light.png`。（上列特寫截圖只存在本機，不入庫：熊圖本身）
- 已知限制：(1) 第一批 B05（79.2）、B06（65.7）、B07（71.6）最小距離低於 80，是先前已接受的，這次沒動；(2) B10 手機機身與 B15 深灰藍是真實美術顏色，距離分別 115／118，不是殘留；(3) 熊在錨點時咖啡機／充電座會被熊部分遮住（要看清楚物件請看 all-objects 那張）；(4) 錨點待機姿勢是前端依「在錨點」判斷，後端沒有新的狀態；(5) 截圖用縮短的 `Studio__IdleWanderSeconds`／`AnchorDwellSeconds` 讓熊走到錨點，是測試用設定，不改預設值。

### P4-f 實作結果（2026-12-12；只 stage、未 commit，待審查員；基底 a51154a）
- 單檔 `Low` 防呆：`BuiltinInstaller.Install` 現在 `e.Low is < 0 or > MaxEntryLowThreshold`（0～90）一律拒絕，在讀任何檔、建 `keyed/` 之前就丟 `ArgumentException`（整批只要有一個壞就整批不動）。測試：−0.001、−1、−85、91 拒絕且不建資料夾／不寫 report；0 與 90 接受並記進 report；後面的項目有壞值時前面的也不寫。
- 預設時間實看（不改 `IdleWanderSeconds` 30 秒、`AnchorDwellSeconds` 20 秒）：兩次啟動都一樣——熊閒置滿 30 秒後出發，**啟動後約 33～34 秒**第一隻熊走到待機錨點（第 1 次：閒置起點 07:59:54Z、剪輯熊 08:00:27Z 到充電座、圖文熊 08:00:28Z 到沙發、發布熊 08:00:31Z 到咖啡機；第 2 次：閒置 08:03:10Z、剪輯熊與圖文熊 08:03:44Z、發布熊 08:03:48Z）；客服熊當時仍閒置。遠低於 10 分鐘，不需要改設定。
- 熊擋住咖啡機／充電座：原因是錨點站位的腳點在物件底邊正下方一列，3×3 的熊剛好蓋住 2×2 的物件。改法（後端，`WaypointGraphBuilder.AnchorStand`）：咖啡機、充電座的熊站在物件底邊下兩列（跟工位一樣，整個物件看得到）；沙發（Lounge）維持坐在沙發上；腳點最低只到倒數第二列（名牌掛在腳下，否則會被切出地板）。預設佈局的咖啡機與充電座上移一列（`gridY` 9→8），這樣站位剛好在倒數第二列。路網是每次由物件位置推導的，不需要資料遷移；**已經存在資料庫裡的舊佈局**（咖啡機／充電座在第 9 列）不會自動上移，熊會站在倒數第二列、蓋住物件下半部，名牌仍在地板內；要完全不被蓋住，把它們往上拖一列即可。
- 測試：Core 新增 3 個（咖啡機／充電座的熊離開物件、沙發維持原位、舊佈局腳點不超過倒數第二列）、AssetTool 新增 7 個展開測試；xunit AssetTool 69、Core 187、Data 110、Host 283、Mcp 43（共 692，P4-e 為 681）；`dotnet test VBear.sln` 整個方案連跑 3 次（其中 1 次 `--blame-hang-timeout 60s`）全過；`npm test` 102；`npm run build` 成功；`dotnet build` 0 警告 0 錯誤。
- 截圖（自己看過）：Photino 整窗＝`p4f-before-anchors-covered.png`（改前：預設時間，咖啡機與充電座被熊蓋住）、`p4f-idle-default-1.png`（同一張，改前預設時間實看）、`p4f-after-anchors-clear.png`（改後：三隻熊在三個錨點，咖啡機與充電座完整可見，名牌在地板內；這張為了少等用縮短的 `IdleWanderSeconds=2`、`AnchorDwellSeconds=900`，視窗在高解析螢幕上，所以尺寸不同）、`p4f-idle-default-2.png`（改後、預設時間，啟動約 52 秒時，視窗被縮小成 714×471）；網頁截圖（無頭瀏覽器開 localhost，不是 Photino）＝`p4f-web-objects-clear.png`（五種物件全部清楚可見）。
- 已知限制：(1) 熊剛抵達錨點、B09 圖第一次載入時，曾有一次截圖中熊短暫看不到（只剩名牌與氣泡），下一張就正常；沒有加預載，原因判斷為首次載入的瞬間；(2) 舊佈局不會自動搬（見上）；(3) 站位氣泡「休息中」仍會蓋到物件下緣一小部分；(4) 前後比較的視窗尺寸不同；(5) 預設等待只量了兩次。

### P4-g 熊圖移出版控（2026-12-12；只 stage、未 commit，待審查員；基底為改寫後的 `e013ab9`）
- 董事長 2026-12-12 16:12 決定：熊圖不公開，只推程式。改寫 `9fae559..HEAD` 這 13 個本機 commit（`9fae559` 與遠端都沒動），讓 `assets/studio/builtin/raw/` 與 `keyed/*.png` 不出現在任何 commit；`refs/original` 已清掉；改寫前的狀態在本機分支 `backup/pre-asset-scrub-20261212`（指向 `dd1d5df`，只在本機）。
- **本檔前面各節寫的 hash 都是改寫前的**，對照如下（舊 → 新）：
  - `1bbf125` → `2ebffe3`
  - `d56f392` → `5f673c3`
  - `6d12ee3` → `05306f7`
  - `06e0418` → `2c31830`
  - `dc8858b` → `3f2d0c8`
  - `2b43147` → `9d06abe`
  - `fcf3b2b` → `50bce96`
  - `3158edf` → `4993865`
  - `654b50c` → `3aa7a80`
  - `8a817af` → `52bc377`
  - `954733a` → `38f4c07`
  - `a51154a` → `231f90f`
  - `dd1d5df` → `e013ab9`
- `.gitignore`：`builtin/raw/`、`builtin/review/`、`builtin/keyed/*.png|jpg|jpeg|webp` 不進版控；`SOURCES.md` 與 `keyed/report.json`（純文字紀錄）留在版控。
- 沒有圖的環境（全新 clone）：`manifest.json` 的候選清單第二順位是 `placeholder/*.svg`，host 自動退回佔位圖（已實測：`/api/studio/assets/B01` 回 `image/svg+xml`）。
- 測試：`BuiltinAssetsTests` 需要真圖的 5 個改標 `[LocalArtFact]`（沒圖時顯示「略過」，不是假通過）；新增 1 個用合成圖跑完整 16 筆 `BuiltinInstaller.Install` 的測試。其餘測試本來就用暫存資料夾與合成圖。
- 本機圖檔逐一核對 sha256（123 個檔，含 candidates 與 review）與改寫前一致；另存一份在 `~/vbear-asset-safekeep-20261212/`（請勿刪除）。
- 第二次改寫（同日）：`docs/evidence/p4d-3-finder-file-selected-after-drag.png`（Finder 側欄含帳號名與電腦名）也移出尚未推的歷史，只留在本機並已 `.gitignore`；第三次改寫（同日）：`p1f-edges-*`、`p1f-overview-*`、`p1f-sitting-closeup`、`p4e-keyed-edges-*`、`p4e-keyed-overview-*` 這 9 張特寫截圖（等於公開熊圖本身）也移出尚未推的歷史，只留在本機並已 `.gitignore`。上表是三次改寫後的最終 hash。
- 仍在歷史裡的熊圖：`9fae559` 以前就已公開的 `docs/evidence/p1e-candidates-magenta.png`、`p1e-overview-checker.png`、`p1e-overview-magenta.png` 含真熊圖（遠端已有，不在這張單的改寫範圍）；其他含熊圖的截圖清單見回報。
- 不穩定測試已修正：`HudAndBehaviourTests.Reporting_visibility_over_the_hub_is_tracked_and_forgotten_on_disconnect` 在整套測試裡偶發失敗（`StartAsync()` 之後立刻斷言 `AnyVisible`，伺服器端 `OnConnectedAsync` 還沒登記）。改成輪詢最多 5 秒等 `ConnectedCount == 1` 再斷言；斷線後等 `ConnectedCount == 0` 也改用同一個 `WaitUntil` 輔助方法。只改測試，不改產品程式。另一個同類的不穩點：`JobEndpointTests.Publish_work_stops_at_the_lock_and_only_a_matching_hash_from_our_own_page_opens_it` 最後一行 `guardEvents.Count >= 3` 在 HTTP 回應後立刻斷言，但 `StudioNotifier` 送出 GuardBlocked 不等待，客戶端稍後才收到；改成先用 `Eventually` 等（只改測試）。第三個：`EndToEndTests.The_media_pipeline_runs_end_to_end_and_stops_at_the_human_approval_before_anything_is_published` 只等到「handoff support-bear>archive」就檢查順序，但「job support-bear delivered」是另一則推播、可能晚一點才到；補一個 `Settled(tape, "job support-bear delivered")`（只改測試）。

## Phase 4 待辦
- sidphoto/vbear 改成私人（private）。董事長 2026-12-09 23:30 決定：先維持公開，等 VBear 2.0 換成主線時再改。到 Phase 4 時由負責人交回 CEO 馬斯克，請董事長再確認；VBear 專案 bot 不自行更改 GitHub 設定。
- 從 Phase 3 的已知限制帶過來（寫入者建議，順序與取捨由負責人定）：
  1. 真實執行器取代假執行器（每一個都要先過花費停損與核准鎖，成本預估不得再是 0 的假值）。→ P4-d 只做了「介面、模式開關、拒絕閘門、dry-run」，還沒有任何真實執行器能跑；實際的 Editkin 剪輯流程另開單。
  2. ~~多工作並行與 `Blocked` 工作的重跑／解除~~（P4-a 已做，審查員第 2 輪 PASS，本機 commit）。
  3. Editkin 外部 MCP 接進剪輯熊（只走外部 MCP，不嵌 GPL 原始碼）。→ P4-d 做了接縫（`EditkinEditorRunner`，找不到就拒絕、只做唯讀握手）；真正叫 Editkin 剪輯的流程未做。
  4. ~~封面改成影片真實影格（本機 ffmpeg 找不到時仍退回佔位圖）~~（P4-c 已做，審查員 PASS，本機 commit `8a817af`）。
  5. HUD 模型配額與 KPI 找到真實來源之前維持「未知」。→ 仍是「未知」，P4-d 沒動。
  6. ~~核准後的收回、重新核准流程~~（P4-b 已做，審查員 PASS，本機 commit `654b50c`）。
  7. `FakePassThroughRunner.cs` 是否刪除：見上方「待決／可清理」，需董事長同意。→ 保留，未刪。
