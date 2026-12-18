using System.Runtime.CompilerServices;
using ClinicQueueSystem.Grpc.Queue;
using Grpc.Core;
using Shared.Contracts.DTOs;

namespace Appointment.Api.Services;

/// <summary>
/// Triển khai gRPC Service cho hệ thống đặt lịch khám & quản lý hàng đợi (Chương 5).
/// </summary>
public sealed class QueueGrpcService : QueueService.QueueServiceBase
{
    private readonly ClinicDataStore _store;
    private readonly ILogger<QueueGrpcService> _logger;

    public QueueGrpcService(ClinicDataStore store, ILogger<QueueGrpcService> logger)
    {
        _store = store;
        _logger = logger;
    }

    // =========================================================================
    // YÊU CẦU 1: UNARY RPC - LẤY LỊCH SỬ ĐẶT LỊCH / KHÁM BỆNH THEO PATIENT_ID
    // =========================================================================
    public override Task<GetAppointmentHistoryResponse> GetAppointmentHistory(
        GetAppointmentHistoryRequest request,
        ServerCallContext context)
    {
        _logger.LogInformation("[gRPC GetAppointmentHistory] PatientId: {PatientId}", request.PatientId);

        if (!Guid.TryParse(request.PatientId, out var patientId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã bệnh nhân (patient_id) phải là UUID/Guid hợp lệ."));
        }

        var patient = _store.Patients.FirstOrDefault(p => p.Id == patientId);
        var patientAppointments = _store.Appointments.Values
            .Where(a => a.PatientId == patientId)
            .OrderByDescending(a => a.AppointmentDate)
            .ToList();

        if (patient is null && patientAppointments.Count == 0)
        {
            throw new RpcException(new Status(StatusCode.NotFound, $"Không tìm thấy lịch sử khám cho bệnh nhân '{request.PatientId}'."));
        }

        var ticketsByAppt = _store.QueueTickets
            .GroupBy(t => t.AppointmentId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(t => t.CreatedAt).First().TicketNumber);

        var response = new GetAppointmentHistoryResponse
        {
            PatientId = patientId.ToString(),
            PatientName = patient?.FullName ?? $"Bệnh nhân #{patientId.ToString()[..4]}",
            TotalCount = patientAppointments.Count
        };

        foreach (var appt in patientAppointments)
        {
            var doctor = _store.Doctors.FirstOrDefault(d => d.Id == appt.DoctorId);
            ticketsByAppt.TryGetValue(appt.Id, out var ticketNo);

            response.Items.Add(new AppointmentHistoryItem
            {
                AppointmentId = appt.Id.ToString(),
                DoctorId = appt.DoctorId.ToString(),
                DoctorName = doctor?.FullName ?? "Chưa phân công",
                Specialty = doctor?.Specialty ?? "Đa khoa",
                RoomNumber = doctor?.RoomNumber ?? "N/A",
                AppointmentDate = appt.AppointmentDate.ToString("yyyy-MM-dd HH:mm"),
                TicketNumber = ticketNo,
                Status = appt.Status.ToString(),
                Reason = appt.Reason ?? string.Empty
            });
        }

        return Task.FromResult(response);
    }

    // =========================================================================
    // YÊU CẦU 2: SERVER STREAMING RPC - THEO DÕI LUỒNG CẬP NHẬT HÀNG ĐỢI
    // =========================================================================
    public override async Task WatchQueueUpdates(
        WatchQueueUpdatesRequest request,
        IServerStreamWriter<QueueUpdateMessage> responseStream,
        ServerCallContext context)
    {
        _logger.LogInformation("[gRPC WatchQueueUpdates] Bắt đầu stream hàng đợi cho PatientId: {PatientId}", request.PatientId);

        if (!Guid.TryParse(request.PatientId, out var patientId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã bệnh nhân (patient_id) không hợp lệ."));
        }

        // Tìm lượt khám gần nhất đang chờ/xác nhận của bệnh nhân (hoặc lấy mẫu mặc định)
        var targetAppointment = _store.Appointments.Values
            .Where(a => a.PatientId == patientId)
            .OrderByDescending(a => a.AppointmentDate)
            .FirstOrDefault();

        var doctor = targetAppointment is not null
            ? _store.Doctors.FirstOrDefault(d => d.Id == targetAppointment.DoctorId)
            : _store.Doctors.FirstOrDefault();

        var existingTicket = targetAppointment is not null
            ? _store.QueueTickets.FirstOrDefault(t => t.AppointmentId == targetAppointment.Id)
            : null;

        var appointmentIdStr = (targetAppointment?.Id ?? Guid.NewGuid()).ToString();
        var ticketNumber = existingTicket?.TicketNumber ?? 9;
        var doctorName = doctor?.FullName ?? "BS. Nguyễn Văn A";
        var roomNumber = doctor?.RoomNumber ?? "Phòng 101";

        // Sử dụng await foreach trên IAsyncEnumerable (yield return) để đẩy từng trạng thái theo thời gian thực
        await foreach (var update in GenerateQueueProgressionAsync(
            appointmentIdStr,
            patientId.ToString(),
            doctorName,
            roomNumber,
            ticketNumber,
            context.CancellationToken))
        {
            await responseStream.WriteAsync(update, context.CancellationToken);
            _logger.LogInformation("[gRPC WatchQueueUpdates] Đã gửi trạng thái '{StatusCode}' (STT #{Ticket}) cho {PatientId}",
                update.StatusCode, update.TicketNumber, patientId);
        }

        _logger.LogInformation("[gRPC WatchQueueUpdates] Kết thúc stream cho PatientId: {PatientId}", request.PatientId);
    }

    private static async IAsyncEnumerable<QueueUpdateMessage> GenerateQueueProgressionAsync(
        string appointmentId,
        string patientId,
        string doctorName,
        string roomNumber,
        int ticketNumber,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var steps = new (string Code, string Text, int CurrentServing, int Ahead, string Message, int DelayMs)[]
        {
            ("WAITING", "Đang chờ", Math.Max(1, ticketNumber - 3), 3,
                $"Đã xếp hàng thành công. Hiện còn 3 bệnh nhân phía trước bạn tại {roomNumber}.", 400),
            ("NEAR_TURN", "Sắp đến lượt", Math.Max(1, ticketNumber - 1), 1,
                $"Sắp đến lượt khám! Vui lòng di chuyển tới khu vực chờ trước {roomNumber}.", 900),
            ("CALLING", "Đang gọi vào phòng", ticketNumber, 0,
                $"Mời bệnh nhân giữ số #{ticketNumber} vào {roomNumber} gặp {doctorName}.", 900),
            ("COMPLETED", "Hoàn thành", ticketNumber, 0,
                $"Buổi khám số #{ticketNumber} với {doctorName} đã hoàn thành.", 800)
        };

        foreach (var step in steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(step.DelayMs, cancellationToken);

            yield return new QueueUpdateMessage
            {
                AppointmentId = appointmentId,
                PatientId = patientId,
                DoctorName = doctorName,
                RoomNumber = roomNumber,
                TicketNumber = ticketNumber,
                CurrentServingTicket = step.CurrentServing,
                PatientsAhead = step.Ahead,
                StatusCode = step.Code,
                StatusText = step.Text,
                Message = step.Message,
                Timestamp = DateTime.UtcNow.ToString("O")
            };
        }
    }

    // =========================================================================
    // YÊU CẦU 3: UNARY RPC - TẠO LỊCH HẸN & CẤP STT (BENCHMARK REST vs gRPC)
    // =========================================================================
    public override Task<CreateAppointmentGrpcResponse> CreateAppointment(
        CreateAppointmentGrpcRequest request,
        ServerCallContext context)
    {
        if (!Guid.TryParse(request.PatientId, out var patientId) ||
            !Guid.TryParse(request.DoctorId, out var doctorId) ||
            !Guid.TryParse(request.TimeSlotId, out var timeSlotId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "PatientId, DoctorId hoặc TimeSlotId không hợp lệ."));
        }

        _ = DateTime.TryParse(request.AppointmentDate, out var apptDate);

        var (result, error, statusCode) = _store.CreateAppointmentWithTicketImmediate(new CreateAppointmentRequest
        {
            PatientId = patientId,
            DoctorId = doctorId,
            TimeSlotId = timeSlotId,
            AppointmentDate = apptDate == default ? DateTime.UtcNow : apptDate,
            Reason = request.Reason
        });

        if (result is null)
        {
            var grpcCode = statusCode == StatusCodes.Status404NotFound ? StatusCode.NotFound : StatusCode.InvalidArgument;
            throw new RpcException(new Status(grpcCode, error ?? "Không thể tạo lịch hẹn."));
        }

        return Task.FromResult(new CreateAppointmentGrpcResponse
        {
            AppointmentId = result.AppointmentId.ToString(),
            PatientId = result.PatientId.ToString(),
            DoctorId = result.DoctorId.ToString(),
            DoctorName = result.DoctorName,
            RoomNumber = result.RoomNumber,
            TicketNumber = result.TicketNumber,
            Status = result.Status,
            EstimatedTime = result.EstimatedTime.ToString("O"),
            Message = result.Message
        });
    }
}
