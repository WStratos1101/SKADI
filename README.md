<!--
  copyright: © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
  rights_holder: Wstratos & Nguyen Gia Bao
  repository: https://github.com/WStratos1101/SKADI
  version: 2.4.0
  official_release_date: 2026-12-27
  license: Proprietary (All Rights Reserved — LICENSE)
-->

# SKADI Assistant v2.4

> [Tiếng Việt](#tiếng-việt) | [English](#english)

Repository mã nguồn chính thức và mốc ghi nhận ngày phát hành của **SKADI Assistant v2.4** (`v2.4.0` — **2026-12-27**).

---

<a id="tiếng-việt"></a>
## Tiếng Việt

### Giới thiệu về SKADI Assistant
**SKADI Assistant** là hệ thống điều khiển tài khoản đồng hành siêu nhẹ được phát triển riêng để chạy song song tối đa **7 tài khoản** ngay cạnh cửa sổ chính của [MacSkua](https://github.com/WStratos1101/MacSkua). Hệ thống hỗ trợ cả 2 hướng sử dụng:
- **Bot (.cs):** Nạp và chạy chung kịch bản Skua `.cs` theo đội hình (farm nhóm, nhiệm vụ, đánh boss Ultra).
- **Assistant:** Tự động đi theo đội trưởng (`Follow` / `Leech`), hỗ trợ đánh quái, hồi máu, quản lý kỹ năng/aura và chế độ **Ultra** chuyên biệt (`SkadiUltraAssist`).

### Raw TCP là gì và vì sao lại nhẹ?
Thông thường, mỗi tài khoản AQW phải mở một trình phát Flash/Ruffle đầy đủ để tải SWF, vẽ đồ họa, chạy animation và giữ vòng lặp hình ảnh — tốn nhiều RAM và GPU.

**Raw TCP** bỏ qua hoàn toàn tầng đồ họa (`game.swf` / Ruffle / Metal) và **kết nối trực tiếp tới SmartFoxServer của AQW qua socket TCP** để gửi/nhận gói tin giao thức gốc (`verChk`, `login`, `firstJoin`, `gar`, `ct`, `anims`, `aura`...):
- **0% GPU** cho mỗi tài khoản SKADI (không dựng khung hình, không render hiệu ứng).
- **Tiết kiệm RAM/CPU rõ rệt**, phù hợp chạy 4–7 tài khoản đồng thời trên máy **8 GB RAM** mà quạt máy vẫn êm.
- **Đầy đủ lõi `Skua.Core`** (`RawTcpFlashUtil`): vẫn biên dịch và thực thi script C#, theo dõi HP/MP/aura/cooldown/inventory và phản hồi mechanic thời gian thực.

### Dành cho người chơi
Bạn **không cần** tự build từ repository này. Bản build chính thức của **SKADI Assistant v2.4** đã được đóng gói sẵn trong các bản phát hành của [MacSkua](https://github.com/WStratos1101/MacSkua) — tải một lần là dùng được ngay.

Hướng dẫn sử dụng chi tiết: [SKADI_GUIDE.md](SKADI_GUIDE.md).

### Thành phần chính trong repo
- `MacSkua.PacketPoC/` — Console PoC giao tiếp SmartFoxServer Raw TCP (HTTP auth, handshake, log gói tin, state).
- `src/Skua.App.Avalonia/` — Các mô-đun SKADI chạy trên tầng `.NET` host:
  - `Flash/RawTcpFlashUtil.cs` — Cầu nối gói tin Raw TCP, combat, cooldown, aura và inventory.
  - `Services/SkadiAssistEngine.cs` — Động cơ Follow / Leech / hỗ trợ đánh và né phản công.
  - `Services/SkadiUltraAssist.cs`, `IUltraBossStrategy.cs`, `UltraSpeakerStrategy.cs` — Lõi phụ điều phối chế độ Ultra có khả năng mở rộng theo từng boss.
  - `Services/SkadiAuraSkillCatalog.cs` — Bộ preset kỹ năng theo aura/class.
  - `Models/SkadiSettings.cs` & `Views/RawTcpRunnerWindow.axaml/.cs` — Schema cấu hình và giao diện điều khiển đội hình.

### Bản quyền & Giấy phép
- **Giấy phép:** Độc quyền — Proprietary, All Rights Reserved ([LICENSE](LICENSE) / [LICENSE-SKADI](LICENSE-SKADI) / [COPYRIGHT.md](COPYRIGHT.md)).
- **Không** thuộc giấy phép MIT hay GPL-3.0.
- `Bản quyền thuộc về Wstratos và Nguyễn Gia Bảo.`

---

<a id="english"></a>
## English

### About SKADI Assistant
**SKADI Assistant** is a lightweight companion automation engine designed to run up to **7 accounts** alongside the main [MacSkua](https://github.com/WStratos1101/MacSkua) window. It supports two independent workflows:
- **Bot (.cs):** Loads and runs shared Skua `.cs` scripts across the squad (group farming, quests, Ultra bosses).
- **Assistant:** Follows a chosen Leader (`Follow` / `Leech`) with combat support, healing, aura-aware skills, and a dedicated **Ultra** orchestration core (`SkadiUltraAssist`).

### What is Raw TCP and why is it lightweight?
Normally, each AQW account runs a full Flash/Ruffle player to load SWF assets, draw graphics, and run frame loops — consuming significant GPU and RAM.

**Raw TCP** bypasses the graphics stack (`game.swf` / Ruffle / Metal) and **connects directly to AQW's SmartFoxServer over a raw TCP socket**, exchanging native protocol packets (`verChk`, `login`, `firstJoin`, `gar`, `ct`, `anims`, `aura`, etc.):
- **0% GPU** per SKADI account (no rendering pipeline or frame drawing).
- **Lower RAM and CPU footprint**, practical for running 4–7 accounts concurrently on **8 GB RAM** hardware.
- **Full `Skua.Core` compatibility** (`RawTcpFlashUtil`): tracks HP/MP/auras/cooldowns/inventory and executes C# scripts directly over TCP.

### For Players
You do **not** need to build from this repository manually. Official unmodified releases of [MacSkua](https://github.com/WStratos1101/MacSkua) already bundle **SKADI Assistant v2.4** ready to use out of the box.

Full user guide: [SKADI_GUIDE.md](SKADI_GUIDE.md).

### Repository Layout
- `MacSkua.PacketPoC/` — Standalone Raw TCP SmartFoxServer protocol harness.
- `src/Skua.App.Avalonia/` — Host-layer `.NET` SKADI modules (`RawTcpFlashUtil`, `SkadiAssistEngine`, `SkadiUltraAssist`, `IUltraBossStrategy`, `UltraSpeakerStrategy`, `SkadiAuraSkillCatalog`, `SkadiSettings`, and `RawTcpRunnerWindow` UI).

### License & Ownership
- **License:** Proprietary — All Rights Reserved ([LICENSE](LICENSE) / [LICENSE-SKADI](LICENSE-SKADI) / [COPYRIGHT.md](COPYRIGHT.md)).
- Explicitly excluded from MIT and GPL-3.0 licensing.
- `© 2026 Wstratos & Nguyen Gia Bao. All rights reserved.`
