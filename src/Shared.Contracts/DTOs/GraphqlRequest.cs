namespace Shared.Contracts.DTOs;

/// <summary>
/// DTO tiếp nhận truy vấn GraphQL qua HTTP POST /graphql.
/// </summary>
public record GraphqlRequest
{
    public string Query { get; init; } = string.Empty;
    public string? OperationName { get; init; }
    public Dictionary<string, object?>? Variables { get; init; }
}
