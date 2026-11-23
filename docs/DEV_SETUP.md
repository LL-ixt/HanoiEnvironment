# Hướng dẫn cho dev

Tài liệu cho người sửa hoặc mở rộng project. Cách cài đặt và cách dùng cơ bản xem [README](../README.md).

## 1. Môi trường dev

| Thứ | Giá trị |
|---|---|
| Unity | 6000.4.8f1, URP 17.4, gói `com.unity.splines`, `com.unity.inputsystem` (xem `Unity/Packages/manifest.json`) |
| Python | 3.10+ với `shapely>=2.1`, `numpy`, `matplotlib` (`Map/requirements.txt`). Các script texture trong `Blender/scripts` cần thêm `Pillow` |
| Blender | 5.2 LTS, chỉ cần khi sửa mô hình. Script nhân vật cần extension **MPFB** |
| IDE | Rider hoặc Visual Studio / VS Code (Unity sinh `*.csproj`, đã có trong `.gitignore`) |

Repo không dùng Git LFS. File `.blend` lớn nhất khoảng 50 MB. Lịch sử đầy đủ của repo khoảng 1,8 GB, nên nếu không cần lịch sử thì clone với `--depth 1`. Nhánh `release` là bản gọn cho các nhóm. Nhánh `traffic-chaos` còn map chính Thanh Xuân, metro, khu Chùa Bộc và các công cụ đo đạc traffic (ChaosCheck, ScaleBench…).

## 2. Kiến trúc

```
.osm ─► Map/osm_pipeline.py ─► Map/out_<khu>/city.json ─► Unity Editor (CityGenerator)
                                                            ├─ CityPlacer    chunk scenes: nhà, mặt đất, cây, xe đỗ, props
                                                            ├─ ChunkBuilder  HLOD (mesh nhìn xa mỗi chunk)
                                                            ├─ FlyoverBuilder cầu vượt (Flyovers.unity)
                                                            └─ TrafficBuilder Traffic.unity (làn, đèn, pool xe)
                                                                 └─ Runtime: TrafficSystem chạy khi Play
```

### 2.1 Pipeline Python (`Map/`)
`osm_pipeline.py` chỉ gọi các bước theo thứ tự. Mỗi bước nằm trong `Map/pipeline/`:

| Module | Việc |
|---|---|
| `config` | Hằng số dùng chung: đường dẫn, bảng bề rộng vỉa hè, mặt cắt bó vỉa |
| `osm` | Đọc OSM, phép chiếu sang mét, hàm hình học, file overrides |
| `roads` | Mặt đường từ tim đường + bảng bề rộng, vỉa hè, bo góc, bó vỉa |
| `flyover` | Cầu vượt: mặt bằng lấy từ OSM, trắc dọc và trụ theo quy tắc thiết kế |
| `metro` | Hành lang đường sắt trên cao, nếu OSM có |
| `buildings` | Nhà lớn, chia lô nhà ống dọc mặt phố, kiểm tra chồng lấn |
| `trees`, `motos`, `props` | Cây đường phố, xe máy đỗ, cột điện / biển NGÕ / xe rác |
| `traffic` | Làn xe (`lanes`), nhánh nối trong ngã tư (`link`), xung đột giữa các nhánh, nút (`nodes`) |
| `signals` | Ngã tư có đèn, vạch dừng, pha, vị trí cột |
| `chunks` | Cắt lưới tam giác mặt đất theo chunk 200 m |
| `report` | GeoJSON + ảnh kiểm tra |

Gọi trực tiếp, không qua Unity:
```bash
python Map/osm_pipeline.py <file.osm> --out Map/out_<khu> [--scenario Map/scenarios/<khu>.json] [--poly-buildings] [--no-trees] [--no-motos] [--no-props]
```

Quy ước của `city.json`:
- đơn vị mét, `x` hướng đông, `y` hướng bắc, gốc toạ độ = tâm bounds của file OSM;
- trong Unity: `x` → `x`, `y` → `z`.

Các khối chính trong `city.json`:

| Khối | Nội dung |
|---|---|
| `street` | Mặt cắt đường |
| `roads` | Tim đường |
| `buildings` | Nhà lớn |
| `lots` | Lô nhà ống |
| `flyovers` | Cầu vượt |
| `traffic` | Làn xe, xung đột, nút |
| `signals` | Đèn giao thông |
| `chunks` | Lưới tam giác mặt đất, cây, xe đỗ, props theo từng chunk |

`osm_pipeline.py` có chú thích đầy đủ cho từng khối.

OSM chỉ được dùng làm gợi ý: hình nhà lấy từ thư viện biến thể, đường dựng lại từ tim đường. Sửa tay qua `Map/overrides.geojson` (phần đầu `osm_pipeline.py` mô tả các `op`). Tuỳ chọn riêng từng khu nằm ở `Map/scenarios/<khu>.json` (ví dụ: `sample.json`).

### 2.2 Unity Editor (`Unity/Assets/Hanoi/Editor/`)

| File | Vai trò |
|---|---|
| `CityGenerator.cs` | Cửa sổ *Tạo môi trường từ OSM*: chạy Python, gọi các builder, danh sách khu, batch `RunBatch` |
| `CityTarget.cs` | Khu đang dựng (`CityTarget.With(CityTarget.Area(slug), ...)`): thư mục, tiền tố tên chunk, đường dẫn `city.json` |
| `CityPlacer.cs` (+ `StreetBuilder`, `PolyBuilding`, `PlacedBuilding*`, `CityPlacement`) | Đặt nhà ống (`TubeHousePicker`), nhà lớn, mặt đất, bó vỉa, cây, xe đỗ, props vào chunk scene; giữ nhà đã khoá hoặc sửa tay |
| `ChunkBuilder.cs` | HLOD: gộp LOD cuối của mọi nhà + mặt đất thành một mesh mỗi chunk, ghi seed màu của từng nhà vào UV2 |
| `FlyoverBuilder.cs` | Dựng mesh cầu vượt |
| `TrafficBuilder.cs` | `Traffic.unity`: `LoadNet` (city.json → `TrafficNet`), pool xe, cột đèn, preset hành vi, `SmokeTestInTarget`, `ShotsInTarget` |
| `TrafficBehaviourWindow.cs` | Cửa sổ *Hành vi xe* |
| `TrafficPlannerWindow.cs`, `TrafficPlannerPeople.cs`, `TrafficRosterTools.cs` | Cửa sổ *Lộ trình người*: vẽ tuyến, danh sách người, bộ sinh test |
| `TrafficLiveHud.cs` | HUD trong Scene view khi Play: đồng hồ, lưu lượng qua nút, thẻ người lái |
| `MapTags.cs` | Gắn Unity Tag theo loại object (xem `docs/map-objects-tags.md`) |
| `Hanoi{Setup,Library,Trees,Motos,Riders,Cars,Props,Signals}.cs` | Import FBX/texture từ `Export/` thành prefab + material (menu `Hanoi/Dev/Import/*`) |
| `HanoiLighting.cs` | Bầu trời HDRI, nắng, sương, hậu kỳ |

### 2.3 Runtime (`Unity/Assets/Hanoi/Runtime/`)

| File | Vai trò |
|---|---|
| `TrafficNet.cs` | Dữ liệu làn: điểm, độ dài, nhánh kế tiếp, xung đột, đèn |
| `TrafficSystem.cs` | Mô phỏng: IDM theo làn, giữ chỗ trong ngã tư, đèn, đường mở (đi ngang qua mọi làn cùng chiều), lách vào khe, độ bạo dạn từng người, tự đổi đường khi kẹt. Chạy theo bước 50 ms, không dùng vật lý |
| `TrafficRoster.cs`, `TrafficRouter.cs` | Danh sách người (giờ đi, các chặng, tuyến), tìm đường trên mạng làn |
| `TrafficProfile.cs`, `TrafficPreset.cs` | Tham số lái theo loại xe; preset trong `Assets/Hanoi/Traffic/Presets` |
| `MotoRig.cs`, `CarRig.cs` | Tư thế xe: bánh quay, đánh lái, nghiêng, tay người lái theo ghi-đông (VAT), chân chống khi dừng |
| `TrafficSignal.cs` | Đèn trên cột |
| `CityChunks.cs`, `ChunkStreamer.cs`, `FlyCamera.cs` | Danh sách chunk + HLOD; khi Play nạp/huỷ chunk theo khoảng cách camera; camera bay tự do |
| `BuildingVariant.cs`, `TubeHousePicker.cs` | Dữ liệu biến thể nhà, luật chọn nhà ống trong một dãy |

### 2.4 Shader
`Assets/Hanoi/Shaders`: các shader viết tay cho URP gồm `Hanoi/Building`, `Window`, `Vehicle`, `Foliage`…

Quy ước:
- tương thích SRP Batcher, GPU Resident Drawer và LOD cross-fade;
- **không dùng MaterialPropertyBlock**: màu từng nhà lấy theo hash vị trí; trong HLOD lấy từ UV2.

## 3. Lệnh batch

Unity phải **đóng** trước khi chạy batch, vì project bị khoá khi Editor đang mở. Dùng `Start-Process -Wait` trong PowerShell, nếu gọi `&` thì lệnh trả về ngay mà không chờ Unity chạy xong.

```powershell
$u = "C:\Program Files\Unity\Hub\Editor\6000.4.8f1\Editor\Unity.exe"
# Cả chuỗi OSM -> môi trường, kèm kiểm tra 120 s (exit 1 nếu lỗi hoặc không có xe nào xuất phát)
Start-Process $u -Wait -ArgumentList '-batchmode','-quit','-projectPath','Unity','-executeMethod','CityGenerator.RunBatch',
  '-osm','D:\data\khu.osm','-area','khu_thu','-poly','-shots','-logFile','Unity_logs\gen.log'
```

| Tham số của `CityGenerator.RunBatch` | Ý nghĩa |
|---|---|
| `-osm <file>` | Chạy cả pipeline Python. Bỏ tham số này thì chỉ chạy nửa Unity trên `Map/out_<area>/city.json` có sẵn |
| `-area <tên>` | Tên khu, mặc định lấy theo tên file |
| `-python <exe>` | Python cần dùng, mặc định `python` |
| `-scenario <file>` | Mặc định `Map/scenarios/<area>.json` nếu có |
| `-poly` | Nhà lớn theo hình OSM |
| `-notraffic` | Bỏ bước xe cộ |
| `-shots` | Ảnh kiểm tra `Unity_logs/shots/gen_<area>_*.png` |

Các batch khác:

| Lệnh | Việc |
|---|---|
| `-executeMethod MapTags.RunBatch [-area <tên>]` | Gắn lại tag cho các khu |
| `-executeMethod HanoiLibrary.RunBatch`, `HanoiTrees.RunBatch`, `HanoiMotos.RunBatch`, `HanoiRiders.RunBatch`, `HanoiCars.RunBatch`, `HanoiProps.RunBatch`, `HanoiSignals.RunBatch`, `HanoiSetup.RunBatch` | Import lại tài nguyên từ `Export/` (giống các menu `Hanoi/Dev/Import/*`) |

Kiểm tra biên dịch khi Editor đang mở: Unity tự biên dịch khi file `.cs` thay đổi, xem tab Console. Muốn kiểm tra ngoài Editor thì dùng bất kỳ lệnh batch nào ở trên: lỗi `error CS` nằm trong file log.

## 4. Sửa mô hình (Blender → Export → Unity)

1. Sửa bằng script trong `Blender/scripts`. Đầu mỗi script có docstring ghi cách chạy. Nên chạy nền bằng `blender -b ...` để không đụng vào phiên Blender đang mở.
2. Script xuất FBX và JSON vào `Export/<loại>/`.
3. Trong Unity chạy menu `Hanoi/Dev/Import/<loại>` (hoặc batch tương ứng ở mục 3). Prefab và material trong `Assets/Hanoi/...` được dựng lại.
4. Dựng lại khu (nút **Tạo môi trường**, chọn **Giữ**) để nhà, cây, xe mới xuất hiện trên bản đồ.

| Tài nguyên | Script chính | Xuất ra | Import |
|---|---|---|---|
| Thư viện nhà ống + tháp | `build_library.py` (`hanoi_kit`, `tube_generator`, `hanoi_tower`) | `Export/Library` | `Dev/Import/Library` |
| Kit nhà + trim sheet | `hanoi_house.py`, `build_trim_texture.py` | `Export/FBX`, `Export/Textures` | `Dev/Import/Kit + Materials` |
| Cây | `build_manual_trees.py` (từ `ManualSculptedTree.blend`) | `Export/Trees` | `Dev/Import/Trees` |
| Xe máy SH | `build_moto.py` (`-- --build`, `-- --export`) | `Export/Vehicles` | `Dev/Import/Motos` |
| Người lái | `build_rider.py`, rồi `bake_rider_vat.py -- --bake` | `Export/Vehicles` (+ `VAT/`) | `Dev/Import/Riders` |
| Ô tô | `build_car.py` | `Export/Vehicles` | `Dev/Import/Cars` |
| Cột điện, biển NGÕ, xe rác | `build_props_texture.py`, `build_props.py`, `build_cart.py` | `Export/Props` | `Dev/Import/Props` |
| Đèn giao thông | `build_signal.py` | `Export/Signals` | `Dev/Import/Signal` |
| Texture mặt đất | `tint_asphalt.py`, `build_ground_textures.py` | `Export/Textures/Ground` | (CityPlacer đọc khi dựng) |

Lưu ý:
- `build_moto.py` export lại cả `vehicles.json`. Sau khi đổi xe máy thì chạy lại `bake_rider_vat.py` rồi import lại Riders.
- Script nào từ chối lưu khi Blender đang mở file khác là cố ý, để tránh lưu đè lên file đang mở.

## 5. Mở rộng thường gặp

- **Thêm một loại props mới:**
  1. Thêm mô hình trong `Blender/scripts/hanoi_props.py` và `build_props.py`.
  2. Thêm id vào `HanoiProps.Ids`.
  3. Thêm luật đặt trong `Map/pipeline/props.py`; mã `kind` phải trùng với index trong `Ids`.
- **Thay đổi luật lái:** chỉnh `TrafficSystem.cs`. Tham số người dùng chỉnh được nằm trong `TrafficProfile`, kèm slider trong `TrafficBehaviourWindow`. Muốn kiểm tra nhanh thì dùng `CityGenerator.RunBatch` (có kiểm tra 120 s), hoặc `TrafficBuilder.SmokeTestInTarget` trong `CityTarget.With(...)`.
- **Bề rộng đường, số làn:** bảng bề rộng ở `Map/pipeline/config.py` / `roads.py`; sửa riêng từng đường bằng `road_width` trong scenario hoặc `op: road` trong overrides.
- **Thêm object cận cảnh** (biển hiệu, đồ trước nhà…): đặt vào các root `*Manual` hoặc một root riêng trong chunk scene, để lần dựng lại sau không xoá mất. Xem `docs/map-objects-tags.md`.

## 6. Những điều cần biết

- `CityTarget.Current` chỉ hợp lệ bên trong `CityTarget.With(...)`. Gọi ngoài sẽ ném lỗi rõ ràng, và đây là chủ ý.
- `CityPlacer` và `FlyoverBuilder` ghi lại `M_Sidewalk`, `M_Asphalt`, `M_FlyRail` mỗi lần dựng. Git thường chỉ thấy khác ký tự xuống dòng.
- Mở scene ở chế độ Single sẽ làm Unity bỏ các asset không còn ai tham chiếu. Builder nạp lại prefab và material theo đường dẫn cho từng chunk, nên đừng giữ tham chiếu qua nhiều lần mở scene.
- Đừng chạy mô phỏng thử (`SmokeTestInTarget`, `Simulate`) trong lúc Editor đang Play: nó sẽ reset trạng thái của phiên Play đó.
- Chụp ảnh ở batch cần `EditorSettings.asyncShaderCompilation = false` (`ShotsInTarget` đã đặt sẵn).
