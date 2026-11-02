# Plan TB — Giao diện tuỳ chỉnh hành vi xe máy / ô tô (traffic Chùa Bộc)

## Context
Yêu cầu: "một giao diện trong Unity có thể tuỳ chỉnh hành vi của xe máy / ô tô ở mức đơn giản", gắn vào traffic
Chùa Bộc đã có. Yêu cầu gốc còn mơ hồ; spec `system_specifications (1).md` là dự án riêng của người khác, chỉ lấy
ý tưởng hợp lý, **không** làm GOAP / Brain Selector / roadmap 7 bước.
Sau khi duyệt, plan được lưu vào `docs/plan-traffic-behaviour-ui.md` (thư mục `docs/` mới).

Lấy từ spec:
- Khái niệm **State** để hiển thị cho từng xe: speed, obstacleAhead, distanceToObstacle, lane, đang chờ ngã tư…
- Hằng số dạng SAFE_DISTANCE / CRUISE_SPEED → thành tham số chỉnh được theo loại xe.
- Ý "hành vi khác nhau theo loại xe" → mỗi loại (xe máy / ô tô) một profile riêng.
Không lấy: GOAP, 2 brain + selector, rule editor tổng quát, ChangeLane rời rạc (xe máy ở đây dùng lệch ngang
trong làn, không có làn rời rạc), đèn giao thông (để tuỳ chọn sau).

Hiện trạng: `Unity/Assets/Hanoi/Runtime/TrafficSystem.cs` chạy toàn bộ xe bằng IDM với hằng số cứng
(`A, B, T, S0, BikeMax, CarMax, LatGap, CarLatGap`, khoảng factor 0.65–1 / 0.75–1, `waitLimit`, trọng số đi thẳng
4:1 trong `Weight`), cùng `targetCount`, `carShare`, `spawnInterval`. Scene `Assets/Hanoi/FlyoverTest/Traffic.unity`
do `Editor/TrafficBuilder.cs` dựng; test batch `TrafficBuilder.RunBatch / RunSeeds / RunStress`.

## Cách làm

### TB1 — Profile theo loại xe + cửa sổ chỉnh (cốt lõi)
- `Runtime/TrafficProfile.cs`: `[Serializable] class TrafficProfile` cho 1 loại xe:
  tốc độ tối đa (km/h), độ chênh tốc độ giữa các xe (factor min–max), gia tốc, phanh êm, khoảng cách thời gian
  (headway T), khoảng cách tối thiểu khi dừng (S0), khoảng cách ngang để đi song song, kiên nhẫn ở ngã tư
  (giây chờ trước khi chen), ưu tiên đi thẳng vs rẽ, tốc độ dạt ngang.
  Giá trị mặc định = đúng hằng số hiện tại → kết quả test không đổi.
- `TrafficSystem`: thay hằng số bằng `moto` / `car` profile; `Veh` giữ tham chiếu profile; `Lead` nhận A/B/T/S0 của
  xe đang tính. Đổi profile lúc Play có hiệu lực ngay (tốc độ/factor đã random giữ nguyên, xe spawn sau dùng giá trị mới).
- `Runtime/TrafficPreset.cs` (ScriptableObject): moto + car profile + mật độ (targetCount, carShare, spawnInterval).
  3 preset do `TrafficBuilder` tạo ở `Assets/Hanoi/Traffic/Presets/`: **Bình thường** (= hiện tại), **Thong thả**
  (chậm, giãn cách rộng, ít xe), **Giờ cao điểm** (đông, bám sát, chen ngã tư nhanh).
- `Editor/TrafficBehaviourWindow.cs` — menu `Hanoi/Flyover Test/Traffic/Behaviour`: tự tìm `TrafficSystem` trong
  scene; 2 tab Xe máy / Ô tô với slider có nhãn tiếng Việt + tooltip; khối Mật độ; chọn preset / Lưu thành preset /
  Reset mặc định; dùng được cả Edit lẫn Play (Play = chỉnh trực tiếp); dòng thống kê sống từ `TrafficSystem.Summary()`
  (tốc độ TB, số xe, chờ lâu nhất, va chạm).
- Thay đổi trong Play bị Unity bỏ khi thoát Play → nút "Giữ thay đổi" ghi lại vào component / preset.

### TB2 — Xem trạng thái từng xe (State kiểu spec)
- Trong cửa sổ: nút "Chọn xe" + click trong Scene/Game view chọn xe gần tia chuột nhất; camera Scene bám theo.
- Hiện State: loại xe, tốc độ / tốc độ mong muốn, có vật cản phía trước + khoảng cách + vận tốc xe trước,
  lane / link hiện tại, lệch ngang, đang bị chặn ở ngã tư + thời gian chờ, đã chen (forced).
  Cần `TrafficSystem` mở một API đọc chỉ-đọc (`VehicleInfo GetInfo(int)` + lưu leader gần nhất trong `Accel`).
- Gizmo: tô màu xe đang chọn, vẽ đường tới xe phía trước.

### TB3 (tuỳ chọn, hỏi lại sau TB2) — thêm hành vi
- Xe máy "lạng lách": khi bị xe chậm chặn, dạt ngang sang khoảng trống trong làn để vượt (thanh trượt 0 → 1).
- Đèn giao thông đơn giản ở ngã tư lớn + tỷ lệ vượt đèn đỏ. Không cần model: cột + 3 bóng dựng từ primitive Unity.

## File
- Sửa: `Unity/Assets/Hanoi/Runtime/TrafficSystem.cs`, `Unity/Assets/Hanoi/Editor/TrafficBuilder.cs` (tạo preset,
  gán preset mặc định khi dựng scene).
- Mới: `Runtime/TrafficProfile.cs`, `Runtime/TrafficPreset.cs`, `Editor/TrafficBehaviourWindow.cs`,
  `Assets/Hanoi/Traffic/Presets/*.asset`, `docs/plan-traffic-behaviour-ui.md`.
- Dùng lại: `TrafficSystem.Summary / StuckCount / FindVehicleNear`, `CityTarget.With(CityTarget.FlyoverTest, …)`.

## Kiểm tra
- Preset "Bình thường": `TrafficBuilder.RunSeeds` cho số liệu như trước (0 va chạm, stuck 0) → refactor không đổi hành vi.
- "Thong thả" và "Giờ cao điểm": tốc độ TB / số xe thay đổi đúng hướng, vẫn 0 va chạm, không kẹt.
- Batch cần đóng Editor (`Unity.exe -batchmode -executeMethod TrafficBuilder.RunBatch`), hoặc qua Unity MCP (hiện
  chưa kết nối — cần Start Server + Connect trong Window > MCP For Unity).
- Shot `Unity_logs/shots/tb1_*.png` (cửa sổ + traffic mỗi preset); người dùng mở scene Traffic, Play, kéo slider.

## Trạng thái

### TB1 — xong (2026-11-02), chờ review
Khác với plan ban đầu:
- Thêm tham số `limitFactor` ("Hệ số giới hạn làn"): làn đường có giới hạn riêng 30–60 km/h, nên nếu chỉ có "Tốc độ tối đa" thì kéo slider cao lên gần như không có tác dụng trên đường nhỏ.
- Mọi slider có hiệu lực ngay với cả xe đang chạy, kể cả "Chênh lệch giữa các xe".
- Preset "Giờ cao điểm" dùng 40 xe, không phải 60 như dự kiến (xem giới hạn bên dưới).

Kết quả đo (`TrafficBuilder.RunPresets`, 12 seed, mỗi seed 120 s):

| Preset | Xe đang chạy | Tốc độ TB | Seed có va chạm | Frame va chạm (tổng) |
|---|---|---|---|---|
| Bình thường | 29–36 | 24–27 km/h | 0/12 | 0 |
| Thong thả | 15–20 | 20–23 km/h | 0/12 | 0 |
| Giờ cao điểm | 40 | 23–24 km/h | 3/12 | 14 |

- Preset "Bình thường": 6 seed của `RunSeeds` trùng từng dòng với số liệu trước khi refactor.
- Thay đổi lúc đang chạy: đặt tốc độ tối đa 20 km/h thì tốc độ trung bình giảm từ 24,4 xuống 15,6 km/h sau 20 s.
- Cửa sổ chạy thật trong Editor (`TrafficBehaviourCheck.Run`): áp preset, Play, đổi giá trị, giữ sau khi thoát Play; không có lỗi GUI.

Giới hạn còn lại:
- **Chưa đạt tiêu chí 0 va chạm ở "Giờ cao điểm".** Khi đông, xe thỉnh thoảng chạm nhau ở chỗ nhập làn và khi chen ngã tư. Với profile mặc định, chỉ cần tăng mật độ lên 45–60 xe là đã có va chạm (6 seed: 16–149 frame), nên nguyên nhân chính là giới hạn của mô hình traffic chứ không phải thông số hành vi. Số liệu dao động mạnh giữa các seed vì đây là sự cố hiếm. Cửa sổ hiện cảnh báo khi đặt trên 40 xe.
- Ở mức trên, sửa triệt để cần đổi mô hình (đèn tín hiệu, mô hình đi ngang cho xe máy), ngoài phạm vi TB1.
- Thao tác kéo slider bằng chuột và các nút chưa được bấm thật; bài kiểm tra ghi giá trị qua `SerializedObject`, cùng đường với slider.

Cách dùng: menu `Hanoi/Flyover Test/Traffic/Open City + Flyover + Traffic`, rồi `Hanoi/Flyover Test/Traffic/Behaviour`, rồi bấm Play.
