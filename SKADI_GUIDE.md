<!--
  copyright: © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
  rights_holder: Wstratos & Nguyen Gia Bao
  scope: SKADI Assistant v2.5.0 User Guide (original IP)
-->

# Hướng dẫn sử dụng SKADI Assistant v2.5.0 (User Guide)

> [Tiếng Việt](#tiếng-việt) | [English](#english)

---

<a id="tiếng-việt"></a>
## Tiếng Việt

SKADI Assistant `v2.5.0` chạy dưới dạng mô-đun độc lập `MacSkua.Skadi.dll` đi kèm sẵn trong các bản phát hành chính thức của MacSkua (mô hình MacSkua x SKADI Assistant). Hệ thống hỗ trợ tối đa 7 tài khoản đồng hành qua Raw TCP (0% GPU).

### 1. Mở SKADI và thêm tài khoản
1. Mở tài khoản chính trên cửa sổ MacSkua (nếu cần điều khiển hoặc quan sát).
2. Bấm biểu tượng SKADI trên thanh công cụ (hoặc nhấn `Cmd + Shift + R`) để mở bảng điều khiển bên cạnh.
3. Chọn máy chủ (`Server`), sau đó chọn tài khoản từ danh sách (lấy từ `Manager`) và bấm `+ Add`.
   - Tài khoản đang mở trên cửa sổ MacSkua chính sẽ tự động được ẩn khỏi danh sách để tránh đăng nhập trùng.

### 2. Chế độ Bot (`.cs` / `.gbot`)
Dùng khi muốn cả đội chạy chung một kịch bản:
1. Chuyển thanh gạt trên cùng sang `Bot`.
2. Chọn file `.cs` hoặc `.gbot` trực tiếp trên SKADI, hoặc bấm `Load All` trên thanh công cụ chính của MacSkua để nạp chung cho cả cửa sổ chính lẫn SKADI.
3. Bấm `Start All` để khởi chạy đồng loạt; bấm `Stop All` để dừng toàn bộ.
   - Với file `.cs` có bảng cấu hình tùy chọn, cửa sổ chính sẽ hiện bảng chọn một lần và tự đồng bộ cho các tài khoản SKADI.
   - File `.gbot` chạy trực tiếp qua engine pure C# (không cần biên dịch Roslyn).

### 3. Chế độ Assistant (`Follow` / `Leech` / `Ultra`)
Dùng khi bạn tự điều khiển nhân vật chính (Leader) hoặc chạy đội hình boss Ultra:
1. Chuyển thanh gạt trên cùng sang `Assistant`.
2. Chọn tên đội trưởng ở mục `Leader` (có thể chọn nhanh tài khoản đang mở trên cửa sổ chính).
3. Chọn kiểu đồng hành:
   - `Follow`: tự đi theo đội trưởng sang map/cell và chủ động hỗ trợ đánh quái, hồi máu, dùng kỹ năng.
   - `Leech`: đi theo đội trưởng ở trạng thái an toàn, hạn chế can thiệp mục tiêu.
   - `Ultra`: kích hoạt lõi `SkadiUltraAssist` để phân vai, kiểm tra `Scroll of Enrage`, nhận quest và chạy đúng nhịp boss Ultra (mặc định `UltraSpeaker`).
4. Bấm `Start All` để bắt đầu.

#### Tùy chỉnh mở rộng (`See more`) và menu từng tài khoản
- Bấm `See more` để mở cài đặt nhanh (di chuyển theo đội trưởng, ngưỡng hồi máu, né đòn phản công, tự nhận/trả quest và lọc vật phẩm rơi).
- Bấm nút `...` (hoặc chuột phải) trên từng tài khoản trong danh sách để chỉnh vai trò (`Auto` / `DPS` / `Heal` / `Leech`) hoặc class riêng.

### 4. Cập nhật riêng mô-đun SKADI
MacSkua ưu tiên nạp `~/Library/Application Support/MacSkua/Modules/SKADI/MacSkua.Skadi.dll` trước bản đóng gói sẵn trong `MacSkua.app/Contents/MacOS/Modules/SKADI/`. Khi có bản vá SKADI mới, chỉ cần thay file DLL tại thư mục trên.

### 5. Lưu ý nhanh
- Không chạy đồng thời `Bot` và `Assistant` trên cùng một tài khoản; khi chạy `Start All` với script từ cửa sổ chính, chế độ `Assistant` sẽ tự tạm dừng an toàn.
- Khung `Log` phía dưới cho phép lọc xem toàn bộ đội hình (`All`) hoặc từng tài khoản riêng, đồng thời lưu log tại `~/Library/Application Support/MacSkua/raw_tcp_logs/`.

---

<a id="english"></a>
## English

SKADI Assistant `v2.5.0` ships as the independent binary module `MacSkua.Skadi.dll` bundled inside official MacSkua releases (MacSkua x SKADI Assistant). It runs up to 7 companion accounts over Raw TCP (0% GPU).

### 1. Opening SKADI & Adding Accounts
1. Log into your main account in the MacSkua window (if needed).
2. Click the SKADI icon on the toolbar (or press `Cmd + Shift + R`).
3. Pick your `Server`, select accounts from the picker (populated from `Manager`), and click `+ Add`.
   - Accounts currently open in the main MacSkua launcher are automatically excluded to prevent duplicate logins.

### 2. Bot Mode (`.cs` / `.gbot`)
Use this mode to run a shared script across your party:
1. Switch the top toggle to `Bot`.
2. Pick a `.cs` or `.gbot` file inside SKADI, or use `Load All` on the main MacSkua toolbar to load it across both the main tab and SKADI.
3. Click `Start All` to launch together and `Stop All` to halt the squad.
   - When a `.cs` script has configuration options, the main tab prompts once and shares saved choices with SKADI automatically.
   - `.gbot` scripts run directly via the pure C# engine without Roslyn compilation.

### 3. Assistant Mode (`Follow` / `Leech` / `Ultra`)
Use this mode when you play manually on a Leader account or run Ultra bosses:
1. Switch the top toggle to `Assistant`.
2. Select your `Leader` (active launcher accounts appear automatically).
3. Choose a preset:
   - `Follow`: follows the Leader across maps/cells and actively assists with combat, healing, and skills.
   - `Leech`: follows the Leader passively with minimal interference.
   - `Ultra`: activates `SkadiUltraAssist` for role assignment, `Scroll of Enrage` checks, quest handling, and timed Ultra boss mechanics (default `UltraSpeaker`).
4. Click `Start All` to begin.

#### Extra Options (`See more`) & Per-Account Controls
- Click `See more` to expand inline options (movement sync, heal threshold, anti-counter handling, quest sync, and drop filtering).
- Click `...` (or right-click) any account in the squad roster to assign an individual role (`Auto` / `DPS` / `Heal` / `Leech`) or preferred class.

### 4. Standalone Module Updates
MacSkua loads `~/Library/Application Support/MacSkua/Modules/SKADI/MacSkua.Skadi.dll` before the bundled copy at `MacSkua.app/Contents/MacOS/Modules/SKADI/`. Placing a newer DLL in Application Support updates SKADI without replacing the full app bundle.

### 5. Quick Notes
- `Bot` and `Assistant` are mutually exclusive to prevent control conflicts; launching a script from the main window automatically pauses `Assistant` until the script finishes.
- The bottom `Log` panel supports filtering by account or viewing the whole squad, with local logs saved under `~/Library/Application Support/MacSkua/raw_tcp_logs/`.

---

© 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
