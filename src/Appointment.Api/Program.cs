using Appointment.Api.GraphQL;
using Appointment.Api.Hubs;
using Appointment.Api.Services;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.SignalR;
using Shared.Contracts.DTOs;
using Shared.Contracts.Enums;
using Shared.Contracts.Models;
using AppointmentModel = Shared.Contracts.Models.Appointment;

var builder = WebApplication.CreateBuilder(args);

// =============================================================================
// CẤU HÌNH HỆ THỐNG & ĐỌC BIẾN MÔI TRƯỜNG / APPSETTINGS
// =============================================================================
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
var rabbitMqHost = builder.Configuration["RabbitMQ:HostName"] ?? "localhost";
var rabbitMqPort = builder.Configuration.GetValue<int>("RabbitMQ:Port", 5672);
var httpPort = builder.Configuration.GetValue<int>("ServerPorts:Http", 5001);
var grpcPort = builder.Configuration.GetValue<int>("ServerPorts:Grpc", 5051);

// Trên Windows khi chạy HTTP cleartext (không SSL), gRPC yêu cầu cổng lắng nghe riêng chuẩn HTTP/2.
// Giữ nguyên cổng HTTP/1.1+HTTP/2 cho REST, SignalR, GraphQL và mở thêm cổng HTTP/2 cho gRPC.
if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")))
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(httpPort, listenOptions =>
        {
            listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
        });
        options.ListenAnyIP(grpcPort, listenOptions =>
        {
            listenOptions.Protocols = HttpProtocols.Http2;
        });
    });
}

builder.Logging.ClearProviders();
builder.Logging.AddConsole();

// Kho dữ liệu dùng chung cho REST, GraphQL, SignalR và gRPC
builder.Services.AddSingleton<ClinicDataStore>();

// Đăng ký SignalR Hub & gRPC Services
builder.Services.AddSignalR();
builder.Services.AddGrpc();

// Cấu hình CORS cho Client kết nối qua HTTP & WebSocket
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.AllowAnyHeader()
              .AllowAnyMethod()
              .SetIsOriginAllowed(_ => true)
              .AllowCredentials();
    });
});

var app = builder.Build();

var logger = app.Logger;
var store = app.Services.GetRequiredService<ClinicDataStore>();

logger.LogInformation(">>> [Appointment.Api] Starting service...");
logger.LogInformation(">>> HTTP/REST/SignalR/GraphQL Port: {HttpPort} | gRPC (HTTP/2) Port: {GrpcPort}", httpPort, grpcPort);
logger.LogInformation(">>> Database Connection: {ConnectionString}",
    string.IsNullOrEmpty(connectionString) ? "Not Configured" : "Configured from Environment/Config");
logger.LogInformation(">>> RabbitMQ Broker: {Host}:{Port}", rabbitMqHost, rabbitMqPort);

app.UseCors();

// =============================================================================
// KHỞI TẠO GRAPHQL EXECUTOR DÙNG CHUNG DỮ LIỆU VỚI CLINICDATASTORE
// =============================================================================
var graphqlExecutor = new SimpleGraphqlExecutor(
    getDoctors: () => store.Doctors.ToList(),
    getSlots: () => store.GetSlotsSnapshot(),
    getAppointments: () => store.Appointments.Values.ToList(),
    getPatients: () => store.Patients.ToList(),
    getQueueTickets: () => store.QueueTickets.ToList()
);

// =============================================================================
// ROOT, SIGNALR HUB & GRPC SERVICE REGISTRATION
// =============================================================================
app.MapGet("/", () => Results.Ok(new
{
    Service = "Appointment.Api",
    Status = "Healthy",
    SignalREndpoint = "/hubs/queue",
    GraphQLEndpoint = "/graphql",
    GrpcPort = grpcPort,
    Version = "1.0.0",
    Timestamp = DateTime.UtcNow
}));

// Đăng ký SignalR Hub tại endpoint /hubs/queue
app.MapHub<QueueHub>("/hubs/queue");

// Đăng ký gRPC Service (QueueService: GetAppointmentHistory, WatchQueueUpdates, CreateAppointment)
app.MapGrpcService<QueueGrpcService>();

// =============================================================================
// CÁC REST ENDPOINTS HIỆN CÓ (GIỮ NGUYÊN KHÔNG PHÁ VỠ KIẾN TRÚC CŨ)
// =============================================================================

// 1. GET /doctors
app.MapGet("/doctors", (ClinicDataStore dataStore, ILogger<Program> log) =>
{
    log.LogInformation("[GET /doctors] Fetching active doctors list (Total: {Count})", dataStore.Doctors.Count);
    return Results.Ok(dataStore.Doctors);
});

// 2. GET /doctors/{id}
app.MapGet("/doctors/{id:guid}", (Guid id, ClinicDataStore dataStore, ILogger<Program> log) =>
{
    log.LogInformation("[GET /doctors/{Id}] Fetching doctor details", id);
    var doctor = dataStore.Doctors.FirstOrDefault(d => d.Id == id);
    if (doctor is null)
    {
        return Results.NotFound(new ApiErrorResponse
        {
            StatusCode = StatusCodes.Status404NotFound,
            Message = $"Không tìm thấy thông tin bác sĩ có mã '{id}' trong hệ thống.",
            Details = "Vui lòng kiểm tra lại ID bác sĩ hoặc gọi GET /doctors để xem danh sách."
        });
    }

    return Results.Ok(doctor);
});

// 3. GET /doctors/{id}/slots
app.MapGet("/doctors/{id:guid}/slots", (Guid id, ClinicDataStore dataStore, ILogger<Program> log) =>
{
    log.LogInformation("[GET /doctors/{DoctorId}/slots] Fetching available slots", id);
    var doctor = dataStore.Doctors.FirstOrDefault(d => d.Id == id);
    if (doctor is null)
    {
        return Results.NotFound(new ApiErrorResponse
        {
            StatusCode = StatusCodes.Status404NotFound,
            Message = $"Không tìm thấy bác sĩ có mã '{id}'. Không thể lấy danh sách khung giờ khám."
        });
    }

    var doctorSlots = dataStore.GetSlotsSnapshot().Where(s => s.DoctorId == id).ToList();
    return Results.Ok(doctorSlots);
});

// 4. POST /appointments - Tiếp nhận đặt lịch & Kích hoạt tiến trình xếp hàng thời gian thực (SignalR)
app.MapPost("/appointments", (CreateAppointmentRequest request, ClinicDataStore dataStore, IHubContext<QueueHub> hubContext, ILogger<Program> log) =>
{
    log.LogInformation("[POST /appointments] Receiving appointment booking request");

    var validationErrors = new Dictionary<string, string[]>();
    if (request.PatientId == Guid.Empty) validationErrors.Add(nameof(request.PatientId), ["Mã bệnh nhân không được để trống."]);
    if (request.DoctorId == Guid.Empty) validationErrors.Add(nameof(request.DoctorId), ["Mã bác sĩ không được để trống."]);
    if (request.TimeSlotId == Guid.Empty) validationErrors.Add(nameof(request.TimeSlotId), ["Khung giờ khám không được để trống."]);
    if (string.IsNullOrWhiteSpace(request.Reason)) validationErrors.Add(nameof(request.Reason), ["Lý do khám không được để trống."]);

    if (validationErrors.Count > 0)
    {
        return Results.BadRequest(new ApiErrorResponse
        {
            StatusCode = StatusCodes.Status400BadRequest,
            Message = "Dữ liệu yêu cầu đặt lịch khám không hợp lệ.",
            ValidationErrors = validationErrors
        });
    }

    var doctor = dataStore.Doctors.FirstOrDefault(d => d.Id == request.DoctorId);
    if (doctor is null)
    {
        return Results.NotFound(new ApiErrorResponse
        {
            StatusCode = StatusCodes.Status404NotFound,
            Message = $"Bác sĩ có mã '{request.DoctorId}' không tồn tại trong hệ thống."
        });
    }

    var slot = dataStore.GetSlotsSnapshot().FirstOrDefault(s => s.Id == request.TimeSlotId && s.DoctorId == request.DoctorId);
    if (slot is null)
    {
        return Results.NotFound(new ApiErrorResponse
        {
            StatusCode = StatusCodes.Status404NotFound,
            Message = $"Khung giờ '{request.TimeSlotId}' không thuộc về bác sĩ này hoặc không tồn tại."
        });
    }

    if (slot.IsBooked)
    {
        return Results.BadRequest(new ApiErrorResponse
        {
            StatusCode = StatusCodes.Status400BadRequest,
            Message = $"Khung giờ {slot.StartTime:HH:mm} - {slot.EndTime:HH:mm} đã có bệnh nhân đặt trước."
        });
    }

    var appointment = new AppointmentModel
    {
        Id = Guid.NewGuid(),
        PatientId = request.PatientId,
        DoctorId = request.DoctorId,
        TimeSlotId = request.TimeSlotId,
        AppointmentDate = request.AppointmentDate == default ? DateTime.UtcNow : request.AppointmentDate,
        Status = AppointmentStatus.Pending,
        Reason = request.Reason,
        CreatedAt = DateTime.UtcNow
    };

    dataStore.Appointments.TryAdd(appointment.Id, appointment);

    _ = Task.Run(async () =>
    {
        try
        {
            await Task.Delay(2500);

            var reason = request.Reason ?? string.Empty;
            bool shouldFail = reason.Contains("fail", StringComparison.OrdinalIgnoreCase) ||
                              reason.Contains("loi", StringComparison.OrdinalIgnoreCase) ||
                              reason.Contains("error", StringComparison.OrdinalIgnoreCase);

            if (shouldFail)
            {
                var failedAppointment = appointment with
                {
                    Status = AppointmentStatus.Failed,
                    Reason = $"{appointment.Reason} [LÝ DO LỖI: Khung giờ đầy đột xuất do tiếp nhận ca cấp cứu ưu tiên]",
                    UpdatedAt = DateTime.UtcNow
                };
                dataStore.Appointments[appointment.Id] = failedAppointment;

                log.LogWarning("[Queue Background Worker] Lịch hẹn {AppointmentId} xử lý THẤT BẠI (Status: Failed)", appointment.Id);

                await hubContext.Clients.Group($"Appointment_{appointment.Id}").SendAsync("ReceiveAppointmentStatus", new AppointmentStatusNotification
                {
                    AppointmentId = appointment.Id,
                    PatientId = appointment.PatientId,
                    DoctorId = appointment.DoctorId,
                    Status = AppointmentStatus.Failed,
                    Message = "Xử lý hàng đợi THẤT BẠI: Khung giờ khám đã đầy đột xuất do ca cấp cứu ưu tiên.",
                    Timestamp = DateTime.UtcNow
                });
            }
            else
            {
                var ticketNumber = dataStore.NextTicketNumber();
                var confirmedAppointment = appointment with
                {
                    Status = AppointmentStatus.Confirmed,
                    UpdatedAt = DateTime.UtcNow
                };
                dataStore.Appointments[appointment.Id] = confirmedAppointment;

                dataStore.QueueTickets.Add(new QueueTicket
                {
                    Id = Guid.NewGuid(),
                    AppointmentId = appointment.Id,
                    DoctorId = appointment.DoctorId,
                    TicketNumber = ticketNumber,
                    EstimatedTime = DateTime.UtcNow.AddMinutes(ticketNumber * 10),
                    Status = "Waiting",
                    CreatedAt = DateTime.UtcNow
                });

                dataStore.MarkSlotBooked(slot.Id);

                log.LogInformation("[Queue Background Worker] Lịch hẹn {AppointmentId} đã XÁC NHẬN! Cấp STT: #{TicketNumber}",
                    appointment.Id, ticketNumber);

                await hubContext.Clients.Group($"Appointment_{appointment.Id}").SendAsync("ReceiveAppointmentStatus", new AppointmentStatusNotification
                {
                    AppointmentId = appointment.Id,
                    PatientId = appointment.PatientId,
                    DoctorId = appointment.DoctorId,
                    Status = AppointmentStatus.Confirmed,
                    TicketNumber = ticketNumber,
                    EstimatedTime = DateTime.UtcNow.AddMinutes(ticketNumber * 10),
                    Message = $"Đặt lịch thành công! Số thứ tự khám của bạn là #{ticketNumber} tại {doctor.RoomNumber}.",
                    Timestamp = DateTime.UtcNow
                });

                await hubContext.Clients.Group($"DoctorQueue_{doctor.Id}").SendAsync("ReceiveQueueUpdate", new
                {
                    DoctorId = doctor.Id,
                    DoctorName = doctor.FullName,
                    RoomNumber = doctor.RoomNumber,
                    LatestTicketNumber = ticketNumber,
                    Timestamp = DateTime.UtcNow
                });
            }
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Lỗi trong tiến trình mô phỏng hàng đợi");
        }
    });

    return Results.Created($"/appointments/{appointment.Id}", new
    {
        Message = "Yêu cầu đặt lịch khám đã được tiếp nhận thành công. Vui lòng lắng nghe số thứ tự qua SignalR.",
        Appointment = appointment
    });
});

// =============================================================================
// REST ENDPOINT MỚI: POST /api/appointments (PHỤC VỤ BENCHMARK REST vs gRPC - BÀI 3)
// =============================================================================
app.MapPost("/api/appointments", (CreateAppointmentRequest request, ClinicDataStore dataStore) =>
{
    var (result, error, statusCode) = dataStore.CreateAppointmentWithTicketImmediate(request);

    if (result is null)
    {
        var apiError = new ApiErrorResponse
        {
            StatusCode = statusCode,
            Message = error ?? "Không thể tạo lịch hẹn."
        };
        return statusCode == StatusCodes.Status404NotFound
            ? Results.NotFound(apiError)
            : Results.BadRequest(apiError);
    }

    return Results.Created($"/appointments/{result.AppointmentId}", result);
});

// 5. GET /appointments/{id}
app.MapGet("/appointments/{id:guid}", (Guid id, ClinicDataStore dataStore, ILogger<Program> log) =>
{
    log.LogInformation("[GET /appointments/{Id}] Looking up appointment details", id);

    if (dataStore.Appointments.TryGetValue(id, out var appointment))
    {
        var doctor = dataStore.Doctors.FirstOrDefault(d => d.Id == appointment.DoctorId);
        return Results.Ok(new
        {
            Appointment = appointment,
            DoctorDetails = doctor is null ? null : new
            {
                doctor.FullName,
                doctor.Specialty,
                doctor.RoomNumber
            }
        });
    }

    return Results.NotFound(new ApiErrorResponse
    {
        StatusCode = StatusCodes.Status404NotFound,
        Message = $"Không tìm thấy lịch hẹn khám có mã '{id}' trong hệ thống."
    });
});

// 6. DELETE /appointments/{id}
app.MapDelete("/appointments/{id:guid}", (Guid id, ClinicDataStore dataStore, ILogger<Program> log) =>
{
    log.LogInformation("[DELETE /appointments/{Id}] Request to cancel appointment", id);

    if (dataStore.Appointments.TryGetValue(id, out var appointment))
    {
        var updated = appointment with { Status = AppointmentStatus.Cancelled, UpdatedAt = DateTime.UtcNow };
        dataStore.Appointments[id] = updated;

        return Results.Ok(new
        {
            Message = $"Lịch hẹn {id} đã được hủy thành công.",
            AppointmentId = id,
            Status = AppointmentStatus.Cancelled
        });
    }

    return Results.NotFound(new ApiErrorResponse
    {
        StatusCode = StatusCodes.Status404NotFound,
        Message = $"Không thể hủy. Lịch hẹn có mã '{id}' không tồn tại."
    });
});

// 7. GET /queues/{doctorId}
app.MapGet("/queues/{doctorId:guid}", (Guid doctorId, ClinicDataStore dataStore, ILogger<Program> log) =>
{
    log.LogInformation("[GET /queues/{DoctorId}] Getting queue status", doctorId);

    var doctor = dataStore.Doctors.FirstOrDefault(d => d.Id == doctorId);
    if (doctor is null)
    {
        return Results.NotFound(new ApiErrorResponse
        {
            StatusCode = StatusCodes.Status404NotFound,
            Message = $"Không tìm thấy bác sĩ có mã '{doctorId}'."
        });
    }

    var mockQueueStatus = new QueueStatusResponse
    {
        DoctorId = doctorId,
        DoctorName = doctor.FullName,
        RoomNumber = doctor.RoomNumber,
        CurrentServingTicket = 10,
        TotalWaiting = 2,
        WaitingTickets = new List<QueueTicket>
        {
            new() { Id = Guid.NewGuid(), DoctorId = doctorId, TicketNumber = 11, EstimatedTime = DateTime.UtcNow.AddMinutes(10), Status = "Waiting" },
            new() { Id = Guid.NewGuid(), DoctorId = doctorId, TicketNumber = 12, EstimatedTime = DateTime.UtcNow.AddMinutes(25), Status = "Waiting" }
        },
        LastUpdated = DateTime.UtcNow
    };

    return Results.Ok(mockQueueStatus);
});

// =============================================================================
// GRAPHQL ENDPOINT (POST /graphql)
// =============================================================================
app.MapPost("/graphql", (GraphqlRequest request, ILogger<Program> log) =>
{
    log.LogInformation("[POST /graphql] Executing GraphQL query");
    var result = graphqlExecutor.Execute(request.Query);

    if (result.HasErrors)
    {
        return Results.BadRequest(new { errors = result.Errors });
    }

    return Results.Ok(new { data = result.Data });
});

app.Run();
