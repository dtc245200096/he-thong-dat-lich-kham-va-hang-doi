using System.Collections.Concurrent;
using Shared.Contracts.DTOs;
using Shared.Contracts.Enums;
using Shared.Contracts.Models;
using AppointmentModel = Shared.Contracts.Models.Appointment;

namespace Appointment.Api.Services;

/// <summary>
/// Kho dữ liệu In-Memory dùng chung giữa REST Minimal APIs, SignalR, GraphQL và gRPC Service.
/// </summary>
public sealed class ClinicDataStore
{
    private int _globalTicketSequence = 10;
    private readonly object _slotsLock = new();

    public List<Doctor> Doctors { get; }
    public List<Patient> Patients { get; }
    public List<TimeSlot> Slots { get; }
    public ConcurrentDictionary<Guid, AppointmentModel> Appointments { get; } = new();
    public ConcurrentBag<QueueTicket> QueueTickets { get; } = new();

    public ClinicDataStore()
    {
        var today = DateTime.Today;

        Doctors =
        [
            new() { Id = Guid.Parse("11111111-1111-1111-1111-111111111111"), FullName = "BS. Nguyễn Văn A", Specialty = "Nội tổng quát", RoomNumber = "Phòng 101", IsActive = true, MaxDailyPatients = 25 },
            new() { Id = Guid.Parse("22222222-2222-2222-2222-222222222222"), FullName = "BS. Trần Thị B", Specialty = "Tim mạch", RoomNumber = "Phòng 102", IsActive = true, MaxDailyPatients = 20 },
            new() { Id = Guid.Parse("33333333-3333-3333-3333-333333333333"), FullName = "BS. Lê Văn C", Specialty = "Nhi khoa", RoomNumber = "Phòng 103", IsActive = true, MaxDailyPatients = 30 },
            new() { Id = Guid.Parse("44444444-4444-4444-4444-444444444444"), FullName = "BS. Phạm Thị D", Specialty = "Da liễu", RoomNumber = "Phòng 104", IsActive = true, MaxDailyPatients = 18 }
        ];

        Patients =
        [
            new() { Id = Guid.Parse("88888888-8888-8888-8888-888888888888"), FullName = "Nguyễn Minh Quân", PhoneNumber = "0901234567", Email = "quan.nm@example.com" },
            new() { Id = Guid.Parse("77777777-7777-7777-7777-777777777777"), FullName = "Trần Thu Hà", PhoneNumber = "0912345678", Email = "ha.tt@example.com" },
            new() { Id = Guid.Parse("66666666-6666-6666-6666-666666666666"), FullName = "Lê Hoàng Nam", PhoneNumber = "0987654321", Email = "nam.lh@example.com" }
        ];

        Slots =
        [
            // Khung giờ BS. Nguyễn Văn A
            new() { Id = Guid.Parse("a1111111-0000-0000-0000-000000000001"), DoctorId = Guid.Parse("11111111-1111-1111-1111-111111111111"), StartTime = today.AddHours(8), EndTime = today.AddHours(8).AddMinutes(30), IsBooked = false },
            new() { Id = Guid.Parse("a1111111-0000-0000-0000-000000000002"), DoctorId = Guid.Parse("11111111-1111-1111-1111-111111111111"), StartTime = today.AddHours(8).AddMinutes(30), EndTime = today.AddHours(9), IsBooked = false },
            new() { Id = Guid.Parse("a1111111-0000-0000-0000-000000000003"), DoctorId = Guid.Parse("11111111-1111-1111-1111-111111111111"), StartTime = today.AddHours(9), EndTime = today.AddHours(9).AddMinutes(30), IsBooked = true },

            // Khung giờ BS. Trần Thị B
            new() { Id = Guid.Parse("b2222222-0000-0000-0000-000000000001"), DoctorId = Guid.Parse("22222222-2222-2222-2222-222222222222"), StartTime = today.AddHours(8), EndTime = today.AddHours(8).AddMinutes(30), IsBooked = false },
            new() { Id = Guid.Parse("b2222222-0000-0000-0000-000000000002"), DoctorId = Guid.Parse("22222222-2222-2222-2222-222222222222"), StartTime = today.AddHours(8).AddMinutes(30), EndTime = today.AddHours(9), IsBooked = false },

            // Khung giờ BS. Lê Văn C
            new() { Id = Guid.Parse("c3333333-0000-0000-0000-000000000001"), DoctorId = Guid.Parse("33333333-3333-3333-3333-333333333333"), StartTime = today.AddHours(9), EndTime = today.AddHours(9).AddMinutes(30), IsBooked = false },

            // Khung giờ BS. Phạm Thị D
            new() { Id = Guid.Parse("d4444444-0000-0000-0000-000000000001"), DoctorId = Guid.Parse("44444444-4444-4444-4444-444444444444"), StartTime = today.AddHours(13).AddMinutes(30), EndTime = today.AddHours(14), IsBooked = false },
            new() { Id = Guid.Parse("d4444444-0000-0000-0000-000000000002"), DoctorId = Guid.Parse("44444444-4444-4444-4444-444444444444"), StartTime = today.AddHours(14), EndTime = today.AddHours(14).AddMinutes(30), IsBooked = false }
        ];

        // Lịch hẹn mẫu & lịch sử khám trước đó của Bệnh nhân 8888... (phục vụ GetAppointmentHistory & WatchQueueUpdates)
        var sampleAppointmentId = Guid.Parse("99999999-9999-9999-9999-999999999999");
        Appointments.TryAdd(sampleAppointmentId, new AppointmentModel
        {
            Id = sampleAppointmentId,
            PatientId = Guid.Parse("88888888-8888-8888-8888-888888888888"),
            DoctorId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            TimeSlotId = Guid.Parse("a1111111-0000-0000-0000-000000000003"),
            AppointmentDate = today.AddHours(9),
            Status = AppointmentStatus.Confirmed,
            Reason = "Tái khám định kỳ tăng huyết áp",
            CreatedAt = DateTime.UtcNow.AddMinutes(-30)
        });

        var samplePastAppointment1Id = Guid.Parse("99999999-9999-9999-9999-999999999991");
        Appointments.TryAdd(samplePastAppointment1Id, new AppointmentModel
        {
            Id = samplePastAppointment1Id,
            PatientId = Guid.Parse("88888888-8888-8888-8888-888888888888"),
            DoctorId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            TimeSlotId = Guid.Parse("b2222222-0000-0000-0000-000000000001"),
            AppointmentDate = today.AddDays(-14).AddHours(8),
            Status = AppointmentStatus.Completed,
            Reason = "Khám tim mạch tổng quát & đo huyết áp",
            CreatedAt = DateTime.UtcNow.AddDays(-14),
            UpdatedAt = DateTime.UtcNow.AddDays(-14).AddHours(1)
        });

        var samplePastAppointment2Id = Guid.Parse("99999999-9999-9999-9999-999999999994");
        Appointments.TryAdd(samplePastAppointment2Id, new AppointmentModel
        {
            Id = samplePastAppointment2Id,
            PatientId = Guid.Parse("88888888-8888-8888-8888-888888888888"),
            DoctorId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
            TimeSlotId = Guid.Parse("d4444444-0000-0000-0000-000000000001"),
            AppointmentDate = today.AddDays(-30).AddHours(13).AddMinutes(30),
            Status = AppointmentStatus.Completed,
            Reason = "Khám da liễu định kỳ",
            CreatedAt = DateTime.UtcNow.AddDays(-30),
            UpdatedAt = DateTime.UtcNow.AddDays(-30).AddHours(1)
        });

        var sampleAppointment2Id = Guid.Parse("99999999-9999-9999-9999-999999999992");
        Appointments.TryAdd(sampleAppointment2Id, new AppointmentModel
        {
            Id = sampleAppointment2Id,
            PatientId = Guid.Parse("77777777-7777-7777-7777-777777777777"),
            DoctorId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            TimeSlotId = Guid.Parse("b2222222-0000-0000-0000-000000000001"),
            AppointmentDate = today.AddHours(8),
            Status = AppointmentStatus.Completed,
            Reason = "Kiểm tra nhịp tim và đo điện tâm đồ",
            CreatedAt = DateTime.UtcNow.AddMinutes(-60),
            UpdatedAt = DateTime.UtcNow.AddMinutes(-20)
        });

        var sampleAppointment3Id = Guid.Parse("99999999-9999-9999-9999-999999999993");
        Appointments.TryAdd(sampleAppointment3Id, new AppointmentModel
        {
            Id = sampleAppointment3Id,
            PatientId = Guid.Parse("66666666-6666-6666-6666-666666666666"),
            DoctorId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
            TimeSlotId = Guid.Parse("d4444444-0000-0000-0000-000000000001"),
            AppointmentDate = today.AddHours(13).AddMinutes(30),
            Status = AppointmentStatus.Pending,
            Reason = "Khám viêm da cơ địa",
            CreatedAt = DateTime.UtcNow.AddMinutes(-10)
        });

        QueueTickets.Add(new() { Id = Guid.Parse("e1111111-0000-0000-0000-000000000001"), AppointmentId = sampleAppointmentId, DoctorId = Guid.Parse("11111111-1111-1111-1111-111111111111"), TicketNumber = 9, EstimatedTime = today.AddHours(9), Status = "Waiting" });
        QueueTickets.Add(new() { Id = Guid.Parse("e1111111-0000-0000-0000-000000000011"), AppointmentId = samplePastAppointment1Id, DoctorId = Guid.Parse("22222222-2222-2222-2222-222222222222"), TicketNumber = 3, EstimatedTime = today.AddDays(-14).AddHours(8), Status = "Completed" });
        QueueTickets.Add(new() { Id = Guid.Parse("e1111111-0000-0000-0000-000000000012"), AppointmentId = samplePastAppointment2Id, DoctorId = Guid.Parse("44444444-4444-4444-4444-444444444444"), TicketNumber = 7, EstimatedTime = today.AddDays(-30).AddHours(13).AddMinutes(30), Status = "Completed" });
        QueueTickets.Add(new() { Id = Guid.Parse("e2222222-0000-0000-0000-000000000002"), AppointmentId = sampleAppointment2Id, DoctorId = Guid.Parse("22222222-2222-2222-2222-222222222222"), TicketNumber = 4, EstimatedTime = today.AddHours(8), Status = "Completed" });
        QueueTickets.Add(new() { Id = Guid.Parse("e4444444-0000-0000-0000-000000000003"), AppointmentId = sampleAppointment3Id, DoctorId = Guid.Parse("44444444-4444-4444-4444-444444444444"), TicketNumber = 1, EstimatedTime = today.AddHours(13).AddMinutes(30), Status = "Waiting" });
    }

    public int NextTicketNumber() => Interlocked.Increment(ref _globalTicketSequence);

    public void MarkSlotBooked(Guid slotId)
    {
        lock (_slotsLock)
        {
            var idx = Slots.FindIndex(s => s.Id == slotId);
            if (idx >= 0)
            {
                Slots[idx] = Slots[idx] with { IsBooked = true };
            }
        }
    }

    public List<TimeSlot> GetSlotsSnapshot()
    {
        lock (_slotsLock)
        {
            return Slots.ToList();
        }
    }

    /// <summary>
    /// Logic dùng chung cho REST POST /api/appointments và gRPC CreateAppointment (Bài 3 - Benchmark)
    /// để đảm bảo cùng nghiệp vụ, cùng đầu vào/đầu ra khi đo hiệu năng.
    /// </summary>
    public (CreateAppointmentResponse? Response, string? ErrorMessage, int ErrorStatusCode) CreateAppointmentWithTicketImmediate(CreateAppointmentRequest request)
    {
        if (request.PatientId == Guid.Empty || request.DoctorId == Guid.Empty || request.TimeSlotId == Guid.Empty || string.IsNullOrWhiteSpace(request.Reason))
        {
            return (null, "Dữ liệu đặt lịch không hợp lệ (PatientId, DoctorId, TimeSlotId, Reason là bắt buộc).", StatusCodes.Status400BadRequest);
        }

        var doctor = Doctors.FirstOrDefault(d => d.Id == request.DoctorId);
        if (doctor is null)
        {
            return (null, $"Không tìm thấy bác sĩ có mã '{request.DoctorId}'.", StatusCodes.Status404NotFound);
        }

        var slotExists = GetSlotsSnapshot().Any(s => s.Id == request.TimeSlotId && s.DoctorId == request.DoctorId);
        if (!slotExists)
        {
            return (null, $"Không tìm thấy khung giờ '{request.TimeSlotId}' thuộc bác sĩ '{doctor.FullName}'.", StatusCodes.Status404NotFound);
        }

        var appointment = new AppointmentModel
        {
            Id = Guid.NewGuid(),
            PatientId = request.PatientId,
            DoctorId = request.DoctorId,
            TimeSlotId = request.TimeSlotId,
            AppointmentDate = request.AppointmentDate == default ? DateTime.UtcNow : request.AppointmentDate,
            Status = AppointmentStatus.Confirmed,
            Reason = request.Reason,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        var ticketNumber = NextTicketNumber();
        var estimatedTime = DateTime.UtcNow.AddMinutes(15);

        Appointments.TryAdd(appointment.Id, appointment);
        QueueTickets.Add(new QueueTicket
        {
            Id = Guid.NewGuid(),
            AppointmentId = appointment.Id,
            DoctorId = doctor.Id,
            TicketNumber = ticketNumber,
            EstimatedTime = estimatedTime,
            Status = "Waiting",
            CreatedAt = DateTime.UtcNow
        });

        return (new CreateAppointmentResponse
        {
            AppointmentId = appointment.Id,
            PatientId = appointment.PatientId,
            DoctorId = doctor.Id,
            DoctorName = doctor.FullName,
            RoomNumber = doctor.RoomNumber,
            TicketNumber = ticketNumber,
            Status = AppointmentStatus.Confirmed.ToString(),
            EstimatedTime = estimatedTime,
            Message = $"Đặt lịch thành công! Số thứ tự khám #{ticketNumber} tại {doctor.RoomNumber}."
        }, null, StatusCodes.Status201Created);
    }
}
