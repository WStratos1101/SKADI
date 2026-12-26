<!--
  copyright: © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
  rights_holder: Wstratos & Nguyen Gia Bao
  repository: https://github.com/WStratos1101/SKADI
  version: 2.4.0
  official_release_date: 2026-12-27
  license: Proprietary (All Rights Reserved — LICENSE)
-->

# Bản quyền, Quyền sở hữu & Xác nhận phát hành — SKADI Assistant v2.4

> [Tiếng Việt](#tiếng-việt) | [English](#english)

---

<a id="tiếng-việt"></a>
## Tiếng Việt

### Thông báo quyền sở hữu
- **Sản phẩm:** SKADI Assistant `v2.4.0` (Repository mã nguồn độc lập)
- **Chủ sở hữu quyền:** **Wstratos và Nguyễn Gia Bảo** (`Bản quyền thuộc về Wstratos và Nguyễn Gia Bảo.`)
- **Ngày phát hành chính thức:** `2026-12-27` (Tag `v2.4.0` tại `https://github.com/WStratos1101/SKADI`)
- **Giấy phép:** Độc quyền — Proprietary, All Rights Reserved ([LICENSE](LICENSE) / [LICENSE-SKADI](LICENSE-SKADI)). **KHÔNG** thuộc giấy phép MIT hay GPL-3.0.

### Mô hình phân phối (tích hợp cùng MacSkua)
Repository này là nơi lưu trữ mã nguồn độc lập và mốc ghi nhận ngày ra mắt chính thức của **SKADI Assistant**. Để người chơi tải về dùng được ngay, bản build chính thức nguyên bản của SKADI Assistant được đóng gói sẵn bên trong các bản phát hành của **MacSkua** (`https://github.com/WStratos1101/MacSkua`) theo cơ chế tách giấy phép (split license).

SKADI Assistant chỉ chạy trên tầng `.NET` host và **không** liên kết vào `MacSkuaPlayer` (GPL-3.0).

### Quyền sở hữu trí tuệ bên thứ ba
- AdventureQuest Worlds (AQW) cùng toàn bộ tài nguyên, máy chủ và thương hiệu liên quan thuộc quyền sở hữu của **Artix Entertainment, LLC**. SKADI Assistant không đóng gói hoặc chỉnh sửa tập tin máy chủ game.
- Các tên gọi mang tính tham khảo/lấy cảm hứng (ví dụ: Skadi / Seaborn từ Arknights) vẫn thuộc quyền sở hữu của các đơn vị tương ứng.

---

<a id="english"></a>
## English

### Ownership Notice
- **Product:** SKADI Assistant `v2.4.0` (Standalone Source Repository)
- **Rights Holders:** **Wstratos & Nguyen Gia Bao** (`© 2026 Wstratos & Nguyen Gia Bao. All rights reserved.`)
- **Official Launch Date:** `2026-12-27` (Tag `v2.4.0` at `https://github.com/WStratos1101/SKADI`)
- **License:** Proprietary — All Rights Reserved ([LICENSE](LICENSE) / [LICENSE-SKADI](LICENSE-SKADI)). **NOT** licensed under MIT or GPL-3.0.

### Distribution Model (Integration with MacSkua)
This repository serves as the canonical standalone source and public release timestamp record for **SKADI Assistant**. For end-user convenience, unmodified compiled builds of SKADI Assistant are bundled inside official **MacSkua** releases (`https://github.com/WStratos1101/MacSkua`) under the split license recorded in MacSkua's `COPYRIGHT.md` and `LICENSE-SKADI`.

SKADI Assistant runs exclusively inside the `.NET` host layer and does **not** link into `MacSkuaPlayer` (GPL-3.0).

### Covered Components
- `MacSkua.PacketPoC/` — Standalone Raw TCP SmartFoxServer protocol test harness and HTTP/login client.
- `src/Skua.App.Avalonia/Assets/skadi-icon.png` — SKADI UI icon asset.
- `src/Skua.App.Avalonia/Flash/RawTcpFlashUtil.cs` — Raw TCP game-state, combat, aura, skill cooldown, and packet bridge.
- `src/Skua.App.Avalonia/Models/SkadiSettings.cs` — SKADI configuration, preset, role, and Ultra settings schemas.
- `src/Skua.App.Avalonia/Services/IUltraBossStrategy.cs` — Extensible strategy interface for Ultra boss automation.
- `src/Skua.App.Avalonia/Services/SkadiAssistEngine.cs` — Companion Follow / Leech / combat / anti-counter engine.
- `src/Skua.App.Avalonia/Services/SkadiAuraSkillCatalog.cs` — Aura-aware class skill presets and catalog lookup.
- `src/Skua.App.Avalonia/Services/SkadiUltraAssist.cs` — Ultra mode orchestration core.
- `src/Skua.App.Avalonia/Services/UltraSpeakerStrategy.cs` — Ultra First Speaker strategy implementation.
- `src/Skua.App.Avalonia/Views/RawTcpRunnerWindow.axaml`, `RawTcpRunnerWindow.axaml.cs`, `RawTcpSlotItem.cs` — Avalonia runner UI and squad roster controls.
- `SKADI_GUIDE.md` — Bilingual user documentation.

### Third-Party Intellectual Property
- AdventureQuest Worlds (AQW) and all associated game assets, servers, and trademarks belong to **Artix Entertainment, LLC**. SKADI Assistant does not bundle or modify game server files.
- Naming inspiration references (such as Skadi / Seaborn from Arknights) remain the property of their respective owners.
