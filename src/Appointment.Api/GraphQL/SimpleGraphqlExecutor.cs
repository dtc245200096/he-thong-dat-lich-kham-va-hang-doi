using System.Text;
using Shared.Contracts.Models;
using AppointmentModel = Shared.Contracts.Models.Appointment;

namespace Appointment.Api.GraphQL;

/// <summary>
/// Nút trong cây cú pháp truy vấn GraphQL (AST Node).
/// </summary>
public sealed record GraphqlFieldNode(string Name, IReadOnlyList<GraphqlFieldNode> Children);

/// <summary>
/// Kết quả thực thi chuẩn GraphQL gồm Data hoặc Errors.
/// </summary>
public sealed record GraphqlExecutionResult(object? Data, IReadOnlyList<GraphqlError>? Errors = null)
{
    public bool HasErrors => Errors is { Count: > 0 };
}

public sealed record GraphqlError(string Message);

/// <summary>
/// Bộ phân tích cú pháp và thực thi GraphQL tự xây dựng (không phụ thuộc thư viện ngoài),
/// hỗ trợ chọn trường linh hoạt (field projection) và truy vấn lồng nhau bằng đệ quy.
/// </summary>
public sealed class SimpleGraphqlExecutor
{
    private readonly Func<IReadOnlyList<Doctor>> _getDoctors;
    private readonly Func<IReadOnlyList<TimeSlot>> _getSlots;
    private readonly Func<IReadOnlyList<AppointmentModel>> _getAppointments;
    private readonly Func<IReadOnlyList<Patient>> _getPatients;
    private readonly Func<IReadOnlyList<QueueTicket>> _getQueueTickets;

    public SimpleGraphqlExecutor(
        Func<IReadOnlyList<Doctor>> getDoctors,
        Func<IReadOnlyList<TimeSlot>> getSlots,
        Func<IReadOnlyList<AppointmentModel>> getAppointments,
        Func<IReadOnlyList<Patient>> getPatients,
        Func<IReadOnlyList<QueueTicket>> getQueueTickets)
    {
        _getDoctors = getDoctors;
        _getSlots = getSlots;
        _getAppointments = getAppointments;
        _getPatients = getPatients;
        _getQueueTickets = getQueueTickets;
    }

    public GraphqlExecutionResult Execute(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new GraphqlExecutionResult(null, [new GraphqlError("Truy vấn GraphQL không được để trống.")]);
        }

        try
        {
            var rootFields = ParseQuery(query);
            if (rootFields.Count == 0)
            {
                return new GraphqlExecutionResult(null, [new GraphqlError("Không tìm thấy trường truy vấn hợp lệ trong khối { ... }.")]);
            }

            var data = ResolveRootFields(rootFields);
            return new GraphqlExecutionResult(data);
        }
        catch (FormatException ex)
        {
            return new GraphqlExecutionResult(null, [new GraphqlError($"Lỗi cú pháp GraphQL: {ex.Message}")]);
        }
        catch (InvalidOperationException ex)
        {
            return new GraphqlExecutionResult(null, [new GraphqlError(ex.Message)]);
        }
    }

    // =========================================================================
    // 1. PARSER ĐỆ QUY: PHÂN TÍCH CHUỖI TRUY VẤN THÀNH CÂY FIELD LỒNG NHAU
    // =========================================================================
    private static IReadOnlyList<GraphqlFieldNode> ParseQuery(string query)
    {
        var tokens = Tokenize(query);
        if (tokens.Count == 0)
        {
            throw new FormatException("Truy vấn rỗng.");
        }

        int index = 0;

        // Bỏ qua từ khóa "query" và tên operation nếu có (ví dụ: query GetDoctors { ... })
        if (tokens[index].Equals("query", StringComparison.OrdinalIgnoreCase))
        {
            index++;
            if (index < tokens.Count && tokens[index] != "{" && tokens[index] != "(")
            {
                index++; // bỏ qua operation name
            }

            // Bỏ qua khai báo biến (...) nếu có
            if (index < tokens.Count && tokens[index] == "(")
            {
                SkipParentheses(tokens, ref index);
            }
        }

        if (index >= tokens.Count || tokens[index] != "{")
        {
            throw new FormatException("Truy vấn GraphQL phải bắt đầu bằng dấu '{'.");
        }

        var rootSelections = ParseSelectionSet(tokens, ref index);

        if (index < tokens.Count)
        {
            throw new FormatException($"Token dư thừa không hợp lệ gần '{tokens[index]}'.");
        }

        return rootSelections;
    }

    private static IReadOnlyList<GraphqlFieldNode> ParseSelectionSet(IReadOnlyList<string> tokens, ref int index)
    {
        if (index >= tokens.Count || tokens[index] != "{")
        {
            throw new FormatException("Thiếu dấu '{' mở đầu selection set.");
        }

        index++; // consume '{'
        var nodes = new List<GraphqlFieldNode>();

        while (index < tokens.Count && tokens[index] != "}")
        {
            var token = tokens[index];
            if (token is "{" or "(" or ")")
            {
                throw new FormatException($"Token không hợp lệ '{token}' khi đang đọc tên trường.");
            }

            index++;

            // Nếu có alias kiểu `alias: fieldName`, lấy phần fieldName thực tế
            if (index < tokens.Count && tokens[index] == ":")
            {
                index++; // consume ':'
                if (index >= tokens.Count)
                {
                    throw new FormatException($"Thiếu tên trường sau dấu ':' tại '{token}'.");
                }
                token = tokens[index++];
            }

            // Bỏ qua arguments dạng (id: "...") nếu client có truyền
            if (index < tokens.Count && tokens[index] == "(")
            {
                SkipParentheses(tokens, ref index);
            }

            // Đệ quy nếu trường hiện tại có khối con { ... } lồng bên trong
            IReadOnlyList<GraphqlFieldNode> children = Array.Empty<GraphqlFieldNode>();
            if (index < tokens.Count && tokens[index] == "{")
            {
                children = ParseSelectionSet(tokens, ref index);
            }

            nodes.Add(new GraphqlFieldNode(token, children));
        }

        if (index >= tokens.Count || tokens[index] != "}")
        {
            throw new FormatException("Thiếu dấu '}' đóng selection set.");
        }

        index++; // consume '}'
        return nodes;
    }

    private static void SkipParentheses(IReadOnlyList<string> tokens, ref int index)
    {
        int depth = 0;
        do
        {
            if (tokens[index] == "(") depth++;
            else if (tokens[index] == ")") depth--;
            index++;
        } while (index < tokens.Count && depth > 0);

        if (depth != 0)
        {
            throw new FormatException("Dấu ngoặc đơn '(' và ')' không cân bằng.");
        }
    }

    private static List<string> Tokenize(string input)
    {
        var tokens = new List<string>();
        int i = 0;

        while (i < input.Length)
        {
            char c = input[i];

            if (char.IsWhiteSpace(c) || c == ',')
            {
                i++;
                continue;
            }

            // Bỏ qua comment dạng # ...
            if (c == '#')
            {
                while (i < input.Length && input[i] != '\n') i++;
                continue;
            }

            if (c is '{' or '}' or '(' or ')' or ':')
            {
                tokens.Add(c.ToString());
                i++;
                continue;
            }

            if (c == '"')
            {
                var sb = new StringBuilder();
                sb.Append(c);
                i++;
                while (i < input.Length && input[i] != '"')
                {
                    if (input[i] == '\\' && i + 1 < input.Length)
                    {
                        sb.Append(input[i]);
                        i++;
                    }
                    sb.Append(input[i]);
                    i++;
                }
                if (i >= input.Length)
                {
                    throw new FormatException("Chuỗi literal chưa được đóng dấu '\"'.");
                }
                sb.Append('"');
                i++;
                tokens.Add(sb.ToString());
                continue;
            }

            int start = i;
            while (i < input.Length &&
                   !char.IsWhiteSpace(input[i]) &&
                   input[i] is not ('{' or '}' or '(' or ')' or ':' or ',' or '#'))
            {
                i++;
            }
            tokens.Add(input[start..i]);
        }

        return tokens;
    }

    // =========================================================================
    // 2. RESOLVER ĐỆ QUY: GIẢI QUYẾT DỮ LIỆU THEO TỪNG CẤP TRƯỜNG ĐƯỢC YÊU CẦU
    // =========================================================================
    private Dictionary<string, object?> ResolveRootFields(IReadOnlyList<GraphqlFieldNode> rootFields)
    {
        var result = new Dictionary<string, object?>();

        foreach (var field in rootFields)
        {
            switch (field.Name)
            {
                case "doctors":
                    EnsureHasSelection(field);
                    var doctors = _getDoctors();
                    result[field.Name] = ResolveCollection(doctors, field.Children, ResolveDoctorField);
                    break;

                case "slots":
                    EnsureHasSelection(field);
                    var slots = _getSlots();
                    result[field.Name] = ResolveCollection(slots, field.Children, ResolveSlotField);
                    break;

                case "appointments":
                    EnsureHasSelection(field);
                    var appointments = _getAppointments();
                    result[field.Name] = ResolveCollection(appointments, field.Children, ResolveAppointmentField);
                    break;

                case "queueTickets":
                    EnsureHasSelection(field);
                    var tickets = _getQueueTickets();
                    result[field.Name] = ResolveCollection(tickets, field.Children, ResolveQueueTicketField);
                    break;

                default:
                    throw new InvalidOperationException($"Trường gốc '{field.Name}' không được hỗ trợ trên Query root.");
            }
        }

        return result;
    }

    /// <summary>
    /// Hàm đệ quy giải quyết một tập các bản ghi theo danh sách GraphqlFieldNode được chọn.
    /// </summary>
    private List<Dictionary<string, object?>> ResolveCollection<T>(
        IEnumerable<T> items,
        IReadOnlyList<GraphqlFieldNode> selectedFields,
        Func<T, GraphqlFieldNode, object?> memberResolver)
    {
        var output = new List<Dictionary<string, object?>>();
        foreach (var item in items)
        {
            output.Add(ResolveObject(item, selectedFields, memberResolver));
        }
        return output;
    }

    /// <summary>
    /// Hàm đệ quy giải quyết một đối tượng đơn lẻ dựa trên các trường con yêu cầu.
    /// </summary>
    private Dictionary<string, object?> ResolveObject<T>(
        T item,
        IReadOnlyList<GraphqlFieldNode> selectedFields,
        Func<T, GraphqlFieldNode, object?> memberResolver)
    {
        var obj = new Dictionary<string, object?>();
        foreach (var field in selectedFields)
        {
            obj[field.Name] = memberResolver(item, field);
        }
        return obj;
    }

    private object? ResolveDoctorField(Doctor doctor, GraphqlFieldNode field)
    {
        switch (field.Name.ToLowerInvariant())
        {
            case "id":
                EnsureScalar(field);
                return doctor.Id;
            case "name":
            case "fullname":
                EnsureScalar(field);
                return doctor.FullName;
            case "specialty":
                EnsureScalar(field);
                return doctor.Specialty;
            case "roomnumber":
                EnsureScalar(field);
                return doctor.RoomNumber;
            case "isactive":
                EnsureScalar(field);
                return doctor.IsActive;
            case "maxdailypatients":
                EnsureScalar(field);
                return doctor.MaxDailyPatients;

            // Quan hệ lồng nhau 1-N: Doctor -> TimeSlots (đệ quy)
            case "slots":
                EnsureHasSelection(field);
                var doctorSlots = _getSlots().Where(s => s.DoctorId == doctor.Id);
                return ResolveCollection(doctorSlots, field.Children, ResolveSlotField);

            // Quan hệ lồng nhau 1-N: Doctor -> Appointments (đệ quy)
            case "appointments":
                EnsureHasSelection(field);
                var doctorAppointments = _getAppointments().Where(a => a.DoctorId == doctor.Id);
                return ResolveCollection(doctorAppointments, field.Children, ResolveAppointmentField);

            // Quan hệ lồng nhau 1-N: Doctor -> QueueTickets (đệ quy)
            case "queuetickets":
                EnsureHasSelection(field);
                var doctorTickets = _getQueueTickets().Where(t => t.DoctorId == doctor.Id);
                return ResolveCollection(doctorTickets, field.Children, ResolveQueueTicketField);

            default:
                throw new InvalidOperationException($"Trường '{field.Name}' không tồn tại trên kiểu Doctor.");
        }
    }

    private object? ResolveSlotField(TimeSlot slot, GraphqlFieldNode field)
    {
        switch (field.Name.ToLowerInvariant())
        {
            case "id":
                EnsureScalar(field);
                return slot.Id;
            case "doctorid":
                EnsureScalar(field);
                return slot.DoctorId;
            case "starttime":
                EnsureScalar(field);
                return slot.StartTime;
            case "endtime":
                EnsureScalar(field);
                return slot.EndTime;
            case "isbooked":
                EnsureScalar(field);
                return slot.IsBooked;
            case "isavailable":
                EnsureScalar(field);
                return !slot.IsBooked;
            case "maxcapacity":
                EnsureScalar(field);
                return slot.MaxCapacity;

            // Hỗ trợ đệ quy ngược Slot -> Doctor
            case "doctor":
                EnsureHasSelection(field);
                var doctor = _getDoctors().FirstOrDefault(d => d.Id == slot.DoctorId);
                return doctor is null ? null : ResolveObject(doctor, field.Children, ResolveDoctorField);

            default:
                throw new InvalidOperationException($"Trường '{field.Name}' không tồn tại trên kiểu TimeSlot.");
        }
    }

    private object? ResolveAppointmentField(AppointmentModel appointment, GraphqlFieldNode field)
    {
        switch (field.Name.ToLowerInvariant())
        {
            case "id":
                EnsureScalar(field);
                return appointment.Id;
            case "patientid":
                EnsureScalar(field);
                return appointment.PatientId;
            case "patientname":
                EnsureScalar(field);
                var patient = _getPatients().FirstOrDefault(p => p.Id == appointment.PatientId);
                return patient?.FullName ?? $"Bệnh nhân #{appointment.PatientId.ToString()[..4]}";
            case "doctorid":
                EnsureScalar(field);
                return appointment.DoctorId;
            case "timeslotid":
                EnsureScalar(field);
                return appointment.TimeSlotId;
            case "appointmentdate":
                EnsureScalar(field);
                return appointment.AppointmentDate;
            case "status":
                EnsureScalar(field);
                return appointment.Status.ToString();
            case "reason":
                EnsureScalar(field);
                return appointment.Reason;
            case "createdat":
                EnsureScalar(field);
                return appointment.CreatedAt;
            case "updatedat":
                EnsureScalar(field);
                return appointment.UpdatedAt;

            // Đệ quy Appointment -> Patient
            case "patient":
                EnsureHasSelection(field);
                var p = _getPatients().FirstOrDefault(x => x.Id == appointment.PatientId);
                return p is null ? null : ResolveObject(p, field.Children, ResolvePatientField);

            // Đệ quy Appointment -> Doctor
            case "doctor":
                EnsureHasSelection(field);
                var d = _getDoctors().FirstOrDefault(x => x.Id == appointment.DoctorId);
                return d is null ? null : ResolveObject(d, field.Children, ResolveDoctorField);

            // Đệ quy Appointment -> TimeSlot
            case "slot":
                EnsureHasSelection(field);
                var s = _getSlots().FirstOrDefault(x => x.Id == appointment.TimeSlotId);
                return s is null ? null : ResolveObject(s, field.Children, ResolveSlotField);

            // Đệ quy Appointment -> QueueTicket
            case "queueticket":
                EnsureHasSelection(field);
                var t = _getQueueTickets().FirstOrDefault(x => x.AppointmentId == appointment.Id);
                return t is null ? null : ResolveObject(t, field.Children, ResolveQueueTicketField);

            default:
                throw new InvalidOperationException($"Trường '{field.Name}' không tồn tại trên kiểu Appointment.");
        }
    }

    private static object? ResolvePatientField(Patient patient, GraphqlFieldNode field)
    {
        return field.Name.ToLowerInvariant() switch
        {
            "id" => ReturnScalar(field, patient.Id),
            "fullname" or "name" => ReturnScalar(field, patient.FullName),
            "phonenumber" => ReturnScalar(field, patient.PhoneNumber),
            "email" => ReturnScalar(field, patient.Email),
            "dateofbirth" => ReturnScalar(field, patient.DateOfBirth),
            "address" => ReturnScalar(field, patient.Address),
            "createdat" => ReturnScalar(field, patient.CreatedAt),
            _ => throw new InvalidOperationException($"Trường '{field.Name}' không tồn tại trên kiểu Patient.")
        };
    }

    private static object? ResolveQueueTicketField(QueueTicket ticket, GraphqlFieldNode field)
    {
        return field.Name.ToLowerInvariant() switch
        {
            "id" => ReturnScalar(field, ticket.Id),
            "appointmentid" => ReturnScalar(field, ticket.AppointmentId),
            "doctorid" => ReturnScalar(field, ticket.DoctorId),
            "ticketnumber" => ReturnScalar(field, ticket.TicketNumber),
            "estimatedtime" => ReturnScalar(field, ticket.EstimatedTime),
            "status" => ReturnScalar(field, ticket.Status),
            "createdat" => ReturnScalar(field, ticket.CreatedAt),
            _ => throw new InvalidOperationException($"Trường '{field.Name}' không tồn tại trên kiểu QueueTicket.")
        };
    }

    private static object? ReturnScalar(GraphqlFieldNode field, object? value)
    {
        EnsureScalar(field);
        return value;
    }

    private static void EnsureHasSelection(GraphqlFieldNode field)
    {
        if (field.Children.Count == 0)
        {
            throw new InvalidOperationException($"Trường đối tượng/danh sách '{field.Name}' bắt buộc phải chỉ định khối trường con {{ ... }}.");
        }
    }

    private static void EnsureScalar(GraphqlFieldNode field)
    {
        if (field.Children.Count > 0)
        {
            throw new InvalidOperationException($"Trường vô hướng '{field.Name}' không thể chứa khối trường con {{ ... }}.");
        }
    }
}
