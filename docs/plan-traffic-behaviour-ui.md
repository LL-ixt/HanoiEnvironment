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

### TB2 — code xong (2026-11-03), CHƯA chạy thử
Đã làm:
- `TrafficSystem`: `Lead()` không còn static, nhớ ràng buộc chặt nhất của xe (xe phía trước / khúc cua, làn chậm / vạch dừng ngã tư) cùng khoảng cách và vận tốc; công thức IDM không đổi nên số liệu `RunSeeds` phải trùng như cũ. Thêm `VehicleInfo`, `GetInfo(int, out VehicleInfo)`, `PickVehicle(Ray, radius)`, `generation`.
- Cửa sổ Behaviour (khi Play): khối "Xem trạng thái từng xe" — nút Chọn xe (bấm vào xe trong Scene view, Esc huỷ), Bỏ chọn, tuỳ chọn camera Scene bám theo; hiện loại xe, trạng thái (chạy tự do / bám xe / chờ ngã tư / chen / đang qua ngã tư), tốc độ so với tốc độ muốn, vật cản phía trước + khoảng cách, làn / lệch ngang / cầu vượt, thời gian chờ.
- Scene view: vòng vàng + cột + nhãn km/h quanh xe chọn; đường nối tới vật cản (đỏ = xe, cam = vạch dừng, xanh = cua/làn chậm).

Khác plan: chưa chọn xe bằng click trong Game view (chỉ Scene view); xe chỉ được tô bằng gizmo, không đổi material.
Chưa kiểm: Editor đang mở nên không chạy batch được, UnityMCP chưa kết nối — chưa biên dịch, chưa chạy `RunSeeds` đối chiếu, chưa bấm thử trong Play.

### TB2 — đã chạy thử qua MCP (2026-11-03)
Compile sạch; trong Play `GetInfo` / `PickVehicle` / `Pick` hoạt động, người dùng đã click chọn xe được. Camera Scene bám xe nay lướt theo (lerp ~0,25 s) thay vì dính cứng vì nhịp Editor lệch nhịp xe. Chưa chạy `RunSeeds` đối chiếu (Editor đang mở).

### TB3a — đèn giao thông (model + LOD + component), 2026-11-04, chờ review
Model: "City Traffic Light" (ghhhpoka, CC-BY 4.0; credit trong Export/Signals/CREDIT.txt và Assets/Hanoi/Signals/CREDIT.txt) — 1 cột 5,8 m, đầu 3 đèn cho xe + đầu 2 đèn cho người đi bộ.
- `Blender/scripts/build_signal.py` (`blender -b --python ... -- --build`): scale 0,25, đặt gốc ở chân cột, đầu xe hướng +Z Unity; **model gốc xanh ở trên, đã hoán vị đĩa đèn để ĐỎ Ở TRÊN theo chuẩn VN**; gộp mỗi LOD thành 1 mesh 7 slot (SIG_Body, Grey, VR, VY, VG, PR, PG, theo đúng thứ tự — FBX xếp slot theo lần dùng đầu); LOD0/1/2 = 6094 / 2210 / 816 tris (gốc 12.1k). → `Export/Signals/FBX/SM_TrafficLight.fbx`, `signals.json`; file `Blender/HanoiSignal.blend`; preview `Blender/previews/signal_s1_*.png`.
- `Runtime/TrafficSignal.cs`: bật đèn bằng cách đổi material của slot (bật = emissive, tắt = tối), chung cho cả 3 LOD; `SetState(Light, walk)` cho bộ điều khiển ngã tư sau này, hoặc `auto` chạy chu kỳ xanh 20 s – vàng 3 s – đỏ 23 s (đi bộ sau 2 s đỏ), có `offset`. Kiểm: chuỗi G→Y→R→RW→G đúng.
- `Editor/HanoiSignals.cs`: menu `Hanoi/Signals/Import Signal` (material URP/Lit, prefab `Assets/Hanoi/Signals/Prefabs/SM_TrafficLight.prefab` + LODGroup 0.08/0.025/0.008/0.004), `Gallery Shots` (scene tạm cộng thêm, xa thành phố) → `Unity_logs/shots/sig_s2_*.png`.
Chưa làm: đặt cột ở ngã tư (cần chọn ngã tư nào, hướng, vị trí vỉa hè), xe dừng đèn đỏ + tỷ lệ vượt đèn đỏ, bộ điều khiển pha cho cả ngã tư.

### TB3b — đèn ngoài đường + xe dừng đèn đỏ, 2026-11-04, chờ review
OSM chỉ cho biết chỗ nào có đèn (`highway=traffic_signals`, `crossing=traffic_signals`), không có cột, pha hay chu kỳ; phần còn lại theo quy tắc chung trong `Map/pipeline/signals.py`:
- Điểm đèn cách nhau < 45 m = 1 ngã tư; các nút giao trong 30 m quanh tâm là ngã tư đó (ngã tư đường đôi gồm nhiều nút OSM). Điểm đèn không có ngã tư gần: gắn flag `signal_no_junction`, không dựng.
- Mỗi nhánh đi vào có 1 cột và 1 vạch dừng; vạch dừng cách điểm băng đường OSM 3 m nếu điểm đó nằm trên làn, không thì ở cuối làn. Làn bên trong ngã tư không có đèn.
- Chia 2 pha theo hướng: các nhánh cùng trục với nhánh rộng nhất = pha 1, còn lại = pha 2.
- Cột đặt trên vỉa hè bên phải xe, tránh cây, xe đỗ, biển, gầm cầu vượt; không có chỗ thì flag `signal_no_pole` (xe vẫn dừng, không có cột).
- Kết quả Chùa Bộc: 6 điểm đèn trong map → 1 ngã tư, 4 nhánh (Chùa Bộc, Phạm Ngọc Thạch: vạch từ OSM; Tôn Thất Tùng, Đông Tác: cuối làn), 4 cột. Hình `Map/out_flyover/report_signals_0.png`, `signals.geojson`.
- Thử trên Thanh Xuân để chắc pipeline không vỡ: 12 ngã tư, 34 nhánh, 30 cột, 5 + 4 flag. Chưa dựng trong Unity và chưa ai xem hình.

Unity: `TrafficSystem` giữ đồng hồ đèn (`LightOf`), xe tuân theo đồng hồ này, các cột chỉ hiển thị. Đèn vàng / đỏ: xe đủ xa thì dừng trước vạch, quá gần thì đi tiếp; xe đang chờ đèn đỏ trả lại phần ngã tư đã giữ chỗ; "chen ngã tư" không bao giờ vượt đèn đỏ, và ở ngã tư có đèn thời gian chờ trước khi chen được cộng thêm một chu kỳ. Cửa sổ Behaviour có thêm khối "Đèn giao thông" (bật/tắt, xanh, vàng, đỏ cả hai pha, tỷ lệ vượt đèn đỏ), lưu trong preset; xem xe từng chiếc có trạng thái "Dừng đèn đỏ". Menu `Hanoi/Flyover Test/Traffic/Update Lanes + Signals` nạp lại làn + cột vào scene đang mở, giữ nguyên pool và giá trị hành vi.

Sửa thêm: `traffic.py` duyệt nút theo thứ tự cố định (trước đó mã nhánh đổi giữa các lần chạy, `city.json` không tái lập được). Vì vậy và vì có đèn, số liệu `RunSeeds` không còn so được với trước.

Kết quả đo (40 xe, 12 seed, mỗi seed 120 s, chạy trong Play qua MCP):

| | Khung hình chạm | Seed có chạm | Qua vạch lúc đỏ | Tốc độ TB | Kẹt |
|---|---|---|---|---|---|
| Đèn bật | 14 | 2/12 | 4 | 23,0 km/h | 0 |
| Đèn tắt | 0 | 0/12 | 0 | 25,7 km/h | 0 |
| Vượt đỏ 30 % | 14 | 2/12 | 75 | 23,9 km/h | 0 |

- 4 lần qua vạch lúc đỏ khi đèn bật đều ở giây đầu (t < 1 s): xe được đặt sẵn sát vạch lúc khởi tạo. Sau đó không xe nào vượt.
- Xe dừng cách vạch 1,00–1,15 m (đúng khoảng cách khi dừng của profile).
- **Chưa đạt 0 va chạm khi bật đèn.** Seed 3: 2 xe máy sượt nhau ở ~0,55 m khi một xe đang chờ trong lòng ngã tư. Seed 5: 2 xe chạm ở chỗ nhập làn cách xa ngã tư có đèn (link 205/203); xe không kịp dừng ở đó cũng xảy ra khi tắt đèn, nhưng lúc tắt đèn không chạm. Chưa sửa.

Giới hạn: chưa có đèn riêng cho rẽ trái nên xe rẽ trái chờ dòng đối diện hết; pha do hình học suy ra, không phải pha thật của ngã tư; preset chưa có giá trị đèn riêng (dùng mặc định); `RunPresets` / `RunSeeds` chưa chạy lại; chưa bấm thử slider đèn bằng chuột.
