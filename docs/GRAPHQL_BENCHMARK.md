# BÁO CÁO ĐÁNH GIÁ & SO SÁNH HIỆU NĂNG: REST API vs GRAPHQL API (`ClinicQueueSystem`)

## 1. Mục tiêu & Kịch bản đo kiểm
Thử nghiệm so sánh trực tiếp hai cách tiếp cận truy vấn danh sách bác sĩ trên dịch vụ `Appointment.Api` (.NET 10 Minimal API, chạy cục bộ tại `http://localhost:5001`) bằng ứng dụng `Patient.Client`:

- **(a) REST API (`GET /doctors`):** Trả về toàn bộ danh sách 4 bác sĩ mock với đầy đủ 6 thuộc tính (`id`, `fullName`, `specialty`, `roomNumber`, `isActive`, `maxDailyPatients`).
- **(b) GraphQL API (`POST /graphql`):** Gửi truy vấn tối giản `{ doctors { id name } }` thông qua bộ thực thi `SimpleGraphqlExecutor`, chỉ yêu cầu đúng 2 trường cần hiển thị.

**Phương pháp đo:**
- Thực hiện 1 lượt warm-up cho mỗi kênh (ổn định kết nối `HttpClient` và JIT compilation).
- Thực hiện **10 request liên tiếp** cho mỗi phương thức, đo tổng thời gian bằng `System.Diagnostics.Stopwatch` và tổng dung lượng payload UTF-8 bytes nhận được (`ReadAsByteArrayAsync()`).

---

## 2. Kết quả đo thực tế trên máy

```text
Số lượng request mỗi phương thức: 10 lần liên tiếp
+------------------------+-------------------+-------------------+--------------------+--------------------+
| Phương thức            | Tổng TG (ms)      | TB / req (ms)     | Tổng Payload (B)   | TB / req (bytes)   |
+------------------------+-------------------+-------------------+--------------------+--------------------+
| REST (GET /doctors)    |             12.12 |              1.21 |               6710 |              671.0 |
| GraphQL (id, name)     |             14.77 |              1.48 |               3150 |              315.0 |
+------------------------+-------------------+-------------------+--------------------+--------------------+
=> Mức giảm kích thước payload của GraphQL so với REST: 53.06%
```

| Chỉ số | REST (`GET /doctors`) | GraphQL (`{ doctors { id name } }`) | Chênh lệch |
|:---|---:|---:|:---|
| **Tổng thời gian (10 req)** | `12.12 ms` | `14.77 ms` | GraphQL chậm hơn `+2.65 ms` (~`+21.9%`) |
| **Trung bình / request** | `1.21 ms` | `1.48 ms` | `+0.27 ms / req` |
| **Tổng Payload (10 req)** | `6,710 bytes` | `3,150 bytes` | GraphQL nhẹ hơn `-3,560 bytes` |
| **Payload / request** | `671.0 bytes` | `315.0 bytes` | **Giảm 53.06% dung lượng truyền tải** |

---

## 3. Phân tích nguyên nhân kỹ thuật

### 3.1. Vì sao kích thước Payload của GraphQL giảm tới 53.06%? (Vấn đề Over-fetching của REST)
- Với **REST (`GET /doctors`)**, server luôn tuần tự hóa (serialize) toàn bộ cấu trúc đối tượng `Doctor` cố định gồm `id`, `fullName`, `specialty`, `roomNumber`, `isActive`, `maxDailyPatients` (và nếu mở rộng thêm tiểu sử, bằng cấp, lịch làm việc thì payload còn phình to hơn nữa). Khi màn hình phía client chỉ cần dựng một dropdown chọn tên bác sĩ (`id` + `name`), các trường còn lại đều bị dư thừa (**over-fetching**).
- Với **GraphQL (`POST /graphql`)**, cơ chế **field projection** trong `SimpleGraphqlExecutor` chỉ đóng gói đúng 2 khóa `id` và `name` vào JSON trả về. Dù có thêm lớp vỏ `{ "data": { "doctors": [...] } }`, kích thước mỗi response vẫn giảm từ `671 bytes` xuống còn `315 bytes` (tiết kiệm **53.06%** băng thông).

### 3.2. Vì sao trên payload nhỏ, GraphQL hơi chậm hơn REST (+0.27 ms/req)? (Overhead xử lý của GraphQL)
Trên mạng nội bộ `localhost` với tập dữ liệu nhỏ (4 bác sĩ), chi phí truyền tải mạng gần như bằng 0, nên độ trễ chủ yếu phản ánh chi phí CPU phía server và client:
1. **HTTP Method & Request Body:** `GET /doctors` không có request body; trong khi `POST /graphql` phải đóng gói JSON `{ "query": "..." }` ở client, gửi lên server và giải tuần tự hóa (`GraphqlRequest`) bằng `System.Text.Json`.
2. **Parsing & AST Construction:** Mỗi request GraphQL phải đi qua các bước `Tokenize()` → `ParseSelectionSet()` đệ quy để dựng cây `GraphqlFieldNode` và kiểm tra tính hợp lệ của cú pháp.
3. **Dynamic Object Allocation:** `REST` serialize trực tiếp `List<Doctor>` với cấu trúc kiểu tĩnh đã được tối ưu sẵn bởi `System.Text.Json`, trong khi `GraphQL` phải cấp phát các `Dictionary<string, object?>` động cho từng bản ghi và duyệt `switch` theo tên trường.

### 3.3. Khi nào GraphQL vượt trội hơn REST cả về thời gian lẫn băng thông?
- **Trong kịch bản dữ liệu lớn hoặc màn hình Dashboard phức tạp (xem Bài 4 — `docs/clinic_dashboard_schema.graphql`):**
  - Nếu dùng REST truyền thống, để dựng màn hình điều phối phòng khám, client thường gặp bài toán **N+1 requests** hoặc nhiều round-trip tuần tự (`GET /doctors` → gọi lặp `GET /doctors/{id}/slots` và `GET /queues/{doctorId}` cho từng bác sĩ), làm tổng thời gian chờ mạng tăng theo cấp số nhân và phát sinh lượng lớn dữ liệu dư thừa.
  - Khi đó, GraphQL gộp toàn bộ vào **1 HTTP request duy nhất** và loại bỏ hoàn toàn over-fetching trên hàng trăm/nghìn bản ghi. Lợi ích tiết kiệm băng thông mạng (đặc biệt trên mạng 4G/mobile) và giảm số lượt round-trip sẽ lớn hơn gấp nhiều lần chi phí parsing chỉ khoảng ~`0.27 ms` ở phía server.

---

## 4. Kết luận khuyến nghị cho `ClinicQueueSystem`
- **Giữ REST + SignalR** cho các thao tác nghiệp vụ ghi đơn giản và phản hồi tức thì (`POST /appointments`, `DELETE /appointments/{id}`, health check, đồng bộ trạng thái đơn lẻ) vì độ trễ tối ưu và tận dụng tốt HTTP caching / status codes (`400`, `404`, `201`).
- **Áp dụng GraphQL** cho các màn hình tổng hợp nhiều quan hệ lồng nhau hoặc đa dạng thiết bị client (như màn hình **Admin / Doctor Dashboard** hoặc Mobile Client cần tiết kiệm dữ liệu di động).
