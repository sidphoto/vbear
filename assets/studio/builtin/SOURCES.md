# 內建小黑熊與辦公室圖檔來源（B01～B16）

這份檔案由寫入者在 P1-f 產生（B09～B16 於 P4-e 補上），`VBear.Core`／Host 不讀它；`tests/VBear.AssetTool.Tests/BuiltinAssetsTests.cs` 會逐列核對 sha256 與尺寸。
改了任何 raw 或 keyed，必須重跑 `install` 並同步更新這張表，否則測試會失敗。

> **圖檔不在版控內。** `raw/`、`keyed/*.png`、`review/` 只放在本機（見 `.gitignore`），不推到遠端。沒有這些圖的環境（例如全新 clone）會自動退回 `assets/studio/placeholder/*.svg`；此時 `BuiltinAssetsTests` 裡需要真圖的測試會標示為「略過」，其餘用合成圖驗證 install 流程。這張表與 `keyed/report.json` 是留在版控裡的文字紀錄。

## 重現方式

```sh
dotnet run --project tools/VBear.AssetTool -c Release -- install
```

- 讀 `assets/studio/builtin/raw/BNN.png`，只寫 `assets/studio/builtin/keyed/`（工具拒絕寫 raw/，也拒絕指向 raw 的連結）。
- 底色：B01、B03～B16 用 `#0047BB`（Flow 藍幕）；B02 用 `auto`（綠幕，四角估計）；B02 另用 `high=300`，因為亮綠和深色毛的距離遠超過預設 140，邊緣的混色像素會被誤當實心而留下綠邊。
- 門檻：`low=60`（`--low` 拒絕 ≥66），`radius=2`，其餘預設。B10、B11、B12、B16 另用逐檔 `low=85`（工具上限 90）：這四張的窄縫（線纜圈、鍵盤支架、葉隙）裡留有半透明的藍色混色像素，60 去不掉；它們的主體（炭黑、木、橘、綠、白）沒有任何顏色在離藍幕 100 以內，所以安全。輪廓像素另做「螢幕色主導通道」抑制（despill），不碰毛色與發光 V。
- 每張 keyed ≤ 1 MB（超過時工具會等比縮小，最小邊不低於 512）；這 16 張都沒有被縮小。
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
| B09 | 喝咖啡熊 待機（通用） | raw/B09.png | ec9109b72b10691c7287fe230ccfbb641b8e7be6aeb9a47011d092cc982c9bae | #0047BB | keyed/B09.png | 3d78cf5e18067014a3adcd22fbe10b719a35ba595194ab610577a907ed85aa60 | 1024x1024 |
| B10 | 滑手機熊 待機（通用） | raw/B10.png | ef54e692c787aa676610f1a200d6e8e687ccbf82cd3493abad5c5f0e72468337 | #0047BB | keyed/B10.png | aa2ff0c29263059eb76774aca542c1967c423dfcab6b8b7e3610d88c3addbae6 | 1024x1024 |
| B11 | 充電熊 待機（通用） | raw/B11.png | 6f9356079aa2576458dcd82ca643a41806f0088c1856bc53fa0bb24e3f6403ac | #0047BB | keyed/B11.png | a2569b6c574548aa4f0820cfe7b616a2a4a3f751e451eac762f1537f9f465c2f | 1024x1024 |
| B12 | 雙螢幕工位桌（desk） | raw/B12.png | f402af9bc9a256f8e472919e7166bbb0072dd4a058273028a56cf03b18d75d57 | #0047BB | keyed/B12.png | 914c8a64c8e359c81de9cb12a40d3ca0817f91594ff267a388ebc1935dbc54c2 | 1024x1024 |
| B13 | 沙發（sofa） | raw/B13.png | 1d3c30ecf5fdfd1ac5d3afb823d5d59b58d6386e193d5c86c4f03a1091e568b7 | #0047BB | keyed/B13.png | 1c2716b29ec437dde0b18a01ef5738099e1a24b1bdfc1a1dd9e9199f7d7bb8c8 | 1024x1024 |
| B14 | 咖啡機（coffee） | raw/B14.png | 7dc030b1a66180f5d1bada664800ffc009ef4cfccb7aa35e1188cd55f60093c4 | #0047BB | keyed/B14.png | bb4624bb83d41cd0d5f287e40d2dae7f02cc616ab3fab694cebf97c49c79a0db | 1024x1024 |
| B15 | 充電座（charger） | raw/B15.png | cc7fb7eefe1115d9b02a2e1212201938d857d8efc6cc6ab9367402fec7e93c73 | #0047BB | keyed/B15.png | de420d9f59ae529277a8a752c7170f5eb2d6da8800676ee47defc6701aa2c151 | 1024x1024 |
| B16 | 盆栽（plant） | raw/B16.png | 1df0efd2e6406025c0f11c292a57257f708e82fb461a723d76c481eff6349b76 | #0047BB | keyed/B16.png | 1ad84a4d57a07f22ae25371b911e6d251bdcfcd5eb7173a72e52294322b1201d | 1024x1024 |

## 審查紀錄

- B01～B08 皆已由「VBear 2.0 負責人」轉述為通過社群內容審查員（負責人 2026-12-12 派工單）；寫入者沒有看到審查請求本身，這裡只轉記。
- B02：定稿＝raw/candidates/B02-c2.png（綠底），已複製為 raw/B02.png（sha256 與 candidates 原檔相同）。
- B04：採新版（負責人記錄的審查通過版本 e1b7a5e59c41）。
- B05：採新版（負責人記錄的審查通過版本 875f9c28be7c）。
- P1-f 去背成品的視覺檢查：深底 #1E1E2E、淺底 #F5F5F5 總覽與邊緣放大圖由寫入者自己看過，路徑見 docs/STATE.md 的 P1-f 小節。
- B09～B16（第二批，P4-e）：負責人轉述 CEO 已確認過審；原圖 sha256 開頭與派工單所列相符（B09 ec9109b7、B10 ef54e692、B11 6f935607、B12 f402af9b、B13 1d3c30ec、B14 7dc030b1、B15 cc7fb7ee、B16 1df0efd2）。寫入者的去背檢查：全部 8 張最小保留距離 ≥ 80、沒有半透明藍邊（藍色主導像素 ≤ 6）、深底／淺底總覽與邊緣放大圖都自己看過，圖在 docs/evidence/p4e-keyed-*.png（只存在本機，不入庫：熊圖本身）。B10 手機機身是淺藍灰（距藍幕 115）、B15 充電座機身是深石板藍（距藍幕 118），是原圖本來的顏色，不是殘留。
- B09～B11 是四隻熊共用的待機圖（V 字白色），程式用名牌（職能色）標出是哪一隻熊。

## 不入庫

- `raw/candidates/`、`raw/*.jpg`（預覽重複檔）、`review/` 不入庫（P1-f 起；B09～B16 的 raw 自 P4-e 起入庫）；.gitignore 已排除 candidates 與 jpg，且都不刪。
