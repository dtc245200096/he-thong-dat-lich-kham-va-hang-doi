# TÓM TẮT DỰ ÁN & BÀN GIAO NGỮ CẢNH (PROJECT HANDOFF SUMMARY)

> **Mục đích file này:** Cung cấp toàn cảnh kiến trúc, phạm vi đã triển khai, cấu trúc mã nguồn và các việc cần làm tiếp theo để bất kỳ AI Agent hoặc thành viên nào mới tham gia có thể nắm bắt ngay lập tức và tiếp tục phát triển đúng hướng.

---

## 1. Thông tin chung về Dự án
- **Tên đề tài:** Đề tài 09 - Hệ thống đặt lịch khám và quản lý hàng đợi (`ClinicQueueSystem`)
- **Môn học:** Phát triển ứng dụng phân tán (Distributed Application Development)
- **Công nghệ cốt lõi:** C#, .NET 10 (`net10.0`), ASP.NET Core Minimal API, SignalR, RabbitMQ, PostgreSQL, Docker & Docker Compose.
- **Repository GitHub:** `https://github.com/dtc245200096/he-thong-dat-lich-kham-va-hang-doi.git` (Branch: `main`)
- **Trạng thái Git hiện tại:** Đã đồng bộ hoàn toàn (`working tree clean`), commit mới nhất là `11da730`.

### Lịch sử các mốc đã hoàn thành (Git Commits)
1. `50934fc` — Khởi tạo khung Solution, 5 projects .NET 10, `Shared.Contracts`, Dockerfiles, `docker-compose.yml`, tài liệu `README.md` & `docs/ARCHITECTURE.md`.
2. `201721a` — Bổ sung dữ liệu mock (thêm bác sĩ thứ 4), endpoint `GET /doctors/{id}`, validation đầu vào (`400 BadRequest`), xử lý `404 NotFound` và DTO lỗi chuẩn `ApiErrorResponse` ở cả API và Client.
3. `11da730` — Tích hợp SignalR real-time (`QueueHub`, Groups theo `Appointment_{id}`), xử lý trạng thái lỗi `Failed`, kiểm thử đồng thời 2 lịch khám (Concurrency & Isolation), xử lý mất kết nối (`WithAutomaticReconnect` + Re-join Group + REST Reconciliation).

---

## 2. Kiến trúc tổng thể & Mức độ hoàn thiện hiện tại

### Sơ đồ kiến trúc mục tiêu (Target Distributed Architecture)
```text
[Patient.Client] ──(HTTP REST)──> [Appointment.Api] ──> [PostgreSQL]
       ▲                                  │
       │                          (RabbitMQ Event)
  (SignalR Push)                          ▼
       │                             [RabbitMQ]
       │                                  │
[Notification.Service] <──(Event)── [Queue.Worker] ──> [PostgreSQL]
```

### ⚠️ Lưu ý cực kỳ quan trọng về trạng thái thực tế hiện nay (As-Is State)
Dự án đang phát triển theo lộ trình từng buổi học (từ cơ bản đến phân tán hoàn chỉnh):
- **Đã hoạt động hoàn chỉnh ở mức In-Memory + REST + SignalR:** `Appointment.Api` và `Patient.Client` đã chạy được trọn vẹn luồng đặt lịch và nhận thông báo thời gian thực. Để kiểm thử nhanh SignalR trước khi tích hợp RabbitMQ, `Appointment.Api` đang **tạm thời host trực tiếp `QueueHub` (`/hubs/queue`) và dùng `Task.Run` mô phỏng worker nền (delay 2.5s)**.
- **Chưa tích hợp (đang ở dạng khung chờ các buổi học tiếp theo):**
  - **Database thực tế (PostgreSQL / EF Core):** Hiện vẫn dùng `List` và `ConcurrentDictionary` trong bộ nhớ của `Appointment.Api`.
  - **RabbitMQ (`RabbitMQ.Client`):** `Appointment.Api` chưa publish message thật; `Queue.Worker` và `Notification.Service` chưa kết nối RabbitMQ.
  - **Chuyển luồng real-time sang `Notification.Service`:** Khi tích hợp RabbitMQ ở Phase 3/4, luồng xử lý nền `Task.Run` và `QueueHub` ở `Appointment.Api` cần được tách sang `Queue.Worker` -> RabbitMQ -> `Notification.Service`.

---

## 3. Cấu trúc Solution & Chi tiết từng Project

File Solution: `ClinicQueueSystem.sln` và `ClinicQueueSystem.slnx`.

| Project | Loại | Trạng thái hiện tại | Chi tiết các thành phần đã có |
|:---|:---|:---|:---|
| `src/Shared.Contracts` | Class Library | **Hoàn thiện cơ bản** | - **Enums:** `AppointmentStatus` (`Pending`, `Confirmed`, `InProgress`, `Completed`, `Cancelled`, `Failed`).<br>- **Models:** `Patient`, `Doctor`, `TimeSlot`, `Appointment`, `QueueTicket`.<br>- **DTOs:** `CreateAppointmentRequest`, `QueueStatusResponse`, `ApiErrorResponse`, `AppointmentStatusNotification`.<br>- **Events (sẵn sàng cho RabbitMQ):** `AppointmentCreatedEvent`, `QueueTicketGeneratedEvent`, `QueueUpdatedEvent`. |
| `src/Appointment.Api` | Minimal API + SignalR | **Đang chạy tốt (In-Memory Mock)** | - **Endpoints:** `GET /`, `GET /doctors`, `GET /doctors/{id:guid}`, `GET /doctors/{id:guid}/slots`, `POST /appointments`, `GET /appointments/{id:guid}`, `DELETE /appointments/{id:guid}`, `GET /queues/{doctorId:guid}`.<br>- **SignalR Hub (`Hubs/QueueHub.cs`):** `JoinDoctorQueue`, `LeaveDoctorQueue`, `JoinAppointmentGroup`, `LeaveAppointmentGroup`.<br>- **Mock Data:** 4 bác sĩ (`1111...` đến `4444...`), 8 khung giờ, 1 lịch mẫu (`9999...`).<br>- **Nghiệp vụ mô phỏng trong `POST /appointments`:** Validate 400, kiểm tra 404, tạo lịch `Pending`, chạy `Task.Run` 2.5s -> phát `Failed` nếu `Reason` chứa `"fail"`/`"loi"`/`"error"`, ngược lại cấp STT tuần tự (`Interlocked.Increment`) -> `Confirmed` và bắn SignalR `ReceiveAppointmentStatus` vào `Appointment_{id}` + `ReceiveQueueUpdate` vào `DoctorQueue_{doctorId}`. |
| `src/Patient.Client` | Console App (.NET 10) | **Hoàn thiện luồng test Phase 1 & SignalR** | - Đã cài `Microsoft.AspNetCore.SignalR.Client` (`11.0.0`).<br>- Đọc URL từ `appsettings.json` (`http://localhost:5001`) hoặc biến môi trường.<br>- **Menu tương tác 6 chức năng:**<br>  1. Luồng đầy đủ: `GET /doctors` -> `GET /slots` -> `POST /appointments` -> lắng nghe SignalR -> `GET /appointments/{id}` đối chiếu.<br>  2. Test trạng thái lỗi `Failed` qua SignalR (gửi `[trigger-fail]`).<br>  3. Test đồng thời 2 lịch khám (`Task.WhenAll`) kiểm tra cách ly SignalR Group.<br>  4. Test mất kết nối & `WithAutomaticReconnect` (tự động re-join group + gọi REST re-sync trạng thái khi `Reconnected`).<br>  5. Xem danh sách bác sĩ & khung giờ.<br>  6. Tra cứu chi tiết lịch hẹn qua REST. |
| `src/Queue.Worker` | Worker Service | **Khung (Skeleton)** | - `Worker.cs` kế thừa `BackgroundService`, hiện chỉ đọc config `RabbitMQ` và in heartbeat log mỗi 30 giây.<br>- Có comment `TODO: Phase 3` hướng dẫn vị trí gắn RabbitMQ Consumer & Database. |
| `src/Notification.Service` | Minimal API + SignalR | **Khung (Skeleton)** | - Đã cấu hình CORS, `AddSignalR()`, `MapHub<QueueHub>("/hubs/queue")` (`Hubs/QueueHub.cs` đã đồng bộ các method `JoinAppointmentGroup`, `JoinDoctorQueue`).<br>- Có endpoint `POST /test-broadcast/{doctorId:guid}` và `TODO: Phase 4` chờ gắn RabbitMQ Consumer. |

### Hạ tầng & Công cụ đi kèm
- `docker-compose.yml`: Định nghĩa sẵn mạng `clinic-network` cùng 5 container: `rabbitmq` (`rabbitmq:3-management-alpine`, port `5672`/`15672`), `postgres` (`postgres:16-alpine`, port `5432`, DB `ClinicDb`), `appointment-api` (port `5001:8080`), `queue-worker`, `notification-service` (port `5003:8080`).
- `Dockerfile` riêng trong từng thư mục service (`Appointment.Api`, `Queue.Worker`, `Notification.Service`, `Patient.Client`).
- `build.ps1`: Script PowerShell build tuần tự toàn bộ 5 project.
- `nuget.config`: Chỉ định nguồn `https://api.nuget.org/v3/index.json` (loại bỏ local source bị thiếu trên máy).

---

## 4. Lưu ý môi trường & Lệnh chạy / Build

### Lưu ý quan trọng khi thao tác trên máy hiện tại
1. **SDK:** Đang sử dụng **.NET 10 SDK (`10.0.403`)**.
2. **Offline / Sandbox NuGet:** Trên máy có cấu hình global NuGet source cũ trỏ vào đường dẫn không tồn tại nên dự án đã có file `nuget.config` ở thư mục gốc. Nếu chạy build không cần tải package mới, nên dùng `--no-restore`:
   ```powershell
   dotnet build --no-restore src/Shared.Contracts/Shared.Contracts.csproj
   dotnet build --no-restore src/Appointment.Api/Appointment.Api.csproj
   dotnet build --no-restore src/Queue.Worker/Queue.Worker.csproj
   dotnet build --no-restore src/Notification.Service/Notification.Service.csproj
   dotnet build --no-restore src/Patient.Client/Patient.Client.csproj
   ```
   Hoặc chạy `.\build.ps1` (khi chạy ngoài sandbox/có mạng bình thường).
3. **`Queue.Worker.csproj`:** Đang dùng `<Project Sdk="Microsoft.NET.Sdk.Web">` thay vì `Microsoft.NET.Sdk.Worker` để tận dụng framework reference sẵn có mà không phụ thuộc package `Microsoft.Extensions.Hosting` rời.
4. **Cấu hình không hardcode:** Mọi Connection String, RabbitMQ Host/Port, Service URL đều đọc từ `appsettings.json` hoặc biến môi trường (`ConnectionStrings__DefaultConnection`, `RabbitMQ__HostName`, `ServiceUrls__AppointmentApi`,...).

### Lệnh chạy kiểm thử nhanh hiện tại
- **Terminal 1 (Chạy API Server):**
  ```powershell
  dotnet run --project src/Appointment.Api/Appointment.Api.csproj --urls "http://localhost:5001"
  ```
- **Terminal 2 (Chạy Console Client):**
  ```powershell
  dotnet run --project src/Patient.Client/Patient.Client.csproj
  ```

---

## 5. Lộ trình tiếp theo (Next Steps cho Agent tiếp nhận)

Dự án đã xong **Phase 1 (Scaffolding + REST + SignalR Demo trên In-Memory)**. Các giai đoạn tiếp theo cần làm theo yêu cầu người dùng (chỉ làm khi người dùng yêu cầu từng phần theo tiến độ học):

- [ ] **Phase 2 — Tích hợp Cơ sở dữ liệu (PostgreSQL / EF Core hoặc Dapper):**
  - Tạo `DbContext`, Entity configurations và Migrations cho các bảng `Patients`, `Doctors`, `TimeSlots`, `Appointments`, `QueueTickets`.
  - Thay thế mock `List`/`ConcurrentDictionary` trong `Appointment.Api` bằng truy vấn DB thực tế (dùng `ConnectionStrings:DefaultConnection`).
  - Seed dữ liệu mẫu bác sĩ và khung giờ khám vào DB.

- [ ] **Phase 3 — Tích hợp RabbitMQ (Event-Driven Architecture):**
  - Cài `RabbitMQ.Client` cho `Appointment.Api`, `Queue.Worker`, `Notification.Service`.
  - `Appointment.Api`: Khi `POST /appointments` lưu DB với trạng thái `Pending`, publish `AppointmentCreatedEvent` lên `clinic.appointment.exchange` (bỏ `Task.Run` giả lập).
  - `Queue.Worker`: Lắng nghe `clinic.appointment.created.queue`, tính số thứ tự an toàn (tránh race condition), lưu `QueueTicket` + cập nhật trạng thái `Appointment` (`Confirmed` hoặc `Failed`), rồi publish `QueueTicketGeneratedEvent` / `QueueUpdatedEvent` lên `clinic.notification.exchange`.

- [ ] **Phase 4 — Chuyển SignalR sang `Notification.Service` & Resilience:**
  - `Notification.Service`: Viết `BackgroundService` tiêu thụ event từ RabbitMQ và dùng `IHubContext<QueueHub>` đẩy thông báo về Client (cập nhật `Patient.Client` trỏ SignalR Hub về `ServiceUrls:NotificationService` thay vì `Appointment.Api`).
  - Bổ sung Polly (Retry, Circuit Breaker), Health Checks (`/health`) và kiểm thử chạy full stack qua `docker compose up -d --build`.
