<!--
  copyright: © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
  rights_holder: Wstratos & Nguyen Gia Bao
  repository: https://github.com/WStratos1101/SKADI
  partnership: MacSkua x SKADI Assistant
  applies_to: All versions (v2.4.0 and all subsequent releases; current v2.8.8)
  initial_release_date: 2026-12-27
  license: Proprietary (All Rights Reserved - LICENSE / LICENSE-SKADI)
-->

# Bản quyền, Quyền sở hữu & Phạm vi bảo hộ: SKADI Assistant

> [Tiếng Việt](#tiếng-việt) | [English](#english)

---

<a id="tiếng-việt"></a>
## Tiếng Việt

### Thông báo quyền sở hữu
- Sản phẩm: SKADI Assistant (repository mã nguồn độc lập, áp dụng cho mọi phiên bản từ `v2.4.0` trở đi — hiện tại `v2.8.8`)
- Chủ sở hữu quyền: Wstratos và Nguyễn Gia Bảo (`Bản quyền thuộc về Wstratos và Nguyễn Gia Bảo.`)
- Ngày phát hành chính thức đầu tiên: `2026-12-27` (Tag `v2.4.0` tại `https://github.com/WStratos1101/SKADI`)
- Giấy phép: Độc quyền, Proprietary, All Rights Reserved ([LICENSE](LICENSE) / [LICENSE-SKADI](LICENSE-SKADI)). Không thuộc giấy phép MIT hay GPL-3.0.

### Mô hình hợp tác: MacSkua x SKADI Assistant
SKADI Assistant là nhánh sản phẩm độc lập do Wstratos và Nguyễn Gia Bảo sở hữu toàn bộ bản quyền, hợp tác phân phối cùng [MacSkua](https://github.com/WStratos1101/MacSkua) dưới tên gọi MacSkua x SKADI Assistant:
- Trong các bản phát hành chính thức của MacSkua (macOS Apple Silicon, macOS Intel, Windows và bản test local), SKADI Assistant được biên dịch thành thư viện độc lập `Modules/SKADI/MacSkua.Skadi.dll` (hoặc cập nhật độc lập qua kênh phát hành chính thức của SKADI) và đóng gói kèm `LICENSE-SKADI`, `COPYRIGHT-SKADI.md`.
- MacSkua (MIT) không chứa mã nguồn độc quyền của SKADI Assistant; hai bên chỉ giao tiếp qua cầu nối interface tối thiểu (`ISkadiHost` / `ISkadiModule`).
- Việc đóng gói kèm hoặc nạp động trong MacSkua không biến SKADI Assistant thành mã nguồn mở và không cấp bất kỳ quyền sao chép, chỉnh sửa, phân phối lại hay nhận vơ bản quyền nào thông qua giấy phép MIT của MacSkua hoặc GPL-3.0 của `MacSkuaPlayer`.
- SKADI Assistant chỉ chạy trên tầng `.NET` host và không liên kết vào `MacSkuaPlayer` (GPL-3.0).

### Thành phần thuộc phạm vi bảo hộ
- `src/MacSkua.Skadi.csproj`, `src/Directory.Build.props`, `src/Directory.Packages.props`: cấu hình biên dịch độc lập của mô-đun `MacSkua.Skadi.dll`.
- `src/SkadiModuleEntry.cs`: điểm vào `ISkadiModule` duy nhất giao tiếp với `ISkadiHost`.
- `src/Flash/RawTcpFlashUtil.cs`, `src/Flash/Engine/` (`AqwActionDispatcher.cs`, `AqwPacketReducer.cs`, `AqwStateStore.cs`), `src/Flash/Protocol/` (`AqwHttpClient.cs`, `AqwPacketCodec.cs`, `SmartFoxClient.cs`): lõi mạng Raw TCP SmartFoxServer, trạng thái game, hàng đợi hành động, combat, aura, cooldown và HTTP auth.
- `src/Models/SkadiSettings.cs`: lược đồ cấu hình, preset, vai trò và thiết lập Ultra.
- `src/Services/`: `SkadiAssistEngine.cs`, `SkadiAuraSkillCatalog.cs`, `SkadiBankHelper.cs`, `SkadiLoadoutHelper.cs`, `SkadiUltraAllCoordinator.cs`, `SkadiUltraAssist.cs`, `SkadiUltraGearService.cs`, `SkadiUltraPotionService.cs`, `SkadiUltraPrepCoordinator.cs`, `SkadiUltraScrollService.cs`, `IUltraBossStrategy.cs`, `UltraBossStrategyCatalog.cs`, `UltraGramielStrategy.cs`, `UltraSpeakerStrategy.cs`.
- `src/Views/`: `RawTcpRunnerWindow.axaml(.cs)`, `RawTcpSlotItem.cs`, `UltraAllReplayDialog.axaml(.cs)`, `UltraPrepConfirmDialog.axaml(.cs)`.
- `src/Assets/skadi-icon.png` và `src/tools/`: biểu tượng giao diện và công cụ hỗ trợ đóng gói/kiểm tra.
- `SKADI_GUIDE.md` và `docs/images/skadi/`: tài liệu hướng dẫn song ngữ cùng bộ ảnh minh họa.

### Quyền sở hữu trí tuệ bên thứ ba
- AdventureQuest Worlds (AQW) cùng toàn bộ tài nguyên, máy chủ và thương hiệu liên quan thuộc quyền sở hữu của Artix Entertainment, LLC. SKADI Assistant không đóng gói hoặc chỉnh sửa tập tin máy chủ game.
- Các tên gọi mang tính tham khảo/lấy cảm hứng (ví dụ: Skadi / Seaborn từ Arknights) vẫn thuộc quyền sở hữu của các đơn vị tương ứng.

---

<a id="english"></a>
## English

### Ownership Notice
- Product: SKADI Assistant (Standalone Source Repository — applies to all versions from `v2.4.0` onward; current `v2.8.8`)
- Rights Holders: Wstratos & Nguyen Gia Bao (`© 2026 Wstratos & Nguyen Gia Bao. All rights reserved.`)
- Initial Official Release Date: `2026-12-27` (Tag `v2.4.0` at `https://github.com/WStratos1101/SKADI`)
- License: Proprietary, All Rights Reserved ([LICENSE](LICENSE) / [LICENSE-SKADI](LICENSE-SKADI)). NOT licensed under MIT or GPL-3.0.

### Partnership Model: MacSkua x SKADI Assistant
SKADI Assistant is an independent proprietary module owned exclusively by Wstratos & Nguyen Gia Bao, distributed in partnership with [MacSkua](https://github.com/WStratos1101/MacSkua) under the MacSkua x SKADI Assistant model:
- Official MacSkua releases (macOS Apple Silicon, macOS Intel, Windows, and local test builds) distribute SKADI Assistant as a standalone binary module at `Modules/SKADI/MacSkua.Skadi.dll` (or via independent official SKADI module updates) alongside `LICENSE-SKADI` and `COPYRIGHT-SKADI.md`.
- The public MIT-licensed MacSkua tree contains zero proprietary SKADI implementation and communicates only through thin bridge interfaces (`ISkadiHost` / `ISkadiModule`).
- Bundling or dynamically loading SKADI Assistant inside MacSkua does NOT place SKADI Assistant under the MIT License or GPL-3.0, and grants zero rights to copy, fork, modify, redistribute, or claim ownership over SKADI Assistant through MacSkua or its upstream licenses.
- SKADI Assistant runs strictly inside the `.NET` host layer and does not link into `MacSkuaPlayer` (GPL-3.0).

### Covered Components
- `src/MacSkua.Skadi.csproj`, `src/Directory.Build.props`, `src/Directory.Packages.props`: standalone module build configuration for `MacSkua.Skadi.dll`.
- `src/SkadiModuleEntry.cs`: single `ISkadiModule` entry point bridging to `ISkadiHost`.
- `src/Flash/RawTcpFlashUtil.cs`, `src/Flash/Engine/` (`AqwActionDispatcher.cs`, `AqwPacketReducer.cs`, `AqwStateStore.cs`), `src/Flash/Protocol/` (`AqwHttpClient.cs`, `AqwPacketCodec.cs`, `SmartFoxClient.cs`): Raw TCP SmartFoxServer transport, game state store, action dispatcher, combat, auras, cooldowns, and HTTP auth.
- `src/Models/SkadiSettings.cs`: configuration, preset, role, and Ultra settings schemas.
- `src/Services/`: `SkadiAssistEngine.cs`, `SkadiAuraSkillCatalog.cs`, `SkadiBankHelper.cs`, `SkadiLoadoutHelper.cs`, `SkadiUltraAllCoordinator.cs`, `SkadiUltraAssist.cs`, `SkadiUltraGearService.cs`, `SkadiUltraPotionService.cs`, `SkadiUltraPrepCoordinator.cs`, `SkadiUltraScrollService.cs`, `IUltraBossStrategy.cs`, `UltraBossStrategyCatalog.cs`, `UltraGramielStrategy.cs`, `UltraSpeakerStrategy.cs`.
- `src/Views/`: `RawTcpRunnerWindow.axaml(.cs)`, `RawTcpSlotItem.cs`, `UltraAllReplayDialog.axaml(.cs)`, `UltraPrepConfirmDialog.axaml(.cs)`.
- `src/Assets/skadi-icon.png` and `src/tools/`: SKADI Assistant UI icon asset and packaging/verification tools.
- `SKADI_GUIDE.md` and `docs/images/skadi/`: bilingual user guide and illustrated screenshots.

### Third-Party Intellectual Property
- AdventureQuest Worlds (AQW) and all associated game assets, servers, and trademarks belong to Artix Entertainment, LLC. SKADI Assistant does not bundle or modify game server files.
- Naming inspiration references (such as Skadi / Seaborn from Arknights) remain the property of their respective owners.
