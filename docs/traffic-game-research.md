# Prototype hành vi giao thông theo lý thuyết trò chơi

Tài liệu này dành cho người nghiên cứu hành vi giao thông muốn chạy, chỉnh và đo prototype. Prototype dựng các ý trong hai bản ghi chú *W12 – Các hướng Game Theory nâng cao* và *W13 – Báo cáo* thành một mô phỏng đa tác tử. Mô phỏng chạy trên hệ thống giao thông 3D có sẵn của dự án: xe máy, ô tô, làn đường lấy từ OpenStreetMap.

Tất cả phần mô hình nằm sau công tắc **`gameOn`**. Khi tắt, giao thông chạy giống hệt bản `release`; điều này đã được kiểm tra bằng cách so từng con số của bài chạy thử 120 s.

> **Prototype không phải mô hình đã hiệu chỉnh.** Các tham số mặc định là giá trị hợp lý để quan sát hiện tượng, chưa được fit với dữ liệu quan sát ở Việt Nam. Hãy dùng kết quả để so sánh định tính giữa các cấu hình (bật/tắt một cơ chế, quét một tham số), không dùng để dự báo số tuyệt đối.

---

## 1. Chạy demo

### 1.1 Cài đặt
Làm theo [README](../README.md) mục 1–2: Unity **6000.4.8f1**, Python có `shapely`, clone vào đường dẫn ngắn. Phần này nằm trên nhánh **`traffic-behavior`**:

```bash
git clone -b traffic-behavior https://github.com/LL-ixt/BuildingGenerate.git
```

### 1.2 Ba khu thí nghiệm
Ba khu được dựng sẵn từ bản đồ OSM **tổng hợp**, không phải dữ liệu thật, để dễ kiểm soát:

| Khu | Hình | Dùng cho |
|---|---|---|
| `xroad` | Ngã tư không đèn, hai đường hai chiều (mỗi chiều một làn, rộng 9 m), mỗi nhánh 130 m | Level-k, Bayes, chìa đầu xe, tiến hoá L0–L3 |
| `xroad_sig` | Cùng ngã tư nhưng có đèn (2 pha, xanh 20 s, vàng 3 s, đỏ toàn phần 1 s) | Vượt đèn đỏ, quy chuẩn miêu tả, tiến hoá tuân thủ / vượt đèn |
| `road2` | Đường thẳng hai chiều, 320 m | Ảo giác vận tốc–kích thước khi lách trước xe đang tới |

Muốn sinh lại hoặc đổi hình, sửa [Map/tools/make_test_osm.py](../Map/tools/make_test_osm.py). Chạy `python Map/tools/make_test_osm.py` để được các file trong `Map/test_osm/`, sau đó dựng bằng **Hanoi → Tạo môi trường từ OSM…**.

### 1.3 Xem bằng mắt
1. **Hanoi → Traffic → Hành vi trò chơi (game theory)**. Nếu chưa mở khu nào, cửa sổ có nút *Mở khu ngã tư thí nghiệm (xroad)*.
2. Tick **Bật mô hình trò chơi**, bấm **Play**, mở tab **Scene**.
3. Những gì bạn sẽ thấy:
   - **Màu theo bậc**, áp cho thân xe và mũ bảo hiểm: L0 xám, L1 xanh dương, L2 đỏ, L3 tím. Trên Scene view có thêm vòng màu dưới mỗi xe.
   - **Vòng trắng**: xe đã cam kết (đã giữ quyền vào ngã tư).
   - **Nhãn** khi xe đang cân nhắc ở ngã tư, ví dụ `L2 ĐI  P(đi) 0.10  chìa đầu`. Nhãn gồm: bậc, quyết định (ĐI / NHƯỜNG), niềm tin rằng đối thủ sẽ đi, có đang chìa đầu không, có đang do dự không, đã chờ bao lâu. Đường chấm trắng nối tới đối thủ.
   - **VƯỢT ĐỎ** kèm vòng đỏ: xe đang vượt đèn (khu `xroad_sig`, bật mục *Vượt đèn đỏ*).
4. **Thả cặp xe** (khi đang Play): chọn bậc của xe A và xe B, loại xe B (xe máy / ô tô / xe lớn), rồi bấm *Thả cặp xe*. Hai xe sẽ tới ngã tư cùng lúc theo hai hướng vuông góc. Nên tick *Xoá traffic khác* để chỉ còn hai xe này. Ví dụ nên thử:
   - L1 vs L2: xe đỏ chìa đầu, xe xanh nhường;
   - L1 vs L1 khi tắt Bayes: hai bên nhường nhau tới khi hết kiên nhẫn;
   - xe máy L1 vs **xe lớn** L0 với `k ảo giác` = 1: xe máy cắt ngang đầu xe lớn.
5. Bảng thống kê theo bậc và nút **Xuất CSV sự kiện** nằm ở cuối cửa sổ (khi đang Play).

Thay đổi tham số trong lúc Play sẽ mất khi thoát Play, như mọi component của Unity. Muốn giữ thì chỉnh khi chưa Play.

---

## 2. Lý thuyết ↔ cơ chế ↔ tham số

| Lý thuyết (W12/W13) | Cơ chế trong prototype | Tham số chính (cửa sổ) | Mã nguồn |
|---|---|---|---|
| Cognitive Hierarchy / Level-k (Camerer) | Mỗi người lái có bậc L0–L3, bậc rút từ Poisson(τ); niềm tin ban đầu về đối thủ phụ thuộc bậc | `τ`, `Tỉ lệ ép tay L0..L3`, `Mô hình niềm tin` | `TrafficGame.cs`: `LevelWeights`, `Prior` |
| Trò Chicken (lách hay đi thẳng) | Đi khi P(đối thủ đi) < (G+D)/(G+C) | `G`, `D`, `C`, `Khoảng tới hạn` | `GameJunction` |
| Trò chơi Bayes, thông tin bất đối xứng | Cập nhật niềm tin về loại đối thủ từ gia tốc quan sát được và tín hiệu chìa đầu | `Cập nhật Bayes`, tốc độ học, trộn prior, nhiễu | `Observe` |
| Cam kết không đảo ngược (chìa đầu xe) | L2+ giữ quyền sớm, vít ga nhẹ, chìa qua vạch khi chờ; người khác thấy cam kết thì nhường | `Chìa đầu`, thời điểm cam kết, độ trễ thấy cam kết | `GameJunction`, `GameEmergency` |
| Stackelberg động, Leader ⇄ Follower, chi phí chuyển trạng thái | Mỗi lần đổi giữa đi và nhường mất `switchCost` s do dự; ≥3 lần đổi trong một lượt = "tê liệt nhận thức" | `Chi phí chuyển trạng thái`, `Do dự mỗi lần đổi ý` | `GameJunction` |
| Ảo giác vận tốc–kích thước, thuyết tau (Lee) | TTC = θ/θ̇; tốc độ giãn nở cảm nhận nhân với (cỡ xe máy / cỡ xe)^k, nên xe to bị tưởng tới muộn | `k ảo giác`, `Tỉ lệ xe lớn`, `TTC chấp nhận` | `PerceivedTtc`, `GameCutVeto`, `IllusionFactor` |
| Quy chuẩn miêu tả vs mệnh lệnh | Mô hình ngưỡng (Granovetter): đi theo khi tỉ lệ người đang vượt xung quanh ≥ ngưỡng của mình | `Quy chuẩn miêu tả`, bán kính, khoảng ngưỡng | `GameRunsRed` |
| Lý thuyết trò chơi tiến hoá, ESS, Replicator | Mỗi thế hệ là N phút mô phỏng; tỉ lệ chiến lược đổi theo chi phí đo được | `Phạt`, `Xác suất bị bắt`, `Chi phí suýt va chạm`, η, đột biến | `Editor/GameEvolution.cs` |
| Affordance (khe > 70 cm là đi được) | Đã có trong hệ thống gốc: xe máy liên tục tìm khe trống ngang đường và lách vào. Chưa nối với bậc nhận thức | `Hành vi xe` → độ bạo dạn | `TrafficSystem.SeekPlace` |
| Chưa làm | Bi kịch tài nguyên chung (lấn làn ngược chiều theo từng người), Dunning–Kruger, cân bằng nội môi rủi ro | | |

---

## 3. Mô hình chi tiết

### 3.1 Bậc nhận thức
- Tỉ lệ mỗi bậc trong quần thể: $\Pi_k = e^{-\tau}\tau^k / k!$ với k = 0, 1, 2; L3 gom tất cả k ≥ 3. Ô *Tỉ lệ ép tay* (bốn số) thay Poisson khi có số > 0.
- Ba "loại" quan sát được của đối thủ: **lơ đễnh** (hành xử như L0: đi), **thận trọng** (như L1: nhường), **hung hăng** (như L2: đi).
- Niềm tin ban đầu của người bậc k về đối thủ:
  - **Level-k**: chắc chắn đối thủ là L(k−1). L1 tin đối thủ lơ đễnh, L2 tin đối thủ thận trọng, L3 tin đối thủ hung hăng.
  - **Cognitive Hierarchy**: đối thủ phân bố Poisson(τ) chuẩn hoá trên các bậc 0..k−1.
  - Khi bật Bayes, prior được trộn thêm `bayesPriorMix` (15%) phân bố đều, để bằng chứng có thể làm niềm tin thay đổi.
- P(đối thủ đi) = P(lơ đễnh) + P(hung hăng).

### 3.2 Quyết định ở ngã tư không đèn
Cách đây `gameLook` (4 s), người lái tìm **đối thủ** trên các nhánh rẽ xung đột với nhánh của mình (cắt ngang hoặc nhập vào cùng lối ra). Thời gian tới vạch được tính bằng khoảng cách / max(v, 2 m/s).

Thứ tự xét quyết định:
1. Có xe **đang ở trong** nhánh xung đột: ai cũng dừng.
2. Hết kiên nhẫn (đã chờ quá `patience` × hệ số riêng 0.7–1.3): chen vào.
3. **L0**: đi, không để ý xe đang tới.
4. Có xe tới trước rõ ràng (sớm hơn > `criticalGap` = 2 s): nhường.
5. Không có ai trong cửa sổ ±2 s: đi.
6. Đối thủ đã **cam kết** (người khác chỉ thấy sau `commitSeen` = 0.4 s, tức thời gian phản ứng): nhường. Cam kết được coi là đáng tin.
7. Còn lại là **trò Chicken**. Với lợi khi đi trước G, mất khi nhường D, chi phí va chạm C (tính bằng giây):
   $$\text{đi} \iff (1-p)G - pC > -D \iff p < \frac{G+D}{G+C}$$
   Mặc định G = 2, D = 2, C = 30, nên ngưỡng là 0.125.

**Cam kết.** Người nhường không có phản hồi nào. Người đi thì giữ quyền vào ngã tư ở "điểm không quay lại" (quãng phanh + 3 m). L2+ (khi bật chìa đầu) giữ sớm hơn, từ `commitTime` = 2.5 s trước vạch, vít ga thêm 10%, và khi đang chờ thì chìa đầu `noseIn` = 0.6 m qua vạch.

**Phanh gấp.** Xe đã cam kết mà thấy có xe trong nhánh xung đột thì phanh nếu còn kịp. Cần phanh mạnh hơn 3 m/s² thì ghi là **phanh gấp** (suýt va chạm).

**Deadlock.** Hai xe cùng đứng nhường nhau hơn 1.5 s.

### 3.3 Bayes
Mỗi bước mô phỏng (0.05 s), người lái quan sát gia tốc x của đối thủ. Xe đang đứng ở vạch được quy ra x = −1.5 (như đang phanh). Quan sát có cộng nhiễu Gauss σ = `bayesNoise`. Likelihood Gauss (σ = 1 m/s²) theo loại:

| Loại | Gia tốc trung bình | P(chìa đầu \| loại) |
|---|---|---|
| Lơ đễnh | 0 | 0.05 |
| Thận trọng | −1.5 | 0.02 |
| Hung hăng | +0.6 | 0.8 |

Cập nhật: $P(\theta) \leftarrow P(\theta)\,L(x\mid\theta)^{\Delta t / \text{bayesRate}}$, rồi chuẩn hoá. Như vậy cứ `bayesRate` = 0.5 s quan sát thì tương đương một lần bằng chứng đầy đủ.

### 3.4 Ảo giác vận tốc–kích thước
- Thuyết tau: góc nhìn $\theta = 2\arctan(w/2d)$, tốc độ giãn nở $\dot\theta = wv/(d^2 + w^2/4)$, thời gian tới va chạm $\tau = \theta/\dot\theta$.
- Ảo giác: $\dot\theta_{\text{cảm nhận}} = \dot\theta\,(S_\text{xe máy}/S)^k$, nên $\tau_{\text{cảm nhận}} = \tau\,(S/S_\text{xe máy})^k$.
- S là cỡ nhìn thấy, $\sqrt{\text{rộng}\times\text{cao}}$: xe máy 0.95 m, ô tô 1.62 m, xe lớn 2.27 m.
- Với k = 1: TTC của ô tô bị cảm nhận dài gấp 1.71 lần, của xe lớn gấp 2.39 lần.
- Ảo giác được dùng ở hai chỗ:
  - **ngã tư**: thời gian xe kia tới vạch, do xe máy ước lượng;
  - **luật chấp nhận khoảng trống** (`gapRuleOn`): xe máy chỉ lách vào trước một xe đang áp sát khi TTC cảm nhận > mức chấp nhận, nội suy từ 3 s (người thận trọng) tới 1.2 s (người liều).
- **Xe lớn**: ô tô có sẵn phóng to (rộng ×1.25, cao ×1.6, dài ×1.75, khoảng 8 m), tăng tốc và phanh bằng 60% ô tô, phanh gấp tối đa 5 m/s² (ô tô và xe máy là 7). Model chỉ là hình tạm.

### 3.5 Vượt đèn đỏ và quy chuẩn miêu tả
Khi cách vạch dưới 12 m và đèn không xanh, mỗi giây người lái xét lại một lần:
- **tự phát**: người vượt (chiến lược, tỉ lệ `violShare`) có xác suất `violRate` = 0.3/s; người tuân thủ có `baseRedRate` = 0.001/s;
- **theo đám đông** (`normsOn`): trong bán kính `normRadius` = 20 m, đếm những người đang gặp đèn đỏ (đang đứng chờ hoặc đang vượt). Nếu có ≥ `normMinSeen` = 2 người như vậy và tỉ lệ đang vượt ≥ ngưỡng riêng θᵢ (rút đều trong [0.15, 1]) thì người này đi theo.

Một **đợt vượt** là số xe vượt trên cùng một hướng trong cùng một pha đỏ.

### 3.6 Tiến hoá (replicator)
- Mỗi thế hệ: mô phỏng `egtMinutes` phút với tỉ lệ chiến lược hiện tại, rồi đo **chi phí trung bình mỗi lượt** của từng chiến lược (đơn vị: giây).
  - Tuân thủ / vượt đèn: thời gian chờ đèn đỏ + P(bị bắt) × phạt × số lần vượt + chi phí suýt va chạm × (số lần phanh gấp + số lần vào ngã tư với PET < 1 s). Tất cả chia cho số lần qua vạch dừng.
  - L0..L3: thời gian chờ ở ngã tư + chi phí suýt va chạm × số lần suýt va chạm. Chia cho số lượt vào ngã tư.
- Cập nhật:
  $$x_i \leftarrow \frac{x_i\,e^{-\eta(c_i-\bar c)}}{\sum_j x_j\,e^{-\eta(c_j-\bar c)}}, \qquad x_i \leftarrow (1-\mu)x_i + \mu/n$$
  Chiến lược không có mẫu nào trong thế hệ thì giữ chi phí trung bình, tức không đổi.
- Chạy từ cửa sổ (nút *Chạy N thế hệ*, ở chế độ Edit; chạy xong scene được mở lại từ đĩa) hoặc bằng batch (mục 4).

### 3.7 Các đại lượng đo
| Đại lượng | Định nghĩa |
|---|---|
| Lượt / có tranh chấp | Một lần xe vào nhánh rẽ của ngã tư. Có tranh chấp nếu trong lượt đó có đối thủ trong cửa sổ ±2 s |
| Thắng / nhường | Tính so với đối thủ tranh chấp cuối cùng: thắng nếu mình cam kết khi đối thủ chưa cam kết. Đếm theo từng lượt của từng xe, nên hai chiều **không đối xứng**: A có thể được tính thắng B trong khi B không coi đó là tranh chấp |
| PET | Post-encroachment time: từ lúc xe cuối cùng rời một nhánh xung đột tới lúc xe này vào nhánh của mình. 0 nghĩa là nhánh xung đột vẫn còn xe. Nguy hiểm khi dưới `petSerious` = 1 s |
| Phanh gấp | Xe đã cam kết phải phanh > 3 m/s² vì có xe trong ngã tư |
| Chạm nhau | Hai tâm xe gần hơn tổng nửa bề rộng (đo `measure` của hệ thống gốc; trong Play mặc định tắt) |
| Tạt đầu | Xe máy chủ động dịch ngang vào cột của một ô tô / xe lớn đang áp sát (tốc độ tiếp cận > 0.3 m/s, trong vòng 30 m). Nguy hiểm khi TTC thật < 1.5 s |

---

## 4. Thí nghiệm batch

Đóng Unity Editor trước khi chạy (một project chỉ mở được một lần). Mẫu lệnh, chạy từ thư mục gốc repo:

```bash
"C:\Program Files\Unity\Hub\Editor\6000.4.8f1\Editor\Unity.exe" -batchmode -quit -projectPath Unity \
    -executeMethod GameExperiment.<Tên> [tham số] -logFile Unity_logs/game.log
```

Kết quả nằm trong `Unity_logs/game/`.

| Tên | Làm gì | Tham số (mặc định) | File ra |
|---|---|---|---|
| `RunScenarios` | Cặp xe cùng tới ngã tư cho 9 cặp bậc × Bayes tắt/bật, hai trường hợp (cùng lúc, và B gần vạch hơn 6 m) | `-gameArea xroad`, `-gameModel ch` (CHM; mặc định là Level-k) | `scenarios.txt` |
| `RunSweep` | Traffic ngẫu nhiên, quét τ × seed; chạy một lần tắt mô hình làm đối chứng | `-gameTaus 0.5,1,1.5,2,3` `-gameSeeds 1,2,3` `-gameMinutes 10` `-gameCount 40` `-gameEvents` (thêm CSV từng sự kiện) | `sweep.csv`, `sweep.txt`, `events_seed*_tau*.csv` |
| `RunIllusionJunction` | Xe máy L1 vs ô tô / xe lớn L0 tới trước Δ = 0.5…4 s; quét k | `-gameKs 0,0.5,1` | `illusion_junction.csv/.txt` |
| `RunIllusion` | Đường thẳng `road2`: tạt đầu trước ô tô / xe lớn. Ô tô chạy tới 60 km/h, xe máy tới 35 km/h | `-gameKs` `-gameSeeds` `-gameMinutes 10` `-gameCount 40` `-gameCarShare 0.3` `-gameBigShare 0.5` | `illusion.csv/.txt` |
| `RunNorms` | `xroad_sig`: 6 cấu hình (đối chứng không ai vượt, chỉ tự phát / có quy chuẩn × tỉ lệ người vượt) | `-gameSeeds 1,2,3` `-gameMinutes 15` `-gameCount 30` | `norms.csv/.txt` |
| `RunEvolution` | Tiến hoá. Chế độ `red` quét P(bị bắt); chế độ `levels` cho L0..L3 | `-egtMode red\|levels` `-egtCatch 0,0.1,0.3,0.6` `-egtGens 20` `-egtMinutes 3` `-gameCount 50` `-egtStart 0.1` `-egtNearMiss` `-egtFine` `-egtNoNorms` | `evolution_*.csv`, `evolution_*.txt` |
| `RunBaseline` | Tắt mô hình, chạy 120 s. Phải ra đúng số của bản release | | `baseline.txt` |
| `RunShots` | Ảnh màu theo bậc (chạy **không** kèm `-quit`) | | `Unity_logs/shots/game_*.png` |

### 4.1 Cột của CSV sự kiện (mỗi dòng là một lượt vào ngã tư)
`t_s` thời điểm · `vehicle` chỉ số xe trong pool · `kind` bike/car · `level` · `rival_level` (−1 nếu không có tranh chấp) · `contested` · `won` · `gave_way` · `wait_s` thời gian đứng chờ · `flips` số lần đổi giữa đi/nhường · `p_rival_goes` niềm tin lúc quyết định · `deadlock` · `emergency_brake` · `forced` hết kiên nhẫn phải chen · `pet_s` · `link` chỉ số nhánh rẽ.

### 4.2 Cột của CSV tiến hoá
`generation` · `share_*` tỉ lệ **trước** thế hệ đó (dòng cuối là tỉ lệ sau thế hệ cuối) · `cost_s_*` chi phí đo được · `samples_*` số lượt làm mẫu. Chi phí của chiến lược có ít mẫu rất nhiễu, nên luôn xem kèm cột `samples_*`.

---

## 5. Kết quả mẫu (30/11/2026, tham số mặc định)

Các số dưới đây để minh hoạ prototype làm được gì, chưa phải kết luận nghiên cứu. Mỗi số chỉ dựa trên 1–4 seed.

1. **Cặp xe ở ngã tư** (Level-k):
   - L1 nhường L0 và L2;
   - L2 vs L2: một xe phải phanh gấp;
   - L1 vs L1 và L3 vs L3 khi tắt Bayes: deadlock khoảng 8–12 s rồi hết kiên nhẫn mới chen; bật Bayes thì hết deadlock (một bên đọc được tín hiệu "đang phanh" của bên kia rồi đi);
   - L2 khi bật Bayes nhận ra người lơ đễnh và nhường.
2. **Quét τ** (40 xe, 10 phút): khi τ tăng thì tốc độ trung bình giảm (tắt mô hình 25.0 km/h, τ cao khoảng 22.5 km/h), deadlock và số lần phải chen tăng. L2 thắng 70–80% số lần tranh chấp. L1 chờ lâu nhất (4–6 s mỗi lượt). Số lượt vào ngã tư với PET < 1 s: 27% khi τ = 0.5 (nhiều L0), 10% khi τ = 2.5 (riêng số này mới chạy 1 seed).
3. **Ảo giác ở ngã tư**: xe máy L1 gặp xe lớn tới trước Δ giây. k = 0: xe máy luôn nhường. k = 1: xe máy cắt ngang đầu xe lớn khi Δ ≤ 2 s; với Δ = 1.5 s và 2 s thì PET chỉ còn 0.2 s và 0.0 s, xe lớn phải phanh 5 m/s². Với ô tô (×1.71) chỉ xảy ra khi Δ = 0.5 s.
4. **Đường thẳng**: tạt đầu thật sự hiếm (khoảng 5 lần/giờ trước ô tô, khoảng 2 lần/giờ trước xe lớn). Luật chấp nhận khoảng trống làm giảm tạt đầu nguy hiểm trước ô tô, nhưng ảnh hưởng của k chìm trong nhiễu. Cần đường đông hơn, chạy lâu hơn.
5. **Quy chuẩn miêu tả** (`xroad_sig`, 30 xe, 15 phút, 10% người vượt): chỉ có vượt tự phát thì 8 / 45 / 15 lần vượt (3 seed); bật quy chuẩn thì 43 / 47 / 61 lần, số đợt có ≥ 3 xe tăng từ 0 / 2 / 0 lên 6 / 4 / 9. Với 25% người vượt, có đợt tới 7 xe.
6. **Tiến hoá vượt đèn** (phạt quy đổi 60 s, xuất phát từ 10%): P(bị bắt) = 0 hoặc 0.1 thì người vượt lên 99% (thành ESS); P = 0.3 thì 76%; P = 0.6 thì còn 2%.
7. **Tiến hoá L0..L3** (`xroad`): chi phí suýt va chạm 10 s thì L0 chiếm 90%, vì ai cũng kịp tránh xe đã ở trong ngã tư nên liều rất rẻ; 60 s thì L2 + L3 chiếm khoảng 96%; 200 s thì kết quả lẫn lộn và rất nhiễu.

---

## 6. Giới hạn đã biết

- **Hình học**: mỗi xe đi trên một làn (có thêm vị trí ngang). Nhánh rẽ ở ngã tư là đường cong cố định. Va chạm chỉ đo bằng khoảng cách tâm. Không có người đi bộ.
- **Tâm lý**: các loại, likelihood, ngưỡng là giả định có ghi rõ trong code, chưa hiệu chỉnh. Bậc nhận thức chỉ dùng ở ngã tư. Việc lách tìm khe trên đường vẫn theo "độ bạo dạn" của hệ thống gốc, chưa phụ thuộc bậc.
- **Bật mô hình làm thay đổi cả luật lách**: khi `gameOn`, luật chấp nhận khoảng trống (mục 3.4) cũng chạy ở ngã tư. Vì vậy so sánh "bật / tắt mô hình" là so cả hai thứ.
- **Khu `xroad_sig`**: khi bật mô hình, tốc độ trung bình chỉ 6–12 km/h, kể cả khi không ai vượt đèn (ngã tư hay bị ùn). Chưa tìm nguyên nhân.
- **Thống kê**: nhiều kết quả dao động mạnh theo seed. Nên chạy ≥ 5 seed và báo cáo khoảng dao động. Mỗi thế hệ tiến hoá ngắn (3–4 phút, 30–50 xe) nên chi phí của các chiến lược hiếm rất nhiễu.
- **Hiệu năng**: phần quyết định ở ngã tư quét qua mọi xe, chi phí tăng theo bình phương số xe. Ổn với vài chục xe, không hợp với tải 1000 xe của bản đồ mẫu.
- **Chưa làm**: bi kịch tài nguyên chung (lấn làn ngược chiều theo từng người; code có sẵn chỉ là một công tắc chung cho mọi xe), Dunning–Kruger, cân bằng nội môi rủi ro.

## 7. Sửa và mở rộng

- Toàn bộ phần mô hình: [Unity/Assets/Hanoi/Runtime/TrafficGame.cs](../Unity/Assets/Hanoi/Runtime/TrafficGame.cs). Phần đầu file mô tả từng cơ chế, mỗi tham số có tooltip. `TrafficSystem.cs` chỉ gọi vào qua vài điểm, mỗi điểm được đánh dấu `Plan GAME`.
- Thí nghiệm: [GameExperiment.cs](../Unity/Assets/Hanoi/Editor/GameExperiment.cs). Muốn thêm thí nghiệm thì chép một hàm `Run…`: mở scene, đặt tham số, `Restart()` hoặc `SpawnPair()`, `Simulate()`, đọc `sys.gameStats`.
- Tiến hoá: [GameEvolution.cs](../Unity/Assets/Hanoi/Editor/GameEvolution.cs). Chiến lược mới thì thêm vào `Mode` và `Costs`.
- Cửa sổ: [TrafficGameWindow.cs](../Unity/Assets/Hanoi/Editor/TrafficGameWindow.cs).
