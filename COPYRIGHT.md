<!--
  copyright: © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
  rights_holder: Wstratos & Nguyen Gia Bao
  repository: https://github.com/WStratos1101/SKADI
  partnership: MacSkua x SKADI Assistant
  version: 2.5.0
  official_release_date: 2026-12-28
  license: Proprietary (All Rights Reserved - LICENSE)
-->

# Bản quyền, Quyền sở hữu & Xác nhận phát hành: SKADI Assistant v2.5.0

> [Tiếng Việt](#tiếng-việt) | [English](#english)

---

<a id="tiếng-việt"></a>
## Tiếng Việt

### Thông báo quyền sở hữu
- Sản phẩm: SKADI Assistant `v2.5.0` (repository mã nguồn độc lập)
- Chủ sở hữu quyền: Wstratos và Nguyễn Gia Bảo (`Bản quyền thuộc về Wstratos và Nguyễn Gia Bảo.`)
- Ngày phát hành bản 2.5.0: `2026-12-28` (Tag `v2.5.0` tại `https://github.com/WStratos1101/SKADI`; bản `v2.4.0` ra mắt ngày `2026-12-27`)
- Giấy phép: Độc quyền, Proprietary, All Rights Reserved ([LICENSE](LICENSE) / [LICENSE-SKADI](LICENSE-SKADI)). Không thuộc giấy phép MIT hay GPL-3.0.

### Mô hình hợp tác: MacSkua x SKADI Assistant
SKADI Assistant là nhánh sản phẩm độc lập do Wstratos và Nguyễn Gia Bảo sở hữu toàn bộ bản quyền, hợp tác phân phối cùng [MacSkua](https://github.com/WStratos1101/MacSkua) dưới tên gọi MacSkua x SKADI Assistant:
- Trong các bản phát hành chính thức của MacSkua (Apple Silicon, Intel và bản test local), SKADI Assistant được biên dịch thành thư viện độc lập `Modules/SKADI/MacSkua.Skadi.dll` và đóng gói kèm `LICENSE-SKADI`, `COPYRIGHT-SKADI.md`.
- MacSkua (MIT) không chứa mã nguồn độc quyền của SKADI Assistant; hai bên chỉ giao tiếp qua cầu nối interface tối thiểu (`ISkadiHost` / `ISkadiModule`).
- Việc đóng gói kèm trong `MacSkua.app` không biến SKADI Assistant thành mã nguồn mở và không cấp bất kỳ quyền sao chép, chỉnh sửa, phân phối lại hay nhận vơ bản quyền nào thông qua giấy phép MIT của MacSkua hoặc GPL-3.0 của `MacSkuaPlayer`.
- SKADI Assistant chỉ chạy trên tầng `.NET` host và không liên kết vào `MacSkuaPlayer` (GPL-3.0).

### Thành phần thuộc phạm vi bảo hộ
- `src/SKADI/MacSkua.Skadi.csproj`, `Directory.Build.props`, `Directory.Packages.props`: cấu hình biên dịch độc lập của mô-đun `MacSkua.Skadi.dll`.
- `src/SKADI/SkadiModuleEntry.cs`: điểm vào `ISkadiModule` duy nhất giao tiếp với `ISkadiHost`.
- `src/SKADI/Flash/RawTcpFlashUtil.cs`, `src/SKADI/Flash/Protocol/`: lõi mạng Raw TCP SmartFoxServer, trạng thái game, combat, aura, cooldown và HTTP auth.
- `src/SKADI/Models/SkadiSettings.cs`: lược đồ cấu hình, preset, vai trò và thiết lập Ultra.
- `src/SKADI/Services/`: `SkadiAssistEngine.cs`, `SkadiAuraSkillCatalog.cs`, `SkadiUltraAssist.cs`, `IUltraBossStrategy.cs`, `UltraSpeakerStrategy.cs`.
- `src/SKADI/Views/`: `RawTcpRunnerWindow.axaml`, `RawTcpRunnerWindow.axaml.cs`, `RawTcpSlotItem.cs`.
- `src/SKADI/Assets/skadi-icon.png`: biểu tượng giao diện SKADI Assistant.
- `SKADI_GUIDE.md`: tài liệu hướng dẫn song ngữ.

### Quyền sở hữu trí tuệ bên thứ ba
- AdventureQuest Worlds (AQW) cùng toàn bộ tài nguyên, máy chủ và thương hiệu liên quan thuộc quyền sở hữu của Artix Entertainment, LLC. SKADI Assistant không đóng gói hoặc chỉnh sửa tập tin máy chủ game.
- Các tên gọi mang tính tham khảo/lấy cảm hứng (ví dụ: Skadi / Seaborn từ Arknights) vẫn thuộc quyền sở hữu của các đơn vị tương ứng.

---

<a id="english"></a>
## English

### Ownership Notice
- Product: SKADI Assistant `v2.5.0` (Standalone Source Repository)
- Rights Holders: Wstratos & Nguyen Gia Bao (`© 2026 Wstratos & Nguyen Gia Bao. All rights reserved.`)
- Release Date (`v2.5.0`): `2026-12-28` (Tag `v2.5.0` at `https://github.com/WStratos1101/SKADI`; prior `v2.4.0` tag dated `2026-12-27`)
- License: Proprietary, All Rights Reserved ([LICENSE](LICENSE) / [LICENSE-SKADI](LICENSE-SKADI)). NOT licensed under MIT or GPL-3.0.

### Partnership Model: MacSkua x SKADI Assistant
SKADI Assistant is an independent proprietary module owned exclusively by Wstratos & Nguyen Gia Bao, distributed in partnership with [MacSkua](https://github.com/WStratos1101/MacSkua) under the MacSkua x SKADI Assistant model:
- Official MacSkua releases (Apple Silicon, Intel, and local test builds) bundle SKADI Assistant as a standalone binary module at `Modules/SKADI/MacSkua.Skadi.dll` alongside `LICENSE-SKADI` and `COPYRIGHT-SKADI.md`.
- The public MIT-licensed MacSkua tree contains zero proprietary SKADI implementation and communicates only through thin bridge interfaces (`ISkadiHost` / `ISkadiModule`).
- Bundling inside `MacSkua.app` does NOT place SKADI Assistant under the MIT License or GPL-3.0, and grants zero rights to copy, fork, modify, redistribute, or claim ownership over SKADI Assistant through MacSkua or its upstream licenses.
- SKADI Assistant runs strictly inside the `.NET` host layer and does not link into `MacSkuaPlayer` (GPL-3.0).

### Covered Components
- `src/SKADI/MacSkua.Skadi.csproj`, `Directory.Build.props`, `Directory.Packages.props`: standalone module build configuration for `MacSkua.Skadi.dll`.
- `src/SKADI/SkadiModuleEntry.cs`: single `ISkadiModule` entry point bridging to `ISkadiHost`.
- `src/SKADI/Flash/RawTcpFlashUtil.cs`, `src/SKADI/Flash/Protocol/`: Raw TCP SmartFoxServer transport, game state, combat, auras, cooldowns, and HTTP auth.
- `src/SKADI/Models/SkadiSettings.cs`: configuration, preset, role, and Ultra settings schemas.
- `src/SKADI/Services/`: `SkadiAssistEngine.cs`, `SkadiAuraSkillCatalog.cs`, `SkadiUltraAssist.cs`, `IUltraBossStrategy.cs`, `UltraSpeakerStrategy.cs`.
- `src/SKADI/Views/`: `RawTcpRunnerWindow.axaml`, `RawTcpRunnerWindow.axaml.cs`, `RawTcpSlotItem.cs`.
- `src/SKADI/Assets/skadi-icon.png`: SKADI Assistant UI icon asset.
- `SKADI_GUIDE.md`: bilingual user guide.

### Third-Party Intellectual Property
- AdventureQuest Worlds (AQW) and all associated game assets, servers, and trademarks belong to Artix Entertainment, LLC. SKADI Assistant does not bundle or modify game server files.
- Naming inspiration references (such as Skadi / Seaborn from Arknights) remain the property of their respective owners.
