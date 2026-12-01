# Môi trường giao thông Hà Nội từ OpenStreetMap

Project Unity dựng **môi trường giao thông 3D** từ một file `.osm` bất kỳ: đường, vỉa hè, nhà ống, nhà lớn, cây, cột điện, cầu vượt, đèn giao thông và **xe máy / ô tô chạy trên đường**. Project có sẵn một **bản đồ mẫu** đã có xe và lộ trình người, mở ra là chạy được.

```
file .osm ──► pipeline Python (Map/) ──► city.json ──► Unity: nhà + mặt đất + HLOD + cầu vượt + xe cộ + đèn ──► bấm Play
```

- Hướng dẫn cho người dùng: tài liệu này.
- Hướng dẫn cho dev (kiến trúc, batch, sửa mô hình Blender): [docs/DEV_SETUP.md](docs/DEV_SETUP.md).
- Cửa sổ chỉnh hành vi xe: [docs/traffic-behaviour-ui.md](docs/traffic-behaviour-ui.md).
- Tag của các object trong bản đồ (để sinh thêm object cận cảnh): [docs/map-objects-tags.md](docs/map-objects-tags.md).

---

## 1. Cần cài gì

| Phần mềm | Phiên bản | Ghi chú |
|---|---|---|
| Unity Hub + **Unity 6000.4.8f1** | đúng bản này | Render pipeline URP có sẵn trong project. Khi cài chỉ cần module *Windows Build Support* mặc định. |
| **Python** | 3.10 trở lên (đã thử 3.12) | Dùng cho pipeline OSM. Nhớ tick *Add python.exe to PATH* khi cài. |
| Thư viện Python | xem `Map/requirements.txt` | `shapely`, `numpy`, `matplotlib` |
| Git | bản bất kỳ | Để clone project. |
| Blender 5.2 | *không bắt buộc* | Chỉ cần khi sửa mô hình nhà, xe, cây… (xem DEV_SETUP). |

Máy đã thử: Windows 11, RTX 4060 laptop. Project dùng shader viết tay cho URP và chạy trên PC.

## 2. Cài đặt

```bash
# 1. Clone nhánh release (--depth 1: bỏ lịch sử cũ, tải nhanh hơn nhiều)
git clone --depth 1 -b release https://github.com/LL-ixt/BuildingGenerate.git
cd BuildingGenerate

# 2. Thư viện Python
python -m pip install -r Map/requirements.txt
```

> Nên clone vào **đường dẫn ngắn**, ví dụ `D:\BuildingGenerate`. Windows giới hạn đường dẫn ở 260 ký tự; nếu thư mục project nằm quá sâu, Unity sẽ lỗi khi import gói ShaderGraph.

3. Mở **Unity Hub → Add → Add project from disk** → chọn thư mục `BuildingGenerate/Unity` (là thư mục con `Unity`, không phải thư mục gốc).
4. Mở bằng Unity **6000.4.8f1**. Lần đầu Unity import toàn bộ asset nên mất vài phút. Các lần sau mở nhanh.
5. Trên thanh menu sẽ có mục **Hanoi**.

## 3. Chạy bản đồ mẫu

1. Menu **Hanoi → Mở bản đồ mẫu**. Unity mở scene bản đồ, các chunk nhà và scene `Traffic`.
2. Bấm **Play**.
3. Camera bay tự do:
   - giữ **chuột phải** để xoay;
   - **W A S D** để đi, **Q / E** để xuống / lên;
   - **Shift** đi nhanh ×5, **Ctrl** đi chậm ×0.2, **con lăn chuột** đổi tốc độ cơ bản.
4. Bản đồ mẫu có sẵn danh sách khoảng 400 người, mỗi người có giờ xuất phát và lộ trình riêng. Trong lúc Play, mở **Scene view** để thấy đồng hồ mô phỏng. Bấm vào một xe để xem thẻ thông tin của người lái: lịch trình, đi trễ bao lâu, các lần đổi đường, và nút *Chỉnh hành vi*.

## 4. Tạo môi trường từ file OSM của bạn

### 4.1 Lấy file .osm
1. Vào <https://www.openstreetmap.org>, kéo tới khu cần dựng, bấm **Export** → **Manually select a different area** → khoanh vùng → **Export**.
2. Website chỉ cho xuất vùng dưới 50 000 điểm. Vùng lớn hơn thì dùng link *Overpass API* ngay trên trang Export.
3. Nên bắt đầu với vùng **≤ 2 km²**. Vùng 1,9 km² dựng mất khoảng 2,5 phút; vùng 0,05 km² mất khoảng 10 giây.

### 4.2 Dựng
1. Menu **Hanoi → Tạo môi trường từ OSM…**.
2. Kéo thả file `.osm` vào ô trên cùng (hoặc bấm **Chọn…**). **Tên khu vực** được điền theo tên file, có thể sửa.
3. Ô **Python**: bấm **Kiểm tra**. Phải thấy dòng `Python 3.x / shapely 2.x`. Nếu Python không có trong PATH thì nhập đường dẫn đầy đủ, ví dụ `C:\Python312\python.exe`.
4. Chọn những phần cần dựng:

   | Tuỳ chọn | Mặc định | Ý nghĩa |
   |---|---|---|
   | Xe cộ + đèn giao thông | bật | Dựng scene `Traffic`: làn đường, đèn, xe máy + ô tô |
   | Cây / Xe máy đỗ / Cột điện, biển ngõ / Cầu vượt | bật | Đồ trang trí đường phố |
   | Nhà lớn theo đúng hình OSM | bật | Tắt thì nhà lớn là khối chữ nhật lấy từ thư viện nhà |
   | HLOD | bật | Mesh gộp để nhìn từ xa; tắt thì dựng nhanh hơn nhưng nhìn xa không thấy nhà |
   | Tuỳ chọn khu (.json) | trống | Không bắt buộc, xem mục 4.4 |

5. Bấm **Tạo môi trường**. Log hiện ở cuối cửa sổ. Bước 1 là pipeline Python, bước 2 là dựng trong Unity.
6. Xong thì scene tự mở. Bấm **Play** là xe chạy.

Kết quả nằm ở:
- `Unity/Assets/Hanoi/Areas/<tên khu>/`: scene `<tên khu>_Main`, `Chunks/`, `HLOD/`, `Traffic.unity` (và `Flyovers.unity` nếu khu có cầu vượt);
- `Map/out_<tên khu>/`: `city.json` cùng ảnh kiểm tra `report.png` (vùng đỏ là chỗ dữ liệu OSM cần người xem lại), `report_traffic.png` (làn xe), `*.geojson` (mở bằng QGIS).

### 4.3 Quản lý các khu đã dựng
Phần **Khu vực đã dựng** trong cùng cửa sổ có ba nút:
- **Mở**: mở map và xe cộ của khu.
- **Dựng lại xe**: nạp lại làn đường và đèn từ `city.json`. Số xe, hành vi và lộ trình người được giữ.
- **Xoá**: xoá thư mục của khu trong Unity. Bản đồ mẫu không xoá được.

Nếu tạo lại một khu trùng tên, cửa sổ sẽ hỏi:
- **Thay mới**: xoá hết rồi dựng lại.
- **Giữ**: đặt lại nhà và làn đường. Nhà đã khoá, object thêm tay, lộ trình người và hành vi xe được giữ.

### 4.4 Tuỳ chọn khu (không bắt buộc)
Tạo file `Map/scenarios/<tên khu>.json`. Cửa sổ sẽ tự dùng file này cho khu cùng tên. File mẫu `Map/scenarios/sample.json` có giải thích từng trường:
- `drive_service`: cho xe chạy cả trên các đường service (đường nội bộ, đường vào cổng);
- `road_width`: ép bề rộng của từng đường;
- `portals`: điểm ra vào khu;
- `no_lots_in`: vùng không xây nhà ống (ví dụ khuôn viên trường).

Muốn sửa bản đồ bằng tay (thêm hoặc bỏ đường, vùng không xây, cây…) thì vẽ vào `Map/overrides.geojson` bằng QGIS. Phần đầu file `Map/osm_pipeline.py` mô tả cách làm.

## 5. Xe cộ và lộ trình

- **Khu mới tạo** chạy xe **ngẫu nhiên**: xe xuất hiện ở các đầu đường, tự chọn hướng rẽ và né những chỗ đang đông.
- **Hanoi → Traffic → Hành vi xe**: chỉnh tốc độ, khoảng cách bám xe, độ bạo dạn khi lách, đèn giao thông…; có các preset *Bình thường / Thong thả / Giờ cao điểm*. Chi tiết: [docs/traffic-behaviour-ui.md](docs/traffic-behaviour-ui.md).
- **Hanoi → Traffic → Lộ trình người**: cho từng người một lộ trình và giờ đi riêng.
  1. Mở khu, mở cửa sổ, bấm **Tạo danh sách người cho khu này**.
  2. Tab **Tuyến**: vẽ tuyến trên bản đồ 2D. Click trái thêm điểm, kéo để di chuyển, click phải để xoá.
  3. Tab **Người**: thêm người, chọn tuyến và giờ xuất phát.
  4. Tab **Sinh test**: sinh hàng loạt người theo các tuyến đã có (số người, khung giờ, giờ cao điểm, tỷ lệ ô tô).

  Danh sách được lưu ở `Areas/<tên khu>/Roster.asset`.
- **Hanoi → Traffic → Hành vi trò chơi (game theory)**: prototype nghiên cứu hành vi (Level-k, niềm tin Bayes, chìa đầu xe, ảo giác xe lớn, vượt đèn đỏ theo đám đông, tiến hoá chiến lược) trên các khu thí nghiệm `xroad`, `xroad_sig`, `road2`. Chi tiết: [docs/traffic-game-research.md](docs/traffic-game-research.md).
- **Hanoi → Ánh sáng cho scene đang mở**: áp bầu trời, nắng và hậu kỳ cho scene đang mở (scene tạo bằng cửa sổ đã có sẵn).

## 6. Lỗi thường gặp

| Hiện tượng | Cách xử lý |
|---|---|
| Ô Python báo *Không chạy được 'python'* | Cài Python và tick *Add to PATH*, hoặc nhập đường dẫn đầy đủ tới `python.exe` rồi bấm **Kiểm tra** |
| *Python thiếu thư viện* | `python -m pip install -r Map/requirements.txt`, dùng đúng python đã nhập trong ô |
| Pipeline lỗi (exit 1/2) | Đọc log trong cửa sổ. Thường do file `.osm` hỏng hoặc vùng không có đường |
| *Khu vực không có làn đường cho xe* | Vùng chọn không có đường cho ô tô / xe máy (chỉ có ngõ đi bộ…). Chọn vùng rộng hơn |
| Bấm Play nhưng không thấy xe | Kiểm tra scene `Traffic` đã mở chưa (nút **Mở** của khu mở đủ cả map và xe). Xe xuất hiện dần từ các đầu đường |
| Nhìn xa không thấy nhà | Khu được dựng khi tắt HLOD. Tạo lại với HLOD bật |
| Lệnh batch báo project đang bị khoá | Đóng Unity Editor trước khi chạy batch |
| Lần mở đầu có lỗi `DirectoryNotFoundException … PackageCache/com.unity.shadergraph…` | Đường dẫn project quá dài (giới hạn 260 ký tự của Windows). Chuyển project tới đường dẫn ngắn như `D:\BuildingGenerate`, xoá thư mục `Unity/Library` rồi mở lại |
| Log có dòng `[Unity, bỏ qua] … Packages/com.unity…` | Lỗi nội bộ của gói Unity, hay gặp ở lần import đầu tiên. Không ảnh hưởng tới việc dựng khu |
| Material `M_Asphalt` / `M_Sidewalk` hiện là đã sửa trong git sau khi dựng | Chỉ khác ký tự xuống dòng (LF/CRLF), nội dung không đổi. Có thể `git checkout` lại |

## 7. Cấu trúc thư mục

```
Map/                  pipeline OSM (Python)
  osm_pipeline.py     chạy các bước theo thứ tự
  pipeline/           từng bước: đường, vỉa hè, nhà, cây, cầu vượt, làn xe, đèn, chunk…
  scenarios/          tuỳ chọn riêng cho từng khu (*.json)
  out_sample/         dữ liệu của bản đồ mẫu
Unity/                project Unity (mở thư mục này)
  Assets/Hanoi/
    Areas/            mỗi khu một thư mục (sample = bản đồ mẫu)
    Editor/           công cụ trong Editor (cửa sổ, các bước dựng)
    Runtime/          mô phỏng giao thông, camera, streaming chunk
    Library/ Trees/ Vehicles/ Props/ Signals/   prefab nhà, cây, xe, đồ đường phố, đèn
    Shaders/ Materials/ Textures/ Lighting/
Blender/              nguồn mô hình (.blend + scripts) — chỉ dev cần
Export/               mô hình đã xuất từ Blender (FBX, json) mà Unity import
docs/                 tài liệu
```

## 8. Nguồn tài nguyên (credits)

Các mô hình dưới đây dùng giấy phép **CC-BY 4.0**. Khi dùng lại phải ghi nguồn như sau:
- **Ô tô**: "VinFast LUX A2.0" (<https://sketchfab.com/3d-models/vinfast-lux-a20-9089d4d7f1ea4de5a4cf924ed6e01410>) by Dave Love SketchFab, CC-BY-4.0.
- **Đèn giao thông**: "City Traffic Light" (<https://sketchfab.com/3d-models/city-traffic-light-d64c2de815a5417d8a473a7d247af495>) by ghhhpoka, CC-BY-4.0.
- **Mũ bảo hiểm**: "Mũ bảo hiểm samsung" (<https://sketchfab.com/3d-models/mu-bao-hiem-samsung-89f64ad1071b48939603b8c0fd790b4e>) by 3dpro.com.vn, CC-BY-4.0.
- **Quần, giày người lái**: M Trousers 01 và ELVS Zombie Killer Sneakers, MakeHuman community, CC-BY.

Các tài nguyên sau dùng giấy phép CC0:
- thân người: MakeHuman / MPFB;
- áo polo: Namuhekam, MakeHuman community;
- texture: ambientCG;
- bầu trời HDRI: Poly Haven.

Dữ liệu bản đồ © OpenStreetMap contributors (ODbL). Nhà, xe máy, cây, cột điện và metro được tạo bằng script Blender trong `Blender/scripts`.
