<!--
  copyright: © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
  rights_holder: Wstratos & Nguyen Gia Bao
  repository: https://github.com/WStratos1101/SKADI
  partnership: MacSkua x SKADI Assistant
  version: 2.7.0
  official_release_date: 2026-12-30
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
  Current release <code>v2.7.0</code> · 2026-12-30 · Up to 7 Raw-TCP slots · 11 Ultra Bosses · <code>.cs</code> & <code>.gbot</code>
</p>

<p>
  <img src="https://img.shields.io/badge/release-v2.7.0-007ACC?style=flat-square" alt="Release v2.7.0" />
  <img src="https://img.shields.io/badge/GPU-0%25%20Raw--TCP-4CBB17?style=flat-square" alt="0% GPU Raw-TCP" />
  <img src="https://img.shields.io/badge/ultras-11%20Bosses-E05D44?style=flat-square" alt="11 Ultra Bosses" />
  <img src="https://img.shields.io/badge/tests-15%2F15%20PASS-4CBB17?style=flat-square" alt="15/15 PASS" />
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
  Official standalone repository and release record of SKADI Assistant <code>v2.7.0</code>, developed by Wstratos & Nguyen Gia Bao in partnership with <a href="https://github.com/WStratos1101/MacSkua">MacSkua</a>.
</p>

<p><em>Vietnamese guide first (<a href="#english">jump to Full English below</a>).</em></p>

</div>

---

<a id="tiếng-việt"></a>
## Tiếng Việt

### Tổng quan

Mở nhiều tài khoản phụ theo cách truyền thống buộc máy phải chạy song song nhiều trình phát Flash/Ruffle, nhanh chóng làm đầy RAM và GPU. SKADI Assistant giải quyết tận gốc bằng kết nối Raw-TCP trực tiếp tới máy chủ trò chơi, bỏ qua toàn bộ tầng đồ họa để chạy tối đa 7 tài khoản đồng hành ở mức 0% GPU ngay cạnh cửa sổ chính của [MacSkua](https://github.com/WStratos1101/MacSkua).

- Không tốn GPU (0% GPU/tài khoản), vận hành ổn định 4 đến 7 tài khoản xuyên suốt trên máy 8 GB RAM.
- Tách bạch hoàn toàn hai chế độ `Bot (.cs / .gbot)` và `Assistant` (`Follow` / `Leech`) để tránh xung đột thao tác.
- Bao phủ 11 Ultra Boss ngày và tuần, hỗ trợ Launcher Autopilot, nhận diện kỹ năng theo Aura, đồng bộ nhiệm vụ theo đội trưởng và tự phục hồi lệch trạng thái Quest.
- Đóng gói sẵn trong các bản phát hành chính thức của MacSkua và hỗ trợ cập nhật độc lập ngay trên thanh công cụ.

---

### Nâng cấp & Lịch sử phiên bản

<details open>
<summary>Nâng cấp nổi bật ở v2.7.0 (nhấn để thu gọn / mở rộng)</summary>

| Hạng mục | Chi tiết |
| --- | --- |
| Trọn bộ 11 Ultra Boss (Daily & Weekly) | Mở rộng lõi Ultra Boss lên 11 trận đánh: Speaker, Ezrajal, Warden, Engineer, Tyndarius, Drago, Nulgath, Dage, Darkon, Champion Drakath và Gramiel, kèm kiểm tra sẵn sàng Class và Scroll trước khi vào trận. |
| Tự phục hồi lệch trạng thái Quest | Bổ sung cơ chế tự phát hiện và đồng bộ lại trạng thái nhiệm vụ cùng kho đồ khi máy chủ từ chối trả quest nhiều lần, kết hợp gia cố toàn bộ 10 cơ chế Quest cốt lõi. |
| Tự động đổi Class & trang bị Boost (Assistant) | Thêm tùy chọn tự chuyển class Farm/Solo từ Inventory hoặc Bank và tự mặc đồ Boost khi chạy chế độ Assistant (mặc định tắt, không can thiệp vào chế độ Bot hay Ultra). |
| Độ ổn định dài hạn 72 giờ & 15/15 bài test | Áp dụng điều phối ưu tiên gói tin (chiến đấu, di chuyển, hồi máu và taunt Ultra không bị nghẽn), giới hạn bộ nhớ an toàn cho phiên treo dài (đã kiểm chứng mô phỏng 72 giờ cho đội 4 và 7 tài khoản, 0 lỗi) và vượt qua 15/15 bài kiểm thử hồi quy tự động. |
| Tách module độc lập & Squad Monitor | Phát hành dưới dạng binary độc lập (`Modules/SKADI/MacSkua.Skadi.dll`), cập nhật trực tiếp trên thanh công cụ, nạp theo phiên bản mới nhất, lưu đội hình tự động, chạy song song `.cs`/`.gbot` và cung cấp dữ liệu trực tiếp cho Squad Monitor. |

</details>

<details>
<summary>Bảng lịch sử phát hành đầy đủ (v2.2.0 đến v2.7.0)</summary>

Mốc phát hành đối chiếu từ [MacSkua Releases](https://github.com/WStratos1101/MacSkua/releases) và [SKADI Releases](https://github.com/WStratos1101/SKADI/releases) (UTC+7):

| Phiên bản SKADI | Bản MacSkua đi kèm | Ngày phát hành | Điểm thay đổi chính |
| --- | --- | --- | --- |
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
- Cleanly separated `Bot (.cs / .gbot)` and `Assistant` (`Follow` / `Leech`) modes to prevent control conflicts.
- Covers 11 Daily & Weekly Ultra Bosses with pre-flight readiness checks, Launcher Autopilot, Aura-aware rotations, Leader quest sync, and automatic Quest Desync recovery.
- Bundled out of the box inside official MacSkua releases with independent toolbar updates.

---

### Upgrades & Version History

<details open>
<summary>Key upgrades in v2.7.0 (click to collapse / expand)</summary>

| Area | Details |
| --- | --- |
| 11 Daily & Weekly Ultra Bosses | Expanded Ultra orchestration to cover Speaker, Ezrajal, Warden, Engineer, Tyndarius, Drago, Nulgath, Dage, Darkon, Champion Drakath, and Gramiel, complete with pre-flight Class and Scroll readiness checks. |
| Automatic Quest Desync Recovery | Detects repeated quest turn-in rejections, resets local quest state cleanly, and resyncs inventory automatically, backed by hardened handling across all 10 core Quest mechanics. |
| Optional Assist Auto-Loadout | Adds optional Farm/Solo class switching from Inventory or Bank and automatic Boost Gear equipping in Assistant mode (off by default, never interferes with Bot or Ultra modes). |
| 72-Hour Long-Run Stability & 15/15 Tests | Priority-aware outbound packet pacing ensures combat, movement, heals, and Ultra taunts never stall. Bounded long-run memory caches are verified in 72-hour 4-account and 7-account simulations (0 errors) alongside 15/15 automated regression tests. |
| Standalone Module & Squad Monitor | Packaged as an independent binary (`Modules/SKADI/MacSkua.Skadi.dll`) with toolbar updates, automatic newest-version loading, persistent squad rosters, `.cs`/`.gbot` execution, and live Squad Monitor telemetry. |

</details>

<details>
<summary>Full release timeline (v2.2.0 to v2.7.0)</summary>

Cross-referenced from [MacSkua Releases](https://github.com/WStratos1101/MacSkua/releases) and [SKADI Releases](https://github.com/WStratos1101/SKADI/releases) (UTC+7):

| SKADI Version | Bundled MacSkua Release | Release Date | Highlights |
| --- | --- | --- | --- |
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
