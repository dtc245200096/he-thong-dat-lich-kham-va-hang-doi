namespace Shared.Contracts.DTOs;

/// <summary>
/// DTO phản hồi chuẩn cho chức năng tạo lịch hẹn và cấp số thứ tự (dùng cho REST /api/appointments và so sánh gRPC).
/// </summary>
public record CreateAppointmentResponse
{
    public Guid AppointmentId { get; init; }
    public Guid PatientId { get; init; }
    public Guid DoctorId { get; init; }
    public string DoctorName { get; init; } = string.Empty;
    public string RoomNumber { get; init; } = string.Empty;
    public int TicketNumber { get; init; }
    public string Status { get; init; } = string.Empty;
    public DateTime EstimatedTime { get; init; }
    public string Message { get; init; } = string.Empty;
}
