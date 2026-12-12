# 內建小黑熊圖檔來源（B01～B08）

這份檔案由寫入者在 P1-f 產生，`VBear.Core`／Host 不讀它；`tests/VBear.AssetTool.Tests/BuiltinAssetsTests.cs` 會逐列核對 sha256 與尺寸。
改了任何 raw 或 keyed，必須重跑 `install` 並同步更新這張表，否則測試會失敗。

## 重現方式

```sh
dotnet run --project tools/VBear.AssetTool -c Release -- install
```

- 讀 `assets/studio/builtin/raw/B0N.png`，只寫 `assets/studio/builtin/keyed/`（工具拒絕寫 raw/，也拒絕指向 raw 的連結）。
- 底色：B01、B03～B08 用 `#0047BB`（Flow 藍幕）；B02 用 `auto`（綠幕，四角估計）；B02 另用 `high=300`，因為亮綠和深色毛的距離遠超過預設 140，邊緣的混色像素會被誤當實心而留下綠邊。
- 門檻：`low=60`（工具拒絕 ≥66），`radius=2`，其餘預設。輪廓像素另做「螢幕色主導通道」抑制（despill），不碰毛色與發光 V。
- 每張 keyed ≤ 1 MB（超過時工具會等比縮小，最小邊不低於 512）；這 8 張都沒有被縮小。
- 去背參數、每張最小保留距離與封閉區結果：`keyed/report.json`。

## 對照表

| 編號 | 名稱 | 原圖 | 原圖 sha256 | 底色 | 去背成品 | 成品 sha256 | 尺寸 |
|---|---|---|---|---|---|---|---|
| B01 | 剪輯熊 坐 | raw/B01.png | 6a10d68c11ec3262ecbbd3677b4ebb555b24e46188a0ffd49a9be91719112bc3 | #0047BB | keyed/B01.png | 76b387d18760d8ec98ad7f9372e019351bf49a9142e397e908222123141d99dd | 1024x1024 |
| B02 | 剪輯熊 站 | raw/B02.png | 5c7fa6d1443a0be6419f5de21ab46104f273f33b24d90386b9236de0d12bb21b | auto（四角估計 #0CFA04） | keyed/B02.png | 6fa778010a07e4160c8815f6c05fd94cb7275fa8ae70269c09e92a479f31b03f | 1024x1024 |
| B03 | 圖文熊 坐 | raw/B03.png | 9a47286c07e7cbdb13bfdb489922c4aab8f2aa8629dcb6b173b933ac67eaef03 | #0047BB | keyed/B03.png | 7c18a8a735c0812069c3733b6bde50208b6d654aab293eb9a417eae76e0b32af | 1024x1024 |
| B04 | 圖文熊 站 | raw/B04.png | 659cc662c643e3982460d0941992d13219208a0dc4443e770f8aa11dc8ec0a8c | #0047BB | keyed/B04.png | a7fdfdd42ba31863c3ec6986cc079dda087889cfc19bf5eb72247be872687225 | 1024x1024 |
| B05 | 發布熊 坐 | raw/B05.png | c2d04ff1fd51111e1ed2b91ad2104135ff442579ed5666b10f26acc376b6dc96 | #0047BB | keyed/B05.png | db40491668b91c940c1f0f84fd5af7f83c6059d0b8dd54c1af872f8ed19cc5f6 | 1024x1024 |
| B06 | 發布熊 站 | raw/B06.png | cd0e27c0c08479655d2ddc39aa0ede72d3b17b125a37e09076f5c5c6c24b24ca | #0047BB | keyed/B06.png | 62c8d0ebe9742c1e4d6d39c1ae4e0c6d027bb819cb1af4e96e775bee3fde0068 | 1024x1024 |
| B07 | 客服熊 坐 | raw/B07.png | 06774dd1284479417d384cfae0e8324dfe653c4b8362a92e4479ea5dbe487e79 | #0047BB | keyed/B07.png | d019b789d4319da717ebf83bea3285b3cb5b24d49133c14fe9055d600b51935f | 1024x1024 |
| B08 | 客服熊 站 | raw/B08.png | 781f3ef4190e51d8531df755fa7545dc241b0d1367c274d7cae6970eec0ea089 | #0047BB | keyed/B08.png | 3886e480ee7479949afa078bd0842236543f9b08b166a1296161222f01df26ce | 1024x1024 |

## 審查紀錄

- B01～B08 皆已由「VBear 2.0 負責人」轉述為通過社群內容審查員（負責人 2026-12-12 派工單）；寫入者沒有看到審查請求本身，這裡只轉記。
- B02：定稿＝raw/candidates/B02-c2.png（綠底），已複製為 raw/B02.png（sha256 與 candidates 原檔相同）。
- B04：採新版（負責人記錄的審查通過版本 e1b7a5e59c41）。
- B05：採新版（負責人記錄的審查通過版本 875f9c28be7c）。
- P1-f 去背成品的視覺檢查：深底 #1E1E2E、淺底 #F5F5F5 總覽與邊緣放大圖由寫入者自己看過，路徑見 docs/STATE.md 的 P1-f 小節。

## 不入庫

- `raw/candidates/`、`raw/*.jpg`（預覽重複檔）、`raw/B09～B16.png` 與 `review/` 不在 P1-f 的 commit 範圍；.gitignore 已排除 candidates 與 jpg，且都不刪。
