# BÁO CÁO THỰC HÀNH CHƯƠNG 5: gRPC TRONG HỆ THỐNG PHÂN TÁN (`ClinicQueueSystem`)

**Đề tài 09:** Hệ thống đặt lịch khám và quản lý hàng đợi  
**Nền tảng:** C#, .NET 10 (ASP.NET Core Minimal APIs + Kestrel HTTP/2 + gRPC), Windows  

---

## 1. Tóm tắt triển khai kỹ thuật (Câu 1 – Câu 4)

1. **Câu 1 — Mở rộng hợp đồng `protos/queue.proto` với Unary RPC `GetAppointmentHistory`:**
   - Định nghĩa RPC `GetAppointmentHistory(GetAppointmentHistoryRequest) returns (GetAppointmentHistoryResponse)` nhận `patient_id` và trả về danh sách các lượt khám (`appointment_id`, `doctor_id`, `doctor_name`, `specialty`, `room_number`, `appointment_date`, `ticket_number`, `status`, `reason`).
   - Triển khai trên `QueueGrpcService` (host tại cổng HTTP/2 `5051` trong `Appointment.Api`) dùng chung dữ liệu `ClinicDataStore`.
   - Kiểm thử thành công trên `Patient.Client` với bệnh nhân mẫu `88888888-8888-8888-8888-888888888888` (trả về 3 lịch sử khám).

2. **Câu 2 — Server Streaming RPC `WatchQueueUpdates`:**
   - Định nghĩa RPC `WatchQueueUpdates(WatchQueueUpdatesRequest) returns (stream QueueUpdateMessage)`.
   - Server sử dụng `IAsyncEnumerable<QueueUpdateMessage>` (`yield return` kết hợp `await Task.Delay(...)` và `[EnumeratorCancellation] CancellationToken`) và `await foreach` để đẩy tuần tự 4 trạng thái thực tế: `Đang chờ` (`WAITING`) → `Sắp đến lượt` (`NEAR_TURN`) → `Đang gọi vào phòng` (`CALLING`) → `Hoàn thành` (`COMPLETED`).
   - Client đọc liên tục qua `call.ResponseStream.MoveNext(cts.Token)` và hỗ trợ hủy chủ động qua `CancellationTokenSource`.

3. **Câu 3 — Đo hiệu năng REST (`POST /api/appointments`) vs gRPC (`CreateAppointment`):**
   - Tạo project đo kiểm độc lập `src/Clinic.Benchmark` chạy trên Windows, thực hiện warm-up 5 requests và đo **100 lần gọi liên tiếp** với cùng dữ liệu đầu vào/đầu ra.

4. **Câu 4 — Thiết kế hợp đồng gRPC cho Dịch vụ Thông báo (`protos/notification.proto`):**
   - Thiết kế đầy đủ `NotificationService` với 2 RPC: Unary `SendNotification` và Server Streaming `WatchNotifications`.

---

## 2. Câu 2 — So sánh Debug Server Streaming RPC vs Unary RPC

Trong quá trình phát triển và gỡ lỗi trên Visual Studio / VS Code / Terminal, **Server Streaming RPC** phức tạp hơn đáng kể so với **Unary RPC** ở 5 điểm cốt lõi:

| Khía cạnh | Unary RPC (`GetAppointmentHistory`) | Server Streaming RPC (`WatchQueueUpdates`) |
|:---|:---|:---|
| **1. Vòng đời kết nối (Connection Lifecycle)** | Ngắn hạn, theo mô hình Request–Response 1–1. Kết nối hoàn tất ngay khi server `return Task.FromResult(...)`. | Dài hạn (Long-lived HTTP/2 stream). Stream chỉ đóng khi server thoát vòng lặp `WriteAsync`, ném `RpcException`, hoặc client hủy/ngắt kết nối. |
| **2. Đặt Breakpoint & Stepping** | Đặt breakpoint tại hàm xử lý trên server hoặc ngay sau `await client.MethodAsync()` là thấy toàn bộ dữ liệu đầu vào/đầu ra. | Breakpoint bên trong vòng lặp `await foreach` / `while (await MoveNext(...))` bị kích hoạt nhiều lần; nếu dừng lâu tại breakpoint của server, client có thể hết hạn `Deadline`/`CancellationToken` gây đứt luồng debug. |
| **3. Xử lý hủy (`CancellationToken`)** | Hủy chủ yếu xảy ra nếu request chưa xử lý xong trước timeout. | Rất thường xuyên (bệnh nhân đóng màn hình chờ trước khi tới lượt). Server **bắt buộc** truyền `context.CancellationToken` vào `Task.Delay`, truy vấn bất đồng bộ và `responseStream.WriteAsync(...)` để giải phóng tài nguyên ngay lập tức, tránh rò rỉ bộ nhớ/luồng nền. |
| **4. Thứ tự gói tin (Message Ordering)** | Chỉ có 1 thông điệp trả về nên không cần quan tâm thứ tự nhiều gói. | gRPC trên HTTP/2 đảm bảo thứ tự FIFO trong cùng một stream, nhưng không cho phép gọi `WriteAsync` đồng thời từ nhiều thread trên cùng một `IServerStreamWriter` (phải tuần tự hóa hoặc dùng `Channel<T>`). |
| **5. Xử lý lỗi giữa chừng (Mid-stream Errors)** | Lỗi luôn đi kèm mã HTTP/gRPC status ngay từ đầu response (chưa có dữ liệu trả về). | Server có thể đã gửi thành công 2 bản tin (`WAITING`, `NEAR_TURN`) rồi mới gặp lỗi ở bản tin thứ 3. Lúc này client đã xử lý một phần dữ liệu trước khi nhận `RpcException` ở phần **HTTP/2 Trailers** (`grpc-status`), nên phía client phải thiết kế cơ chế phục hồi/re-sync trạng thái an toàn. |

---

## 3. Câu 3 — Kết quả Benchmark thực tế REST vs gRPC (100 lần gọi)

### 3.1. Số liệu đo thực tế trên máy Windows (`.NET 10`, `localhost`)
- **Warm-up:** 5 requests mỗi kênh.
- **Số lần đo:** 100 requests liên tiếp (`POST /api/appointments` HTTP/1.1 JSON vs `QueueService.CreateAppointment` HTTP/2 Protobuf).

```text
+------------------------+--------------+--------------+--------------+---------------+---------------+
| Kênh giao tiếp         | Tổng TG (ms) | TB (ms/req)  | p95 (ms)     | Req (B/req)   | Res (B/req)   |
+------------------------+--------------+--------------+--------------+---------------+---------------+
| REST (JSON / HTTP1.1)  |       131.65 |        1.199 |        1.581 |         284.0 |         388.3 |
| gRPC (Protobuf/HTTP2)  |       175.31 |        1.732 |        2.411 |         196.0 |         264.9 |
+------------------------+--------------+--------------+--------------+---------------+---------------+
```

- **Tổng dung lượng dữ liệu trao đổi (Req + Res) cho 100 requests:**
  - **REST (JSON):** `67,234 bytes`
  - **gRPC (Protobuf):** `46,093 bytes`
  - **Mức tiết kiệm băng thông của gRPC/Protobuf:**
    - Request Payload: giảm **30.99%** (`284 B` → `196 B`)
    - Response Payload: giảm **31.78%** (`388 B` → `265 B`)
    - Tổng cộng: giảm **31.44%**

### 3.2. Giải thích nguyên nhân kỹ thuật

1. **JSON Text vs Protobuf Binary (Giải thích chênh lệch Payload -31.44%):**
   - **REST (JSON)** truyền dữ liệu dạng văn bản thuần (UTF-8) lặp lại toàn bộ tên khóa (`"appointmentId"`, `"patientId"`, `"doctorName"`, `"ticketNumber"`,...) cùng các ký tự phân tách `{`, `"`, `:`, `,` trong mọi request/response.
   - **gRPC (Protobuf)** mã hóa dữ liệu ở dạng nhị phân (binary) dựa trên **Field Tag số nguyên** (`1`, `2`, `3`...) đã thỏa thuận trước trong `queue.proto` và dùng mã hóa độ dài biến đổi (**Varint** cho kiểu `int32`), loại bỏ hoàn toàn tên trường dạng chuỗi, giúp kích thước gói tin nhỏ hơn ~31.4% ngay cả với payload chỉ ~200–400 bytes.

2. **HTTP/1.1 vs HTTP/2 Multiplexing & Serialization Overhead (Giải thích thời gian thực thi trên `localhost`):**
   - Trong bài đo **gọi tuần tự từng request (`for` + `await`)** trên `localhost` (độ trễ mạng gần như 0 ms), HTTP/2 **không phát huy được ưu thế Multiplexing** (ghép nhiều request song song trên cùng một kết nối TCP). Trong khi đó, mỗi request gRPC qua HTTP/2 có thêm chi phí xử lý frame HTTP/2, nén header HPACK và bước parse `Guid.TryParse` / khởi tạo message Protobuf ở service wrapper, khiến thời gian trung bình cao hơn REST tuần tự một chút (`1.732 ms` so với `1.199 ms`, p95 `2.411 ms` so với `1.581 ms`).
   - **Trong môi trường phân tán thực tế (gọi đồng thời nhiều luồng giữa Microservices hoặc mạng WAN/4G):**
     - **HTTP/1.1** bị nghẽn **Head-of-Line (HoL) blocking** và phải mở nhiều kết nối TCP song song (tốn RAM & bắt tay TCP/TLS).
     - **HTTP/2** của gRPC cho phép **Multiplexing** hàng trăm luồng song song trên **1 kết nối TCP duy nhất**, kết hợp nén header **HPACK** và payload Protobuf nhỏ hơn >31%, giúp thông lượng (throughput) và độ trễ đuôi (p95/p99) vượt trội rõ rệt so với REST.

---

## 4. Câu 4 — Giải thích thiết kế hợp đồng `protos/notification.proto`

File `protos/notification.proto` định nghĩa `NotificationService` với 2 thủ tục RPC phục vụ bối cảnh thực tế tại bệnh viện/phòng khám:

### 4.1. Unary RPC: `SendNotification(SendNotificationRequest) returns (SendNotificationResponse)`
- **Bối cảnh sử dụng:** Khi bác sĩ nhấn "Gọi bệnh nhân tiếp theo", hệ thống hủy lịch đột xuất, hoặc Job nhắc lịch trước giờ khám muốn gửi một thông báo tới đúng 1 bệnh nhân qua kênh cụ thể (`SMS`, `EMAIL`, `MOBILE_PUSH`, `IN_APP`).
- **Lý do chọn Unary RPC:**
  - Đây là tác vụ **một lần, hướng sự kiện kích hoạt (command/trigger)**: Client (ví dụ `Queue.Worker` hoặc `Appointment.Api`) gửi 1 yêu cầu và cần nhận ngay **1 phản hồi xác nhận duy nhất** (`notification_id`, `accepted`, `delivery_status`, `error_message`) để biết thông báo đã được tiếp nhận/gửi đi hay gặp lỗi để retry.
  - Không cần duy trì kết nối stream lâu dài giữa các service gửi lệnh nội bộ.

### 4.2. Server Streaming RPC: `WatchNotifications(WatchNotificationsRequest) returns (stream NotificationEvent)`
- **Bối cảnh sử dụng:**
  - **Ứng dụng bệnh nhân:** Bệnh nhân mở màn hình theo dõi trên điện thoại (truyền `patient_id`) để nhận mọi cảnh báo sắp tới lượt, gọi số, hoặc thông báo trễ giờ do ca cấp cứu.
  - **Màn hình TV / Bảng điện tử phòng chờ & Quầy tiếp đón:** Truyền `department_id` để liên tục hiển thị các lượt gọi số mới nhất của khoa/phòng khám.
- **Lý do chọn Server Streaming RPC:**
  - Tần suất sự kiện **không cố định và bất đồng bộ** (do bác sĩ hoàn thành ca khám bất kỳ lúc nào).
  - Nếu dùng Unary RPC, client phải **polling** liên tục (gây lãng phí tài nguyên server và độ trễ cập nhật). Với **Server Streaming**, client chỉ mở **1 kết nối HTTP/2 duy nhất** kèm bộ lọc (`patient_id` / `department_id`) và server chủ động đẩy (`push`) ngay lập tức mỗi khi có `NotificationEvent` mới, đảm bảo trải nghiệm thời gian thực với chi phí băng thông tối thiểu.
