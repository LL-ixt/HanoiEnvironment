# Cửa sổ "Hành vi giao thông"

Cửa sổ chỉnh cách xe máy và ô tô chạy trong scene traffic của một khu vực (bản đồ mẫu hoặc khu tạo từ OSM). Tài liệu này giải thích từng thuộc tính, vì sao xe bám theo nhau, số xe tối đa nghĩa là gì và những gì mô hình chưa làm được.

## Mở cửa sổ

1. Menu `Hanoi/Mở bản đồ mẫu`, hoặc nút **Mở** của một khu trong cửa sổ `Hanoi/Tạo môi trường từ OSM…`. Double-click riêng `Traffic.unity` sẽ chỉ thấy xe và cột đèn, không có map.
2. Menu `Hanoi/Traffic/Hành vi xe`.
3. Bấm Play, rồi kéo slider. Giá trị đổi có hiệu lực ngay với cả xe đang chạy.

Giá trị chỉnh lúc Play sẽ mất khi thoát Play, trừ khi bấm **Giữ thay đổi sau khi thoát Play** rồi Ctrl+S, hoặc lưu thành preset.

## Xe quyết định thế nào

Mỗi khung hình, mỗi xe chỉ tính một việc: tăng tốc hay phanh bao nhiêu. Xe không có vật lý va chạm và chạy dọc theo đường làn có sẵn. Mô hình dùng là IDM (Intelligent Driver Model):

```
gia tốc = a × (1 − (v / v0)⁴ − (s* / s)²)
s*      = S0 + v×T + v×(v − v_trước) / (2×√(a×b))
```

| Ký hiệu | Nghĩa | Slider |
|---|---|---|
| `v`, `v0` | Tốc độ hiện tại, tốc độ xe muốn đạt | Khối Tốc độ |
| `s`, `s*` | Khoảng trống thật tới vật cản, khoảng trống xe muốn giữ | |
| `a` | Gia tốc | Gia tốc |
| `b` | Mức phanh dễ chịu | Phanh êm |
| `T` | Khoảng cách thời gian | Bám xe trước |
| `S0` | Khoảng trống khi đứng yên | Khoảng cách khi dừng |

Vật cản có thể là xe phía trước, khúc cua hoặc làn chậm hơn phía trước, vạch dừng khi ngã tư bị chiếm, hoặc đèn đỏ. Xe xét tất cả rồi nghe theo cái chặt nhất. Gia tốc kết quả bị giới hạn: phanh tối đa 7 m/s², tăng tốc tối đa bằng slider Gia tốc.

## Vì sao xe này bám đuôi xe kia

Slider **Bám xe trước** không chọn xe nào bám xe nào. Nó là một con số áp dụng cho mọi xe cùng loại: giữ khoảng cách bao nhiêu giây so với xe đứng trước. Xe nào đứng trước xe nào là do vị trí trên đường, được tính lại liên tục.

Thông số này phải có vì xe không có va chạm vật lý. Nếu không tự giữ khoảng cách, xe sẽ đi xuyên qua nhau. Việc tách thành hai tab cho phép xe máy bám sát hơn ô tô.

Khoảng trống xe muốn giữ khi chạy cùng tốc độ với xe trước, ở 30 km/h:

| Preset | Xe máy | Ô tô |
|---|---|---|
| Thong thả | 13,3 m | 15,3 m |
| Bình thường | 8,5 m | 8,5 m |
| Giờ cao điểm | 5,6 m | 7,5 m |

**Xe A xem xe B là xe phía trước khi** B ở phía trước A trên cùng làn, làn kế tiếp, hoặc làn ngay sau đoạn rẽ trong ngã tư, và độ lệch ngang giữa hai xe nhỏ hơn **Khoảng cách ngang**. Trong hai xe, số lớn hơn được dùng. Trong 15 m cuối làn thì không xét độ lệch ngang nữa, xe phải đi thành hàng vì đường đi sắp tách hoặc nhập.

**Vì sao xe nhanh cứ bám mãi sau xe chậm:** xe không có thao tác vượt và không đổi làn. Mỗi xe máy được gán một vị trí ngang ngẫu nhiên trong làn lúc sinh ra và giữ nguyên vị trí tỷ lệ đó. Nó chỉ đi ngang hàng được với xe khác khi hai vị trí đã đủ lệch từ trước. Khi vị trí trùng nhau, xe nhanh phải chạy theo xe chậm đến khi hai xe rẽ khác đường.

**Vì sao xe máy bám sau ô tô mà không vượt:** ô tô luôn đi giữa làn, Khoảng cách ngang của ô tô mặc định 1,7 m. Trên làn 3,2 m (87 trên 95 làn của khu này), xe máy chỉ lệch được tối đa 1,05 m khỏi tâm làn, nên không bao giờ đủ khoảng cách để đi ngang hàng ô tô. Chỉ 2 làn rộng 4,9 m là đủ.

Để xem một xe đang bị gì, dùng khối **Xem trạng thái từng xe**. Đường màu trong Scene view nối tới đúng vật cản xe đang nghe theo.

## Khối Preset

| Nút | Tác dụng |
|---|---|
| Danh sách + **Áp dụng** | Chép toàn bộ giá trị của preset vào scene. Preset khớp với giá trị hiện tại có chữ "(đang dùng)" |
| **Lưu đè** | Ghi giá trị hiện tại vào preset đang chọn, có hỏi xác nhận |
| **Lưu thành preset mới** | Tạo preset mới trong `Assets/Hanoi/Traffic/Presets` |
| **Về giá trị mặc định** | Về đúng các giá trị của cột "Mặc định" bên dưới |

## Tab Xe máy / Ô tô

Mỗi tab áp dụng cho mọi xe loại đó, không có giá trị riêng cho từng xe. Cột mặc định ghi xe máy / ô tô.

### Tốc độ

| Thuộc tính | Phạm vi | Mặc định | Ý nghĩa |
|---|---|---|---|
| Tốc độ tối đa (km/h) | 15–80 | 40 / 45 | Trần tốc độ xe muốn đạt |
| Hệ số giới hạn làn | 0,7–1,5 | 1 / 1 | Nhân với giới hạn tốc độ của làn và khúc cua. Trên 1 là chạy quá tốc độ |
| Chênh lệch giữa các xe | 0,3–1,2 | 0,65–1 / 0,75–1 | Mỗi xe có một tỷ lệ riêng, lấy ngẫu nhiên trong khoảng này |

Tốc độ xe muốn đạt được tính như sau, thấp nhất là 9 km/h:

```
v0 = min(giới hạn làn × Hệ số giới hạn làn, Tốc độ tối đa) × tỷ lệ riêng của xe
```

Giới hạn làn ở khu này là 30–50 km/h, trong ngã tư là 12–45 km/h tuỳ độ cong. Vì lấy số nhỏ hơn, kéo Tốc độ tối đa lên cao gần như không có tác dụng trên đường nhỏ. Muốn xe chạy nhanh hơn ở đó thì tăng Hệ số giới hạn làn.

Ví dụ xe máy mặc định: làn 45 km/h chạy 26–40 km/h, làn 30 km/h chạy 19,5–30 km/h.

Khoảng chênh lệch càng rộng thì xe càng dễ dồn thành đoàn sau xe chậm, vì xe không vượt được.

### Tăng tốc, phanh

| Thuộc tính | Phạm vi | Mặc định | Ý nghĩa |
|---|---|---|---|
| Gia tốc (m/s²) | 0,6–4 | 1,6 / 1,6 | Xe lấy đà mạnh đến đâu, cũng là mức tăng tốc tối đa |
| Phanh êm (m/s²) | 1–6 | 2,5 / 2,5 | Mức phanh dễ chịu. Thấp: phanh sớm, từ từ. Cao: phanh muộn, gấp |

Phanh êm không phải giới hạn phanh. Khi vật cản quá gần, xe vẫn phanh tới 7 m/s². Giá trị này còn quyết định xe bắt đầu giữ chỗ ngã tư từ bao xa, và xe có kịp dừng khi đèn vàng không.

### Giữ khoảng cách

| Thuộc tính | Phạm vi | Mặc định | Ý nghĩa |
|---|---|---|---|
| Bám xe trước (giây) | 0,3–3 | 0,9 / 0,9 | Khoảng cách thời gian. Thấp là bám sát, đường chứa được nhiều xe hơn |
| Khoảng cách khi dừng (m) | 0,3–5 | 1 / 1 | Khoảng trống khi đứng yên, cả trước vạch dừng đèn đỏ |
| Khoảng cách ngang (m) | Xe máy 0,8–3, ô tô 1,4–3 | 1 / 1,7 | Lệch ngang từ mức này trở lên thì không cần bám theo |

Trên làn 3,2 m, hai xe máy lệch nhau tối đa 2,1 m. Vì vậy đặt Khoảng cách ngang của xe máy trên 2,1 m thì trên các làn này xe máy đi thành một hàng.

Khoảng cách ngang của ô tô gần như không có tác dụng trên 93 trên 95 làn của khu này, vì làn quá hẹp so với mức thấp nhất của slider.

### Ở ngã tư

| Thuộc tính | Phạm vi | Mặc định | Ý nghĩa |
|---|---|---|---|
| Kiên nhẫn (giây) | 1–20 | 6 / 6 | Đứng chờ lâu hơn thời gian này thì xe chen vào ngã tư |
| Ưu tiên đi thẳng | 0–10 | 4 / 4 | Trọng số đi thẳng so với rẽ (rẽ = 1). 0 là luôn rẽ nếu có đường rẽ |
| Tốc độ dạt ngang (m/s) | 0,1–2 | 0,6 | Chỉ có ở tab Xe máy. Xe trở về vị trí ngang riêng nhanh đến đâu |

Ngã tư hoạt động bằng cách giữ chỗ: xe sắp vào phải giữ đoạn đường trong ngã tư, và không giữ được nếu đoạn cắt ngang đang có xe giữ. Khi đó xe dừng chờ.

Kiên nhẫn tồn tại để ngã tư không kẹt cứng, nhưng xe chen có thể chạm xe khác. Thời gian này chỉ đếm khi xe đứng yên do bị chiếm chỗ, không đếm lúc bám xe trước hay chờ đèn đỏ. Ở ngã tư có đèn, xe chờ thêm một chu kỳ đèn (mặc định 48 s) trước khi chen, vì dòng xe đang chặn sẽ hết khi đổi pha.

Ưu tiên đi thẳng chỉ áp dụng cho lần chọn đường tiếp theo của xe. Xe đã chọn rồi thì vẫn đi theo lựa chọn đó.

## Khối Mật độ

| Thuộc tính | Phạm vi | Mặc định | Ý nghĩa |
|---|---|---|---|
| Số xe tối đa | 0–62 | 40 | Trần số xe chạy cùng lúc |
| Tỷ lệ ô tô | 0–1 | 0,15 | Xác suất xe mới sinh là ô tô |
| Giãn cách sinh xe (giây) | 0,1–6 | 1–2,5 | Thời gian giữa hai lần sinh xe ở mép bản đồ |

### Số xe tối đa

Đây là **giới hạn trên, không phải số xe thực tế**.

- **Trần 62 đến từ pool có sẵn:** scene chứa sẵn 48 xe máy và 14 ô tô, tái sử dụng khi xe ra khỏi map. Muốn hơn phải sửa `PoolSize`, `PoolCars` trong `TrafficBuilder` rồi build lại scene.
- **Số xe thực tế thường thấp hơn:** xe vào từ 12 làn ở mép bản đồ theo Giãn cách sinh xe, và liên tục rời map. Preset Bình thường đặt 40 nhưng đo được 29–36 xe (trước khi có đèn).
- **Làn vào bị tắc thì không sinh được:** xe mới chỉ vào khi đầu làn trống trong khoảng 14 m.
- **Không phải lúc nào cũng đạt 62:** xe máy và ô tô có pool riêng. Xe mới được chọn là xe máy mà hết xe máy thì lần đó không sinh được, dù còn ô tô. Với Tỷ lệ ô tô bằng 0, tối đa là 48. Ngược lại, hết ô tô thì xe máy thay vào.
- **Khi kéo slider lúc Play:** kéo xuống không xoá xe đang chạy, xe giảm dần khi rời map. Kéo lên thì xe vào dần theo Giãn cách sinh xe. **Khởi động lại traffic** đặt ngay 80 % số này lên đường ở vị trí ngẫu nhiên.

### Vì sao có cảnh báo trên 40 xe

Từ khoảng 40 xe trở lên, xe bắt đầu chạm nhau ở chỗ nhập làn và khi chen ngã tư. Đây là giới hạn của mô hình, không phải do thông số hành vi hay hiệu năng. Các lần đo dưới đây đều làm trước khi có đèn:

- 45–60 xe với thông số mặc định: 16–149 khung hình chạm (6 seed).
- 150, 300, 600 xe: 208, 1921, 3102 khung hình chạm, tốc độ trung bình tụt từ 25 xuống 21, 13, 7 km/h.
- Trong khi đó hiệu năng còn dư: khoảng 550 xe vẫn đạt khoảng 112 fps trong Editor.

## Khối Đèn giao thông

| Thuộc tính | Phạm vi | Mặc định | Ý nghĩa |
|---|---|---|---|
| Bật đèn | | Bật | Tắt thì đèn tối, xe chỉ nhường nhau như ngã tư thường |
| Đèn xanh (giây) | 5–60 | 20 | Thời gian xanh mỗi pha |
| Đèn vàng (giây) | 1–6 | 3 | Thời gian vàng mỗi pha |
| Đỏ cả hai pha (giây) | 0–5 | 1 | Khoảng trống giữa hai pha để xe trong ngã tư đi hết |
| Tỷ lệ vượt đèn đỏ | 0–1 | 0 | Xác suất một xe không dừng trước đèn đó |

Một chu kỳ dài `2 × (xanh + vàng + đỏ cả hai pha)`, mặc định 48 s. Mỗi ngã tư có đèn chia các hướng vào thành 2 pha theo hướng đường: hai nhánh đối diện nhau đi cùng pha, hai nhánh cắt ngang đi pha còn lại.

Khi đèn không xanh, xe trong tầm 60 m đủ khoảng cách phanh thì dừng, quá gần thì đi tiếp cho hết ngã tư. Mức phanh để tính: đèn vàng dùng 1,5 × Phanh êm, đèn đỏ dùng 6 m/s².

Xe vượt đèn đỏ vẫn phải giữ chỗ ngã tư, nên vẫn dừng nhường nếu đoạn cắt ngang đang có xe. Xe chen ngã tư do hết Kiên nhẫn thì không vượt đèn đỏ.

OSM chỉ cho biết ngã tư có đèn. Vị trí cột, vạch dừng, pha và thời gian đều do quy tắc trong `Map/pipeline/signals.py` suy ra, không phải dữ liệu thật của ngã tư.

## Khối Đang chạy

Chỉ hiện khi Play.

| Dòng | Ý nghĩa |
|---|---|
| Số xe | Số xe đang trên đường, trong đó bao nhiêu ô tô |
| Tốc độ trung bình | Trung bình lúc này của mọi xe, kể cả xe đang dừng |
| Đang chờ ở ngã tư | Số xe bị chiếm chỗ lúc này và thời gian chờ lâu nhất từ đầu |
| Đã chen ngã tư | Số lượt chen do hết Kiên nhẫn. Một xe chen có thể được đếm nhiều lần nên chỉ dùng để so sánh |
| Đèn | Trạng thái và số giây còn lại của hai pha |
| Đang dừng đèn đỏ | Số xe đang dừng hoặc đang giảm tốc vì đèn, và số lần qua vạch lúc đỏ |
| Đã ra khỏi map | Số xe đã rời map |
| Đếm va chạm | Bật mới đếm, vì tốn CPU. Hiện số khung hình chạm và khoảng cách gần nhất |

**Xoá số liệu** chỉ xoá số đếm, xe vẫn chạy. **Khởi động lại traffic** xoá toàn bộ xe và số đếm, đặt lại xe mới và đưa đèn về đầu chu kỳ.

"Qua vạch lúc đỏ" gồm cả xe đã quyết định đi tiếp từ lúc vàng, xe được đặt sẵn sát vạch lúc khởi động, và xe vượt theo Tỷ lệ vượt đèn đỏ. Con số này không bằng 0 ngay cả khi Tỷ lệ bằng 0.

## Khối Xem trạng thái từng xe

Bấm **Chọn xe**, rồi click vào xe trong **Scene view** (Esc để huỷ). Tick **Camera Scene bám theo xe** để camera lướt theo.

| Dòng | Ý nghĩa |
|---|---|
| Trạng thái | Chạy tự do, Bám xe phía trước, Đang qua ngã tư, Chờ ngã tư, Giảm tốc trước ngã tư, Chen vào ngã tư, Dừng đèn đỏ, Giảm tốc vì đèn đỏ, Đứng yên |
| Tốc độ | Tốc độ thật, tốc độ muốn đạt, gia tốc lúc này |
| Vật cản phía trước | Vật cản chặt nhất trong 30 m. Không nhất thiết là xe gần nhất |
| Làn | Số làn, có trong ngã tư hay trên cầu vượt không, độ lệch ngang |
| Chờ ngã tư | Đã chờ bao lâu so với Kiên nhẫn. Số này chưa cộng thêm một chu kỳ đèn nên có thể vượt quá mà xe vẫn chưa chen |

Màu trong Scene view: vòng vàng là xe đang chọn. Đường nối tới vật cản: đỏ là xe, cam là vạch dừng ngã tư, tím là đèn đỏ, xanh là khúc cua hoặc làn chậm.

## Giá trị các preset

Xe máy / ô tô. Cả ba preset dùng cùng giá trị đèn mặc định, chưa có giá trị đèn riêng.

| | Thong thả | Bình thường | Giờ cao điểm |
|---|---|---|---|
| Tốc độ tối đa (km/h) | 30 / 35 | 40 / 45 | 35 / 40 |
| Chênh lệch | 0,7–1 / 0,8–1 | 0,65–1 / 0,75–1 | 0,6–1 / 0,7–1 |
| Gia tốc | 1,2 / 1,2 | 1,6 / 1,6 | 2 / 1,8 |
| Phanh êm | 2 / 2 | 2,5 / 2,5 | 3 / 3 |
| Bám xe trước (giây) | 1,4 / 1,6 | 0,9 / 0,9 | 0,6 / 0,8 |
| Khoảng cách khi dừng (m) | 1,6 / 2 | 1 / 1 | 0,6 / 0,8 |
| Khoảng cách ngang (m) | 1,3 / 2 | 1 / 1,7 | 1 / 1,7 |
| Kiên nhẫn (giây) | 10 / 10 | 6 / 6 | 3 / 4 |
| Tốc độ dạt ngang (m/s) | 0,4 | 0,6 | 1 |
| Số xe tối đa | 20 | 40 | 40 |
| Giãn cách sinh xe (giây) | 2–4 | 1–2,5 | 0,3–0,8 |

Giờ cao điểm dừng ở 40 xe vì lý do ở mục cảnh báo trên, không phải vì 40 xe đã là cao điểm thật. Ở preset này vẫn có chạm: 3 trên 12 seed, đo trước khi có đèn.

## Hạn chế hiện tại

### Hành vi xe

- Xe không vượt, không đổi làn. Xe máy không lạng lách và chưa dồn kín mặt đường khi tắc như ngoài đời.
- Vị trí ngang của xe máy là ngẫu nhiên và cố định, không phản ứng với xe xung quanh.
- Hành vi chỉ khác theo loại xe. Khác biệt giữa từng xe chỉ có tốc độ, vị trí ngang và đường đi.
- Không có va chạm vật lý. Xe chạm nhau thì đi xuyên qua, không phản ứng gì.
- Không có người đi bộ. Đèn đi bộ trên cột chỉ để hiển thị.

### Ngã tư và đèn

- **Khi bật đèn vẫn còn chạm:** 14 khung hình trên 2 trong 12 seed, so với 0 khi tắt đèn (40 xe, 120 s). Một trường hợp là hai xe máy sượt nhau khi một xe chờ trong lòng ngã tư, trường hợp kia ở chỗ nhập làn xa đèn. Chưa sửa.
- Xe đôi khi không kịp dừng ở chỗ nhập làn và vẫn đi vào đoạn đang có xe khác giữ.
- Chưa có đèn riêng cho rẽ trái, xe rẽ trái chờ dòng đối diện hết. Xe này có thể chặn cả làn phía sau.
- Giữ chỗ ngã tư chỉ có hai trạng thái, trống hoặc bị chiếm. Xe không ước lượng khoảng trống để lách qua.
- Pha đèn suy từ hướng đường, có thể khác pha thật. Chưa chỉnh tay được.
- Đổi thời gian đèn lúc Play làm đèn có thể nhảy ngay sang màu khác, vì màu đèn được tính từ thời gian đã chạy.
- Chỉ dựng đèn ở nơi OSM có đánh dấu và có ngã tư. Điểm đèn giữa dãy phố bị bỏ qua.

### Phạm vi

- Khu vừa tạo từ OSM chạy xe ngẫu nhiên (pool 48 xe máy + 14 ô tô). Muốn từng người có lộ trình riêng thì dùng cửa sổ `Hanoi/Traffic/Lộ trình người`.
- Cửa sổ chỉ làm việc với một `TrafficSystem` trong scene đang mở.
- Chỉ chọn xe được trong Scene view, không chọn được trong Game view. Xe chọn chỉ được đánh dấu bằng gizmo, không đổi màu.

### Đo đạc

- "Đếm va chạm" dùng khoảng cách giữa tâm hai xe so với nửa bề rộng (xe máy 0,35 m, ô tô 0,9 m) và không tính chiều dài xe. Vì vậy có thể đếm thiếu khi ô tô chạm đầu hoặc đuôi. Số 0 không đảm bảo hoàn toàn không chạm.
- Va chạm là sự cố hiếm nên số liệu dao động mạnh giữa các seed. Cần so nhiều seed, không kết luận từ một lần chạy.
- Tốc độ khung hình trong Editor dao động mạnh (đo được 30–119 fps với cùng một scene), chưa rõ nguyên nhân. Xe có thể trông giật dù mô phỏng vẫn đều, nên không đánh giá độ mượt của xe qua Editor.
