# Tag object trong bản đồ

Mỗi loại object của khu vực do City Generator tạo ra đều có một Unity Tag, để người nhận biết object nào là gì (nhà, cây, vỉa hè…) trước khi sinh thêm object cận cảnh. Tag theo **loại**, không phải theo từng object.

## Bảng tag

| Tag | Object | Nằm dưới root nào trong scene |
|---|---|---|
| `Building` | Nhà ống (tube house) | `Buildings` (chunk scene) |
| `BuildingTower` | Nhà lớn / cao tầng | `Buildings` |
| `Road` | Mặt đường | `Ground` (`*_Road`) |
| `Sidewalk` | Vỉa hè và bó vỉa (kerb) | `Ground` (`*_Sidewalk`, `*_Kerb`) |
| `Green` | Mảng cây xanh, công viên | `Ground` (`*_Green`) |
| `Water` | Mặt nước | `Ground` (`*_Water`) |
| `BlockGround` | Tấm nền lớn dưới cả khu | root `BlockGround` (scene `*_Main`) |
| `Tree` | Cây | `Trees`, `TreesManual` |
| `StreetProp` | Cột điện, biển NGÕ, xe rác, cột đèn giao thông | `Props`, `PropsManual`, `Traffic/Signals` |
| `ParkedMoto` | Xe máy đỗ | `Motos`, `MotosManual` |
| `Flyover` | Cầu vượt (mọi phần: mặt cầu, lan can, trụ) | root `Flyovers` (scene `Flyovers.unity`) |
| `HLOD` | Mesh gộp để nhìn xa của từng chunk | `HLOD` (scene `*_Main`) |
| `TrafficVehicle` | Xe máy / ô tô chạy trong traffic | `Traffic/Pool` (scene `Traffic.unity`, chỉ khu Chùa Bộc) |
| `ParkedCar`, `MetroViaduct`, `Planter` | Đã khai báo tag, **chưa được gắn cho object nào** (ô tô đỗ chưa có trong map, metro và chậu cây thuộc map chính) | |

Chỉ object gốc (root của prefab, ví dụ cả ngôi nhà) mang tag, object con không thừa hưởng.

## Cách tag được gắn
- Gắn tự động ở cuối các bước build: `CityPlacer.Run` (chunk + scene chính), `ChunkBuilder.Run` (HLOD), `FlyoverBuilder.Build`, `TrafficBuilder`. Khu vực tạo bằng `Hanoi/City Generator` vì vậy tự có tag.
- Chỉ gắn cho object đang `Untagged`: tag do người dùng tự đặt được giữ nguyên.
- Khu vực đã tạo từ trước: menu `Hanoi/Dev/Tags/Tag all areas`, `Tag main map`, `Tag Flyover Test area`. Batch: `-executeMethod MapTags.RunBatch -area <slug>` (hoặc `-main`, `-flyovertest`).
- Code: `Unity/Assets/Hanoi/Editor/MapTags.cs`. Danh sách tag và quy tắc gắn nằm trong file này.

## Khi sinh thêm object
- **Tìm object theo tag:** `GameObject.FindGameObjectsWithTag(...)` chỉ thấy scene đang nạp. Khi chạy game, chunk được nạp theo khoảng cách; trong Editor dùng `Hanoi/City/Open Main + All Chunks` để mở hết.
- **Build lại khu vực có xóa object thêm tay không:** build lại chỉ làm lại các thứ sau, còn lại giữ nguyên:
  - `Ground`;
  - nội dung `Trees`, `Motos`, `Props`;
  - nhà không `locked`.
- **Nơi đặt object mới an toàn:**
  - cây, xe máy, props đặt tay: dùng `TreesManual`, `MotosManual`, `PropsManual`;
  - object khác: tạo một root riêng trong chunk scene (ví dụ `Detail`), build lại không động tới.
- **Tag cho object mới:** object đặt trong các root `*Manual` sẽ được gắn tag (nếu còn `Untagged`) ở lần chạy `MapTags` hoặc build tiếp theo. Object đặt trong root riêng (như `Detail`) không được `MapTags` đụng tới: người thêm tự đặt tag, dùng các tag trong bảng trên hoặc tag mới của họ.
