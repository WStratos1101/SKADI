<!--
  copyright: © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
  rights_holder: Wstratos & Nguyen Gia Bao
  repository: https://github.com/WStratos1101/SKADI
  partnership: MacSkua x SKADI Assistant
  version: 2.8.10
  official_release_date: 2027-01-02
  license: Proprietary (All Rights Reserved - LICENSE)
-->

<div align="center">

<p>
  <img src="src/SKADI/Assets/skadi-icon.png" width="96" height="96" alt="SKADI Assistant" />
</p>

<h1>SKADI Assistant</h1>

<p>Zero-GPU Companion Automation Suite for MacSkua</p>

<p>
  Others launch a heavy Flash player for every alt account; SKADI runs up to 7 companions over Raw-TCP at 0% GPU, engineered for smooth 72-hour multi-account sessions on 8 GB RAM.
</p>

<p>
  Current release <code>v2.8.10</code> · 2027-01-02 · Up to 7 Raw-TCP slots · 11 Ultra Bosses · <code>.cs</code> & <code>.gbot</code>
</p>

<p>
  <img src="https://img.shields.io/badge/release-v2.8.10-007ACC?style=flat-square" alt="Release v2.8.10" />
  <img src="https://img.shields.io/badge/GPU-0%25%20Raw--TCP-4CBB17?style=flat-square" alt="0% GPU Raw-TCP" />
  <img src="https://img.shields.io/badge/ultras-11%20Bosses-E05D44?style=flat-square" alt="11 Ultra Bosses" />
  <img src="https://img.shields.io/badge/tests-72%2F72%20PASS-4CBB17?style=flat-square" alt="72/72 PASS" />
  <img src="https://img.shields.io/badge/partnership-MacSkua%20x%20SKADI-2E8B57?style=flat-square" alt="MacSkua x SKADI" />
  <img src="https://img.shields.io/badge/license-All%20Rights%20Reserved-555555?style=flat-square" alt="All Rights Reserved" />
</p>

<p>
  <a href="#tiếng-việt">Tiếng Việt</a> ·
  <a href="#english">Full English below</a> ·
  <a href="SKADI_GUIDE.md">SKADI Guide</a> ·
  <a href="https://github.com/WStratos1101/MacSkua">MacSkua Host</a> ·
  <a href="COPYRIGHT.md">Copyright & License</a>
</p>

<h3>⬇️ <a href="https://github.com/WStratos1101/SKADI/releases/latest">Download Latest (Releases)</a> · <a href="https://github.com/WStratos1101/SKADI/releases">All Releases</a> · <a href="https://github.com/WStratos1101/MacSkua/releases/latest">Bundled MacSkua</a></h3>

<p>
  Official standalone repository and release record of SKADI Assistant <code>v2.8.10</code>, developed by Wstratos & Nguyen Gia Bao in partnership with <a href="https://github.com/WStratos1101/MacSkua">MacSkua</a>.
</p>

<p><em>Vietnamese guide first (<a href="#english">jump to Full English below</a>).</em></p>

</div>

---

<a id="tiếng-việt"></a>
## Tiếng Việt

### Tổng quan

Mở nhiều tài khoản phụ theo cách truyền thống buộc máy phải chạy song song nhiều trình phát Flash/Ruffle, nhanh chóng làm đầy RAM và GPU. SKADI Assistant giải quyết tận gốc bằng kết nối Raw-TCP trực tiếp tới máy chủ trò chơi, bỏ qua toàn bộ tầng đồ họa để chạy tối đa 7 tài khoản đồng hành ở mức 0% GPU ngay cạnh cửa sổ chính của [MacSkua](https://github.com/WStratos1101/MacSkua).

- Không tốn GPU (0% GPU/tài khoản), vận hành ổn định 4 đến 7 tài khoản xuyên suốt trên máy 8 GB RAM.
- Tách bạch hoàn toàn hai chế độ `Bot (.cs / .gbot)` và `Assistant` (`Follow` / `Leech` / `Ultra`) để tránh xung đột thao tác.
- Bao phủ 11 Ultra Boss ngày và tuần, hỗ trợ Launcher Autopilot, nhận diện kỹ năng theo Aura, đồng bộ nhiệm vụ theo đội trưởng và tự phục hồi lệch trạng thái Quest.
- Đóng gói sẵn trong các bản phát hành chính thức của MacSkua và hỗ trợ cập nhật độc lập ngay trên thanh công cụ.

---

### Nâng cấp & Lịch sử phiên bản

<details open>
<summary>Nâng cấp nổi bật ở v2.8.10 (nhấn để thu gọn / mở rộng)</summary>

| Hạng mục | Chi tiết |
| --- | --- |
| Tương thích IPC đa phiên bản | Tự nhận diện `HostSupportsIpcAuth` (`MacTabBackendHost.IpcTokenEnvVar`): giữ nguyên xác thực token trên MacSkua `v2.7.1+`, đồng thời tự bỏ qua handshake `auth` trên MacSkua `<= v2.7.0` để khắc phục dứt điểm lỗi `SKADI backend did not respond.` trên bản cũ (Windows & macOS). Đạt `72/72` bài test tự động PASS. |

</details>

<details>
<summary>Bảng lịch sử phát hành đầy đủ (v2.2.0 đến v2.8.10)</summary>

Mốc phát hành đối chiếu từ [MacSkua Releases](https://github.com/WStratos1101/MacSkua/releases) và [SKADI Releases](https://github.com/WStratos1101/SKADI/releases) (UTC+7):

| Phiên bản SKADI | Bản MacSkua đi kèm | Ngày phát hành | Điểm thay đổi chính |
| --- | --- | --- | --- |
| `v2.8.10` | `MacSkua v2.7.1` (tương thích `v2.5.x–v2.7.1`) | `2027-01-02` | Tự nhận diện `HostSupportsIpcAuth` giúp chạy thông suốt cả host `v2.7.1+` lẫn `<= v2.7.0` (sửa lỗi `SKADI backend did not respond.` trên Windows & macOS); `72/72` test PASS. |
| `v2.8.9` | `MacSkua v2.7.1` (tương thích `v2.5.x–v2.7.1`) | `2027-01-02` | Tách `SkadiBackendRpcClient` độc lập khỏi host ABI (sửa crash khi bấm `Add` trên MacSkua cũ hơn `v2.7.1`); sửa ghi đè CP khi đổi class và giữ `intState = 2` trong `ParseSarPacket`; `71/71` test PASS. *(Note: NGB nói WStratos là "You are fking stupid" vì không check kỹ cái này.)* |
| `v2.8.8` | `MacSkua v2.7.1` | `2027-01-02` | Fix bug. |
| `v2.8.7` | `MacSkua v2.7.1` | `2027-01-01` | Fix bug `Scroll of Enrage` (SoE): tự rút nguyên liệu & Gold Voucher từ Bank trước, restock nhanh `>= 120` cuộn bằng Gold tại `/spellcraft` (Shop `693`, khóa cứng 0 AC); chống lặp `EnsureScroll` & chống đốt potion nhiều lần; tách quest Spellcraft khỏi `QuestSync` trong Ultra; đạt `64/64` bài test tự động PASS. |
| `v2.8.6` | `MacSkua v2.7.1` | `2027-01-01` | Nâng cấp bảo mật cho lõi SKADI và kênh giao tiếp nội bộ; sửa lỗi truyền trạng thái phiên hàng đợi trong chế độ Ultra `ALL`. |
| `v2.8.5` | `MacSkua v2.7.0` | `2027-01-01` | Ra mắt hệ thống Ultra Prep quét Inventory/Bank kèm khóa cứng 0 AC, hộp thoại xác nhận tổng hợp cho cả đội hình (tự bỏ qua khi AFK) và mua thẳng Potion bằng Gold không cần chế tay; nâng cấp chống kẹt nhịp kỹ năng, tự bọc lót taunt và hoàn thiện ổn định thực chiến cho toàn bộ 11 Ultra Boss; bổ sung thu gọn từng cánh Dock, Pop-out/Re-dock và QuestSync xả stack tự động. |
| `v2.8.4` | `MacSkua v2.6.0` | `2026-12-31` | Sửa dứt điểm nhận diện Temp Item (`bTemp = 1`) trực tiếp từ gói `dropItem` kèm kẹp max stack `iStk` trong lõi Raw-TCP (khắc phục kẹt farm Temp Item như `Souls of Limbo`); tự thoát combat về `Enter/Spawn` trước khi `loadShop` để tránh kẹt Merge Shop khi đang đánh quái; thêm bảng tiến độ `BOT PROGRESS` ở cột trái chế độ Bot (tách dòng `Target:` riêng, đếm `RUN`/`IDLE`/`ALERT`, Uptime, nâng ngưỡng cảnh báo `Quest desync` lên `x5`); khóa cứng bảng 3-taunt chuẩn cho `UltraSpeaker` (đã xác minh thắng thực tế 4/4 acc, hoàn thành quest `#9173`) và phân màu thanh trạng thái Xanh lá (Running Bot) / Xanh dương (Online chờ) / Tím (Assistant). |
| `v2.8.3` | `MacSkua v2.6.0` | `2026-12-31` | Sửa hàng loạt lỗi thực chiến Ultra Weekly Boss và xác minh đánh thắng thực tế trên server (Ultra Nulgath 116s 0 tử vong 4/4 hoàn thành quest `#8692`, Ultra Drago 191s 4/4 hoàn thành quest `#8397`): bỏ khựng 4.5s khi chờ hồi chiêu Slot 5 trong `ExecuteForceSkillAsync`; tự động chế tạo/bổ sung `Scroll of Enrage` qua Spellcraft khi dưới 30 cuộn; tự trang bị đúng class chuẩn theo từng boss và thoát combat trước khi `/house` tránh lỗi kẹt equip hoặc soft-lock khi chết; đồng bộ nhịp taunt theo gói `Abyss!` cho Ultra Nulgath (DPS+LR dồn Overfiend Blade, AP+LOO giữ debuff Nulgath); chia 2 cặp taunt độc lập cho Bowmaster Algie và Executioner Dene ở Ultra Drago; tách xử lý `cInf` (`m:2`/`m:3`) và chặn timer mù ở Phase 1 Ultra Gramiel; khóa chặn toàn bộ SmartHeal và bổ sung di chuyển về tâm `(500, 420)` cho Ultra Dage; chuyển Phase 1/Phase 2 cho Champion Drakath. Đạt 43/43 bài test tự động PASS. |
| `v2.8.2` | `MacSkua v2.6.0` | `2026-12-30` | Gia cố toàn diện Ultra Assistant (11 Boss) và xác minh đánh thắng thực tế 4/4 acc (Ultra Engineer, Ultra Ezrajal 38s 0 deaths, Ultra Warden 44s): thêm Squad Quest Barrier tự gọi đánh lại nếu còn thành viên thiếu quest và tự dừng ở `Enter` khi đủ 4/4; nhận target Boss trước khi tung buff mở màn (`Righteous Seal` ngay frame 1), tách ngưỡng Smart Heal LOO (80%) / AP (70%), delay DPS 1.2s vào phòng; sửa treo `Skills.Pause` sau wipe; theo dõi chính xác aura `Counter Attack` (`aura+`/`aura-`) kèm heal an toàn; sửa lỗi `FormatException` trên giá trị aura dạng chuỗi và xử lý khóa quest tuần/ngày (`Missing Badge`). Đạt 45/45 bài test tự động. |
| `v2.8.1` | `MacSkua v2.6.0` | `2026-12-30` | Sửa lỗi QuestSync báo hoàn thành ảo, tự động nhặt vật phẩm nhiệm vụ và hỗ trợ Quest chọn thưởng; tự bật nhặt AC Drops/insignia và xác minh trả quest ở chế độ Ultra; chặn spam BankSync khi thiếu class; chặn SmartHeal phá combo CSS/CSH/AI; và kẹp bộ đếm TempItem khi bị lệch Quest. |
| `v2.8.0` | `MacSkua v2.6.0` | `2026-12-30` | Tách lõi Raw-TCP (`AqwStateStore` / `AqwPacketReducer` / `AqwActionDispatcher`), bổ sung `world.GCDTS`/`world.GCD`/`world.loadHouseInventory`, chuẩn hóa Cell/Pad/QuestID và bảo vệ heal cho 11 Ultra Boss, đạt 44/44 bài test tự động (gồm 33 lượt giả lập 11 Ultra Boss). |
| `v2.7.1` | `MacSkua v2.6.0` | `2026-12-30` | Tách riêng nút Load Script và Run, thêm lớp bảo vệ cấu hình và dừng an toàn trước khi khởi chạy lại. |
| `v2.7.0` | `MacSkua v2.6.0` | `2026-12-30` | Mở rộng lên 11 Ultra Boss ngày và tuần kèm kiểm tra sẵn sàng trước trận, tự phục hồi lệch trạng thái Quest, thêm tùy chọn Auto Class & Boost Gear trong Assistant và đạt 15/15 bài test hồi quy tự động. |
| `v2.6.0` | `MacSkua v2.6.0` | `2026-12-29` | Điều phối ưu tiên gói tin chiến đấu và Ultra, gia cố toàn bộ 10 cơ chế Quest, giới hạn bộ nhớ dài hạn (kiểm chứng mô phỏng 72 giờ cho đội 4 và 7 tài khoản, 0 lỗi) và tích hợp dữ liệu cho Squad Monitor. |
| `v2.5.2` | `MacSkua v2.5.0` | `2026-12-29` | Gia cố giao thức Raw-TCP, nạp DLL theo phiên bản mới nhất, lưu tự động đội hình và bổ sung kiểm thử hồi quy tự động. |
| `v2.5.1` | `MacSkua v2.5.0` | `2026-12-28` | Sửa lỗi kẹt tạm dừng khi chạy lại đội hình, chuẩn hóa nút `Disconnect` và đồng nhất đồng bộ nhiệm vụ theo Leader. |
| `v2.5.0` | `MacSkua v2.5.0` | `2026-12-28` | Tách thành module độc lập `MacSkua.Skadi.dll`, hỗ trợ chạy `.gbot` và ra mắt lõi Ultra Boss. |
| `v2.4.0` | `MacSkua v2.4.0` | `2026-12-26` | Tách rõ chế độ `Bot (.cs)` và `Assistant`, công bố giấy phép độc quyền `LICENSE-SKADI`. |
| `v2.3.0` | `MacSkua v2.3.0` | `2026-12-25` | Bổ sung đồng bộ nhiệm vụ theo đội trưởng và sửa lỗi vòng lặp di chuyển. |
| `v2.2.0` | `MacSkua v2.2.0` | `2026-12-24` | Tích hợp lần đầu SKADI Assistant (Raw-TCP, 0% GPU). |

</details>

---

### Bắt đầu sử dụng

1. Tải bản phát hành chính thức mới nhất của [MacSkua](https://github.com/WStratos1101/MacSkua/releases/latest) (đã tích hợp sẵn SKADI Assistant).
2. Mở MacSkua và bấm biểu tượng `SKADI` trên thanh công cụ (hoặc nhấn `Cmd + Shift + R`).
3. Cập nhật SKADI lên bản mới nhất bất cứ lúc nào ngay trên thanh công cụ, và xem hướng dẫn chi tiết từng chế độ tại [SKADI_GUIDE.md](SKADI_GUIDE.md).

Nếu bạn tự biên dịch MacSkua từ mã nguồn mở MIT, có thể đặt file `MacSkua.Skadi.dll` vào `~/Library/Application Support/MacSkua/Modules/SKADI/` để ứng dụng tự nhận diện.

### Bản quyền & Giấy phép

- Giấy phép: Độc quyền, Proprietary, All Rights Reserved ([LICENSE](LICENSE), [LICENSE-SKADI](LICENSE-SKADI), [COPYRIGHT.md](COPYRIGHT.md)).
- Không thuộc giấy phép MIT của MacSkua hay GPL-3.0 của `MacSkuaPlayer`.
- Bản quyền thuộc về Wstratos và Nguyễn Gia Bảo.

---
---

<a id="english"></a>
## English

### Overview

Running multiple alt accounts through traditional Flash/Ruffle windows quickly saturates GPU and RAM. SKADI Assistant bypasses the graphics layer entirely and communicates directly with game servers over Raw-TCP, allowing up to 7 companion accounts to run at 0% GPU alongside [MacSkua](https://github.com/WStratos1101/MacSkua).

- Zero GPU overhead (0% GPU per slot), built for sustained 4 to 7 account sessions on 8 GB RAM hardware.
- Cleanly separated `Bot (.cs / .gbot)` and `Assistant` (`Follow` / `Leech` / `Ultra`) modes to prevent control conflicts.
- Covers 11 Daily & Weekly Ultra Bosses with pre-flight readiness checks, Launcher Autopilot, Aura-aware rotations, Leader quest sync, and automatic Quest Desync recovery.
- Bundled out of the box inside official MacSkua releases with independent toolbar updates.

---

### Upgrades & Version History

<details open>
<summary>Key upgrades in v2.8.10 (click to collapse / expand)</summary>

| Area | Details |
| --- | --- |
| Cross-Version IPC Compatibility | Auto-detects `HostSupportsIpcAuth` (`MacTabBackendHost.IpcTokenEnvVar`): strictly enforces token authentication on MacSkua `v2.7.1+` while skipping the `auth` handshake on legacy `<= v2.7.0` hosts, fixing `SKADI backend did not respond.` on older Windows & macOS builds; `72/72` automated tests PASS. |

</details>

<details>
<summary>Full release timeline (v2.2.0 to v2.8.10)</summary>

Cross-referenced from [MacSkua Releases](https://github.com/WStratos1101/MacSkua/releases) and [SKADI Releases](https://github.com/WStratos1101/SKADI/releases) (UTC+7):

| SKADI Version | Bundled MacSkua Release | Release Date | Highlights |
| --- | --- | --- | --- |
| `v2.8.10` | `MacSkua v2.7.1` (compatible `v2.5.x–v2.7.1`) | `2027-01-02` | Auto-detect `HostSupportsIpcAuth` for seamless compatibility with both `v2.7.1+` and `<= v2.7.0` hosts (fixes `SKADI backend did not respond.` on Windows & macOS); `72/72` tests PASS. |
| `v2.8.9` | `MacSkua v2.7.1` (compatible `v2.5.x–v2.7.1`) | `2027-01-02` | Self-contained `SkadiBackendRpcClient` (fixes crash when adding accounts on hosts older than `v2.7.1`); fixed class-swap CP overwrite and `ParseSarPacket` combat state; `71/71` tests PASS. *(Note: NGB told WStratos "You are fking stupid" for not checking this carefully.)* |
| `v2.8.8` | `MacSkua v2.7.1` | `2027-01-02` | Bug fixes. |
| `v2.8.7` | `MacSkua v2.7.1` | `2027-01-01` | Fixed `Scroll of Enrage` (SoE) restock bugs: withdraws owned scrolls, inks, quills, and Gold Vouchers from Bank first, fast Gold restock to `>= 120` via `/spellcraft` Shop `693` (strict 0-AC guard); prevented `EnsureScroll` loops and duplicate potion usage; isolated Spellcraft quests from Ultra `QuestSync`; `64/64` automated tests PASS. |
| `v2.8.6` | `MacSkua v2.7.1` | `2027-01-01` | Security hardening across SKADI runtime and internal communications; fixed Ultra `ALL` queue session propagation. |
| `v2.8.5` | `MacSkua v2.7.0` | `2027-01-01` | Introduced Smart Ultra Prep (Inventory/Bank scan, strict 0-AC guard, consolidated Squad confirmation dialog with AFK auto-skip, and direct Gold potion purchasing without manual crafting); improved Ultra Boss reliability with global GCD protection, automatic backup taunting, and refined weekly boss strategies across all 11 Ultras; added collapsible Dock wings, Pop-out/Re-dock windowing, and stack-aware Leader QuestSync. |
| `v2.8.4` | `MacSkua v2.6.0` | `2026-12-31` | Fixed Raw-TCP TempItem (`bTemp = 1`) ingestion directly from `dropItem` packets with `iStk` max-stack clamping (eliminates infinite TempItem farm loops such as `Souls of Limbo`); auto-exit combat to `Enter/Spawn` before `loadShop` to prevent Merge Shop failures while fighting; added left-wing `BOT PROGRESS` panel in Bot mode (two-line goal + `Target:` layout, `RUN`/`IDLE`/`ALERT` counters, Uptime, `Quest desync` alert threshold raised to `x5`); locked `UltraSpeaker` to the live-verified 3-taunt chart (4/4 clear, weekly quest `#9173`) and separated slot status bar colors into Green (Running Bot), Blue (Online Idle), and Purple (Assistant). |
| `v2.8.3` | `MacSkua v2.6.0` | `2026-12-31` | Live-tested Weekly Ultra Boss fixes with verified 4/4 server clears (Ultra Nulgath 116s 0 deaths 4/4 quest `#8692`, Ultra Drago 191s 4/4 quest `#8397`): eliminated 4.5s skill-pause stall while waiting on Slot 5 cooldown; added automatic Spellcraft restocking when `Scroll of Enrage` drops below 30; enforced per-boss canonical class equipping and out-of-combat `/house` prep to prevent stale classes and dead-in-Enter soft-locks; packet-driven `Abyss!` taunt relay for Ultra Nulgath (DPS+LR burn Overfiend Blade while AP+LOO maintain debuffs on Nulgath); dual-pair independent guard taunting for Bowmaster Algie and Executioner Dene on Ultra Drago; dual-crystal `cInf` (`m:2`/`m:3`) parsing with Phase 1 timer suppression on Ultra Gramiel; unconditional heal suppression plus return-to-center `(500, 420)` on Ultra Dage; and Phase 1/Phase 2 threshold-to-loop transition on Champion Drakath. 43/43 automated tests PASS. |
| `v2.8.2` | `MacSkua v2.6.0` | `2026-12-30` | Universal 11-Boss Ultra Assistant stability upgrade, live-verified 4/4 clears (Ultra Engineer, Ultra Ezrajal 38s 0 deaths, Ultra Warden 44s): added Squad Quest Barrier to re-pull if any member still needs the quest and park safely in `Enter` once all 4/4 are done; acquire Boss target before opening buffs (`Righteous Seal` on frame 1), stagger LOO (80%) vs AP (70%) Smart Heal and 1.2s DPS entry; fixed `Skills.Pause` deadlock after wipes; exact `Counter Attack` `aura+`/`aura-` tracking with safe healing; fixed non-numeric aura `FormatException` and daily/weekly quest lock (`Missing Badge`) handling. 45/45 automated tests PASS. |
| `v2.8.1` | `MacSkua v2.6.0` | `2026-12-30` | Fixed QuestSync false-positive completion logs, auto-registered required quest drops & choice-reward fallback, enabled AC/insignia drop pickup and verified quest turn-in in Ultra mode, stopped missing-class BankSync loops, protected CSS/CSH/AI combos from SmartHeal, and clamped desynced TempItems on rejected `ccqr`. |
| `v2.8.0` | `MacSkua v2.6.0` | `2026-12-30` | Modular Raw-TCP engine (`AqwStateStore` / `AqwPacketReducer` / `AqwActionDispatcher`), `world.GCDTS`/`world.GCD`/`world.loadHouseInventory` bridge, verified Cell/Pad/QuestID & heal guards across all 11 Ultra Bosses, and 44/44 automated tests (including 33 virtual Ultra Boss runs). |
| `v2.7.1` | `MacSkua v2.6.0` | `2026-12-30` | Separated Load Script and Run actions, added configuration guard, and enforced safe stop-before-start. |
| `v2.7.0` | `MacSkua v2.6.0` | `2026-12-30` | Expanded to 11 Daily & Weekly Ultra Bosses with pre-flight readiness checks, automatic Quest Desync recovery, optional Assist Auto Class & Boost Gear, and 15/15 automated regression tests. |
| `v2.6.0` | `MacSkua v2.6.0` | `2026-12-29` | Priority-aware combat/Ultra packet pacing, hardened all 10 Quest mechanics, bounded long-run memory caches (verified in 72-hour 4-acc and 7-acc simulations with 0 errors), and full Squad Monitor telemetry. |
| `v2.5.2` | `MacSkua v2.5.0` | `2026-12-29` | Hardened Raw-TCP reliability, version-aware module loading, persistent squad roster, and automated regression tests. |
| `v2.5.1` | `MacSkua v2.5.0` | `2026-12-28` | Fixed pause lock on squad restart, standardized `Disconnect` control, and unified Leader quest sync. |
| `v2.5.0` | `MacSkua v2.5.0` | `2026-12-28` | Separated standalone `MacSkua.Skadi.dll` module, added `.gbot` execution and Ultra Boss core. |
| `v2.4.0` | `MacSkua v2.4.0` | `2026-12-26` | Separated `Bot (.cs)` and `Assistant` modes, published proprietary `LICENSE-SKADI`. |
| `v2.3.0` | `MacSkua v2.3.0` | `2026-12-25` | Added automatic Leader quest sync and movement loop fixes. |
| `v2.2.0` | `MacSkua v2.2.0` | `2026-12-24` | Initial integration of SKADI Assistant (Raw-TCP, 0% GPU). |

</details>

---

### Getting Started

1. Download the latest official release of [MacSkua](https://github.com/WStratos1101/MacSkua/releases/latest) (SKADI Assistant is pre-bundled).
2. Launch MacSkua and click the `SKADI` icon on the toolbar (or press `Cmd + Shift + R`).
3. Keep SKADI updated directly from the toolbar anytime, and see [SKADI_GUIDE.md](SKADI_GUIDE.md) for complete usage instructions.

Users building MacSkua from its public MIT source can place `MacSkua.Skadi.dll` under `~/Library/Application Support/MacSkua/Modules/SKADI/` for dynamic loading.

### License & Ownership

- License: Proprietary, All Rights Reserved ([LICENSE](LICENSE), [LICENSE-SKADI](LICENSE-SKADI), [COPYRIGHT.md](COPYRIGHT.md)).
- Not covered by MacSkua's MIT License or `MacSkuaPlayer`'s GPL-3.0 License.
- © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.

---

<div align="center">

<p>
  <a href="SKADI_GUIDE.md">SKADI Guide</a> ·
  <a href="COPYRIGHT.md">Copyright</a> ·
  <a href="LICENSE-SKADI">Proprietary License</a> ·
  <a href="https://github.com/WStratos1101/MacSkua">MacSkua Host</a>
</p>

<p>© 2026 Wstratos &amp; Nguyen Gia Bao. All rights reserved.</p>

<p>Bản quyền thuộc về Wstratos và Nguyễn Gia Bảo.</p>

<p>
  ⬇️ <a href="https://github.com/WStratos1101/SKADI/releases/latest">Download Latest</a> ·
  <a href="https://github.com/WStratos1101/SKADI/releases">All Releases</a>
</p>

</div>
