<!--
  copyright: © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
  rights_holder: Wstratos & Nguyen Gia Bao
  repository: https://github.com/WStratos1101/SKADI
  partnership: MacSkua x SKADI Assistant
  version: 2.6.0
  official_release_date: 2026-12-29
  license: Proprietary (All Rights Reserved - LICENSE)
-->

# SKADI Assistant v2.6.0

> [Tiếng Việt](#tiếng-việt) | [English](#english)

Repository mã nguồn chính thức và mốc ghi nhận phát hành của SKADI Assistant `v2.6.0` (2026-12-29).

---

<a id="tiếng-việt"></a>
## Tiếng Việt

### Giới thiệu
SKADI Assistant là mô-đun điều khiển tài khoản đồng hành siêu nhẹ, chạy tối đa 7 tài khoản qua Raw TCP ngay cạnh cửa sổ chính của [MacSkua](https://github.com/WStratos1101/MacSkua) theo mô hình hợp tác MacSkua x SKADI Assistant.

Điểm mới ở bản 2.5.0:
- Tách thành assembly độc lập `MacSkua.Skadi.dll` (khoảng 398 KB), nạp động qua cầu nối `ISkadiHost` / `ISkadiModule` của MacSkua.
- Tách bạch hoàn toàn mã nguồn, giấy phép và metadata bản quyền giữa MacSkua (MIT) và SKADI Assistant (Proprietary, All Rights Reserved).
- Hỗ trợ chạy cả kịch bản `.cs` lẫn `.gbot` (thông qua lõi `.gbot` pure C# của Skua.Core, không cần Roslyn).
- Hỗ trợ chế độ Ultra (`SkadiUltraAssist` và giao diện `IUltraBossStrategy`) bên cạnh hai chế độ `Follow` và `Leech`.
- Đóng gói sẵn trong các bản phát hành chính thức của MacSkua (`Modules/SKADI/MacSkua.Skadi.dll`) trên Apple Silicon, Intel và bản test local.

### Raw TCP là gì và vì sao lại nhẹ?
Thông thường, mỗi tài khoản AQW phải mở một trình phát Flash/Ruffle đầy đủ để tải SWF, vẽ đồ họa và chạy animation, tốn nhiều RAM và GPU.

Raw TCP bỏ qua toàn bộ tầng đồ họa (`game.swf` / Ruffle / Metal) và kết nối trực tiếp tới SmartFoxServer của AQW qua socket TCP để trao đổi gói tin giao thức gốc (`verChk`, `login`, `firstJoin`, `gar`, `ct`, `anims`, `aura`):
- 0% GPU cho mỗi tài khoản SKADI.
- Tiết kiệm RAM và CPU rõ rệt, phù hợp chạy 4-7 tài khoản đồng thời trên máy 8 GB RAM.
- Giữ tương thích lõi `Skua.Core` (`RawTcpFlashUtil`) để chạy script `.cs`, `.gbot`, theo dõi HP/MP/aura/cooldown/inventory và phản hồi mechanic thời gian thực.

### Dành cho người chơi
Bạn không cần tự build từ repository này. Bản build chính thức của SKADI Assistant `v2.5.0` đã được đóng gói sẵn trong các bản phát hành `MacSkua 2.5.0` (`.dmg` / `.zip`) tại [MacSkua](https://github.com/WStratos1101/MacSkua). Mở app và bấm nút `SKADI` là dùng ngay.

Nếu dùng bản tự build từ source code public MIT của MacSkua, có thể đặt file `MacSkua.Skadi.dll` vào `~/Library/Application Support/MacSkua/Modules/SKADI/` để app nạp động.

Hướng dẫn sử dụng chi tiết: [SKADI_GUIDE.md](SKADI_GUIDE.md).

### Kiến trúc mô-đun
- `src/SKADI/MacSkua.Skadi.csproj`: project độc lập xuất `MacSkua.Skadi.dll` kèm metadata bản quyền độc quyền.
- `src/SKADI/SkadiModuleEntry.cs`: entry point duy nhất triển khai `ISkadiModule`.
- `src/SKADI/Flash/`: lõi mạng Raw TCP SmartFoxServer và giao thức HTTP auth.
- `src/SKADI/Services/`: động cơ `SkadiAssistEngine`, catalog aura/skill và lõi Ultra (`SkadiUltraAssist`, `UltraSpeakerStrategy`).
- `src/SKADI/Views/`: cửa sổ điều khiển đội hình tối đa 7 tài khoản và khung log.

### Lịch sử phát hành
Mốc thời gian được đối chiếu trực tiếp từ trang Releases của [MacSkua](https://github.com/WStratos1101/MacSkua/releases) và repository độc lập [SKADI](https://github.com/WStratos1101/SKADI/releases) (quy đổi theo giờ Việt Nam UTC+7):

| Phiên bản SKADI | Bản MacSkua đi kèm | Ngày phát hành (UTC+7) | Ghi chú |
| --- | --- | --- | --- |
| `v2.2.0` | `MacSkua v2.2.0` | `2026-12-24` | Tích hợp lần đầu SKADI Assistant (Raw TCP, 0% GPU) |
| `v2.3.0` | `MacSkua v2.3.0` | `2026-12-25` | Đồng bộ quest Leader, sửa lỗi `world.uoTree` và vòng lặp `AlwaysGoto` |
| `v2.4.0` | `MacSkua v2.4.0` | `2026-12-26` (trên MacSkua), `2026-12-27` (repo SKADI độc lập) | Tách rõ chế độ `Bot (.cs)` và `Assistant`, công bố giấy phép độc quyền `LICENSE-SKADI` |
| `v2.5.0` | `MacSkua v2.5.0` | `2026-12-28` | Tách thành module độc lập `MacSkua.Skadi.dll` (MacSkua x SKADI Assistant), hỗ trợ `.gbot` và `SkadiUltraAssist` |
| `v2.5.1` | `MacSkua v2.5.0` | `2026-12-28` | Sửa kẹt pause khi `Start All` lại sau `Stop All`, đổi nút ngắt TCP thành `Disconnect`, đồng nhất tên Leader khi đồng bộ quest |
| `v2.5.2` | `MacSkua v2.5.0` | `2026-12-29` | Tổng rà soát giao thức Raw TCP (`bankSwapInv`, `serverUseItem`, `FlashArray`, `maximumQuestTurnIns`, Member relogin), chuẩn hóa nạp DLL theo phiên bản mới nhất, lưu tự động danh sách squad và thêm bộ test hồi quy loopback |
| `v2.6.0` | `MacSkua v2.6.0` | `2026-12-29` | Tách kiến trúc `RawTcpFlashUtil` thành 4 `partial class`, thêm bộ điều tiết nhịp gói ưu tiên combat/Ultra, xử lý `respawnMon`/`sar`/`sars`/`loadInventory`, hoàn thiện 10 nhóm cơ chế Quest (`strQuests`, `getCPByID`, `turnin: []`, `ccqr` rejection), giới hạn bộ nhớ dài hạn (đã mô phỏng 72 giờ cho 4 acc và 7 acc, 0 lỗi) và telemetry đầy đủ cho Squad Monitor |

### Bản quyền & Giấy phép
- Giấy phép: Độc quyền, Proprietary, All Rights Reserved ([LICENSE](LICENSE) / [LICENSE-SKADI](LICENSE-SKADI) / [COPYRIGHT.md](COPYRIGHT.md)).
- Không thuộc giấy phép MIT của MacSkua hay GPL-3.0 của `MacSkuaPlayer`.
- `Bản quyền thuộc về Wstratos và Nguyễn Gia Bảo.`

---

<a id="english"></a>
## English

### Overview
SKADI Assistant is a lightweight Raw TCP companion automation module designed to run up to 7 accounts alongside [MacSkua](https://github.com/WStratos1101/MacSkua) under the MacSkua x SKADI Assistant partnership.

Highlights in v2.5.0:
- Separated into an independent binary module (`MacSkua.Skadi.dll`, ~398 KB), loaded dynamically through the minimal MIT host bridge (`ISkadiHost` / `ISkadiModule`).
- Clean legal and technical separation between MacSkua (MIT) and SKADI Assistant (Proprietary, All Rights Reserved).
- Supports both `.cs` scripts and `.gbot` scripts (via Skua.Core's pure C# `.gbot` engine, zero Roslyn).
- Includes Ultra mode (`SkadiUltraAssist` and extensible `IUltraBossStrategy`) alongside `Follow` and `Leech`.
- Bundled out of the box inside official MacSkua release builds (`Modules/SKADI/MacSkua.Skadi.dll`) for Apple Silicon, Intel, and local test builds.

### What is Raw TCP and why is it lightweight?
Normally, each AQW account runs a full Flash/Ruffle player to load SWF assets, draw graphics, and run frame loops, consuming significant GPU and RAM.

Raw TCP bypasses the graphics stack (`game.swf` / Ruffle / Metal) and connects directly to AQW's SmartFoxServer over a raw TCP socket, exchanging native protocol packets (`verChk`, `login`, `firstJoin`, `gar`, `ct`, `anims`, `aura`):
- 0% GPU per SKADI account.
- Lower RAM and CPU footprint, practical for running 4-7 accounts concurrently on 8 GB RAM hardware.
- Full `Skua.Core` compatibility (`RawTcpFlashUtil`) for `.cs` and `.gbot` scripts, HP/MP/auras/cooldowns/inventory tracking, and real-time mechanics.

### For Players
You do not need to build from this repository manually. Official `MacSkua 2.5.0` releases (`.dmg` / `.zip`) from [MacSkua](https://github.com/WStratos1101/MacSkua) already include `MacSkua.Skadi.dll` inside the app bundle. Open MacSkua and click `SKADI` to start.

Users compiling MacSkua from its public MIT source can place `MacSkua.Skadi.dll` under `~/Library/Application Support/MacSkua/Modules/SKADI/` for runtime loading.

Full user guide: [SKADI_GUIDE.md](SKADI_GUIDE.md).

### Module Architecture
- `src/SKADI/MacSkua.Skadi.csproj`: standalone project outputting `MacSkua.Skadi.dll` with embedded proprietary metadata.
- `src/SKADI/SkadiModuleEntry.cs`: single entry point implementing `ISkadiModule`.
- `src/SKADI/Flash/`: Raw TCP SmartFoxServer engine and HTTP auth protocol.
- `src/SKADI/Services/`: `SkadiAssistEngine`, aura/skill catalog, and Ultra orchestration (`SkadiUltraAssist`, `UltraSpeakerStrategy`).
- `src/SKADI/Views/`: Avalonia control window managing up to 7 accounts and logs.

### Release Timeline
Timestamps are cross-referenced directly from [MacSkua Releases](https://github.com/WStratos1101/MacSkua/releases) and the standalone [SKADI Releases](https://github.com/WStratos1101/SKADI/releases) page (UTC+7):

| SKADI Version | Bundled MacSkua Release | Release Date (UTC+7) | Notes |
| --- | --- | --- | --- |
| `v2.2.0` | `MacSkua v2.2.0` | `2026-12-24` | Initial integration of SKADI Assistant (Raw TCP, 0% GPU) |
| `v2.3.0` | `MacSkua v2.3.0` | `2026-12-25` | Leader quest sync, `world.uoTree` and `AlwaysGoto` fixes |
| `v2.4.0` | `MacSkua v2.4.0` | `2026-12-26` (MacSkua), `2026-12-27` (standalone SKADI repo) | Split `Bot (.cs)` and `Assistant` modes, published proprietary `LICENSE-SKADI` |
| `v2.5.0` | `MacSkua v2.5.0` | `2026-12-28` | Separated standalone `MacSkua.Skadi.dll` module (MacSkua x SKADI Assistant), `.gbot` and `SkadiUltraAssist` support |
| `v2.5.1` | `MacSkua v2.5.0` | `2026-12-28` | Fixed stuck Assist pause on `Start All` after `Stop All`, renamed TCP disconnect button to `Disconnect`, unified Leader lookup in quest sync |
| `v2.5.2` | `MacSkua v2.5.0` | `2026-12-29` | Full Raw TCP protocol hardening (`bankSwapInv`, `serverUseItem`, `FlashArray`, `maximumQuestTurnIns`, Member relogin), version-aware module loading, persistent squad roster, and automated loopback regression tests |
| `v2.6.0` | `MacSkua v2.6.0` | `2026-12-29` | Split `RawTcpFlashUtil` into 4 clean partial classes, priority-aware outbound packet pacing, added `respawnMon`/`sar`/`sars`/`loadInventory`, hardened all 10 Quest mechanics (`strQuests`, `getCPByID`, empty `turnin`, `ccqr` rejection), bounded long-run memory caches (verified in 72-hour 4-acc and 7-acc virtual runs with 0 errors), and full Squad Monitor telemetry |

### License & Ownership
- License: Proprietary, All Rights Reserved ([LICENSE](LICENSE) / [LICENSE-SKADI](LICENSE-SKADI) / [COPYRIGHT.md](COPYRIGHT.md)).
- Explicitly excluded from MacSkua's MIT License and `MacSkuaPlayer`'s GPL-3.0 license.
- `© 2026 Wstratos & Nguyen Gia Bao. All rights reserved.`
