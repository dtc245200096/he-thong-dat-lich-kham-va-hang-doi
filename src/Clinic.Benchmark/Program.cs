using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClinicQueueSystem.Grpc.Queue;
using Grpc.Net.Client;
using Microsoft.Extensions.Configuration;
using Shared.Contracts.DTOs;

Console.OutputEncoding = Encoding.UTF8;

var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
    .AddEnvironmentVariables()
    .Build();

var restBaseUrl = configuration["ServiceUrls:AppointmentApi"] ?? "http://localhost:5001";
var grpcBaseUrl = configuration["ServiceUrls:AppointmentGrpc"] ?? "http://localhost:5051";
var warmupCount = int.TryParse(configuration["Benchmark:WarmupCount"], out var w) ? w : 5;
var iterations = int.TryParse(configuration["Benchmark:Iterations"], out var it) ? it : 100;

Console.WriteLine("====================================================================================");
Console.WriteLine("   CHƯƠNG TRÌNH ĐO HIỆU NĂNG REST (JSON/HTTP1.1) vs gRPC (PROTOBUF/HTTP2)");
Console.WriteLine("   Nghiệp vụ: Tạo lịch hẹn khám & Cấp số thứ tự (Đề tài 09 - ClinicQueueSystem)");
Console.WriteLine("====================================================================================");
Console.WriteLine($"[Config] REST Endpoint: {restBaseUrl.TrimEnd('/')}/api/appointments");
Console.WriteLine($"[Config] gRPC Channel:  {grpcBaseUrl} (QueueService.CreateAppointment)");
Console.WriteLine($"[Config] Warm-up:       {warmupCount} requests | Benchmark: {iterations} requests");
Console.WriteLine("------------------------------------------------------------------------------------\n");

// Dữ liệu đầu vào giống hệt nhau cho cả REST và gRPC
var samplePatientId = Guid.Parse("88888888-8888-8888-8888-888888888888");
var sampleDoctorId = Guid.Parse("11111111-1111-1111-1111-111111111111");
var sampleSlotId = Guid.Parse("a1111111-0000-0000-0000-000000000001");
var appointmentDate = DateTime.UtcNow.Date.AddHours(9);
const string reason = "Khám tổng quát & đo hiệu năng REST vs gRPC";

var restRequestDto = new CreateAppointmentRequest
{
    PatientId = samplePatientId,
    DoctorId = sampleDoctorId,
    TimeSlotId = sampleSlotId,
    AppointmentDate = appointmentDate,
    Reason = reason
};

var grpcRequest = new CreateAppointmentGrpcRequest
{
    PatientId = samplePatientId.ToString(),
    DoctorId = sampleDoctorId.ToString(),
    TimeSlotId = sampleSlotId.ToString(),
    AppointmentDate = appointmentDate.ToString("O"),
    Reason = reason
};

using var httpClient = new HttpClient
{
    BaseAddress = new Uri(restBaseUrl),
    DefaultRequestVersion = new Version(1, 1) // Ép HTTP/1.1 chuẩn REST truyền thống để so sánh với HTTP/2 của gRPC
};

using var grpcChannel = GrpcChannel.ForAddress(grpcBaseUrl);
var grpcClient = new QueueService.QueueServiceClient(grpcChannel);

// =============================================================================
// 1. WARM-UP (Khởi tạo kết nối TCP/HTTP2, JIT compilation)
// =============================================================================
Console.WriteLine($">>> Đang chạy warm-up ({warmupCount} requests mỗi kênh)...");
for (int i = 0; i < warmupCount; i++)
{
    using var warmRest = await httpClient.PostAsJsonAsync("/api/appointments", restRequestDto);
    warmRest.EnsureSuccessStatusCode();
    await warmRest.Content.ReadAsByteArrayAsync();

    var warmGrpc = await grpcClient.CreateAppointmentAsync(grpcRequest);
    _ = warmGrpc.TicketNumber;
}
Console.WriteLine(">>> Warm-up hoàn tất!\n");

// =============================================================================
// 2. BENCHMARK (a): REST ENDPOINT POST /api/appointments (JSON over HTTP/1.1)
// =============================================================================
Console.WriteLine($">>> Đang đo REST (POST /api/appointments) với {iterations} lần gọi...");
var restLatenciesMs = new double[iterations];
long restRequestBytesTotal = 0;
long restResponseBytesTotal = 0;

var restTotalSw = Stopwatch.StartNew();
for (int i = 0; i < iterations; i++)
{
    var reqJson = JsonSerializer.Serialize(restRequestDto);
    var reqBytes = Encoding.UTF8.GetBytes(reqJson);
    restRequestBytesTotal += reqBytes.Length;

    using var content = new ByteArrayContent(reqBytes);
    content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");

    var reqSw = Stopwatch.StartNew();
    using var response = await httpClient.PostAsync("/api/appointments", content);
    response.EnsureSuccessStatusCode();
    var resBytes = await response.Content.ReadAsByteArrayAsync();
    reqSw.Stop();

    restLatenciesMs[i] = reqSw.Elapsed.TotalMilliseconds;
    restResponseBytesTotal += resBytes.Length;
}
restTotalSw.Stop();

// =============================================================================
// 3. BENCHMARK (b): gRPC CLIENT QueueService.CreateAppointment (Protobuf over HTTP/2)
// =============================================================================
Console.WriteLine($">>> Đang đo gRPC (CreateAppointment) với {iterations} lần gọi...");
var grpcLatenciesMs = new double[iterations];
long grpcRequestBytesTotal = 0;
long grpcResponseBytesTotal = 0;

var grpcTotalSw = Stopwatch.StartNew();
for (int i = 0; i < iterations; i++)
{
    // Kích thước nhị phân Protobuf thực tế trên đường truyền
    grpcRequestBytesTotal += grpcRequest.CalculateSize();

    var reqSw = Stopwatch.StartNew();
    var grpcRes = await grpcClient.CreateAppointmentAsync(grpcRequest);
    reqSw.Stop();

    grpcLatenciesMs[i] = reqSw.Elapsed.TotalMilliseconds;
    grpcResponseBytesTotal += grpcRes.CalculateSize();
}
grpcTotalSw.Stop();

// =============================================================================
// 4. TÍNH TOÁN CHỈ SỐ & IN BẢNG SO SÁNH
// =============================================================================
double restTotalMs = restTotalSw.Elapsed.TotalMilliseconds;
double restAvgMs = restLatenciesMs.Average();
double restP95Ms = CalculatePercentile(restLatenciesMs, 95);
double restAvgReqBytes = (double)restRequestBytesTotal / iterations;
double restAvgResBytes = (double)restResponseBytesTotal / iterations;

double grpcTotalMs = grpcTotalSw.Elapsed.TotalMilliseconds;
double grpcAvgMs = grpcLatenciesMs.Average();
double grpcP95Ms = CalculatePercentile(grpcLatenciesMs, 95);
double grpcAvgReqBytes = (double)grpcRequestBytesTotal / iterations;
double grpcAvgResBytes = (double)grpcResponseBytesTotal / iterations;

double reqSizeReduction = (1.0 - grpcAvgReqBytes / restAvgReqBytes) * 100.0;
double resSizeReduction = (1.0 - grpcAvgResBytes / restAvgResBytes) * 100.0;
double totalPayloadRest = restRequestBytesTotal + restResponseBytesTotal;
double totalPayloadGrpc = grpcRequestBytesTotal + grpcResponseBytesTotal;
double totalSizeReduction = (1.0 - totalPayloadGrpc / totalPayloadRest) * 100.0;

Console.WriteLine();
Console.WriteLine("====================================================================================");
Console.WriteLine($"                KẾT QUẢ BENCHMARK ({iterations} REQUESTS LIÊN TIẾP)");
Console.WriteLine("====================================================================================");
Console.WriteLine("+------------------------+--------------+--------------+--------------+---------------+---------------+");
Console.WriteLine("| Kênh giao tiếp         | Tổng TG (ms) | TB (ms/req)  | p95 (ms)     | Req (B/req)   | Res (B/req)   |");
Console.WriteLine("+------------------------+--------------+--------------+--------------+---------------+---------------+");
Console.WriteLine($"| REST (JSON / HTTP1.1)  | {restTotalMs,12:F2} | {restAvgMs,12:F3} | {restP95Ms,12:F3} | {restAvgReqBytes,13:F1} | {restAvgResBytes,13:F1} |");
Console.WriteLine($"| gRPC (Protobuf/HTTP2)  | {grpcTotalMs,12:F2} | {grpcAvgMs,12:F3} | {grpcP95Ms,12:F3} | {grpcAvgReqBytes,13:F1} | {grpcAvgResBytes,13:F1} |");
Console.WriteLine("+------------------------+--------------+--------------+--------------+---------------+---------------+");

Console.ForegroundColor = ConsoleColor.Cyan;
Console.WriteLine("\nSO SÁNH CHI TIẾT:");
Console.WriteLine($"• Tổng dữ liệu trao đổi (Req + Res) cho {iterations} requests:");
Console.WriteLine($"  - REST (JSON):      {totalPayloadRest,8:N0} bytes");
Console.WriteLine($"  - gRPC (Protobuf):  {totalPayloadGrpc,8:N0} bytes");
Console.WriteLine($"• Mức tiết kiệm băng thông của Protobuf so với JSON:");
Console.WriteLine($"  - Request Payload:  giảm {reqSizeReduction:F2}% ({restAvgReqBytes:F0} B -> {grpcAvgReqBytes:F0} B)");
Console.WriteLine($"  - Response Payload: giảm {resSizeReduction:F2}% ({restAvgResBytes:F0} B -> {grpcAvgResBytes:F0} B)");
Console.WriteLine($"  - Tổng cộng:        giảm {totalSizeReduction:F2}%");
Console.ResetColor();

static double CalculatePercentile(double[] samples, double percentile)
{
    var sorted = samples.OrderBy(x => x).ToArray();
    int index = (int)Math.Ceiling(percentile / 100.0 * sorted.Length) - 1;
    index = Math.Clamp(index, 0, sorted.Length - 1);
    return sorted[index];
}
