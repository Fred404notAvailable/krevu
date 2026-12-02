using System.Security.Cryptography;
using System.Text.Json;
using Krevu.Api.Logging;
using Krevu.Contracts;

namespace Krevu.Api.Http;

/// <summary>Reading bodies against the contract and writing answers with the contract's serializer.</summary>
public static class Wire
{
    /// <summary>Answer with a contract type, written exactly as the contract says.</summary>
    public static IResult Json<T>(T value, int status = 200) =>
        Results.Text(KrevuJson.Write(value), "application/json; charset=utf-8", statusCode: status);

    public static IResult Error(int status, ApiErrorError error, string message, IReadOnlyList<string>? details = null) =>
        Json(new ApiError { Error = error, Message = message, Details = details }, status);

    public static IResult NotFound(string what) => Error(404, ApiErrorError.NotFound, $"No {what}.");

    /// <summary>
    /// Read the body as <typeparamref name="T"/>: the schema first, then the strict reader
    /// and the plan rules. Anything else gets 400 with each problem.
    /// </summary>
    public static async Task<Body<T>> ReadAsync<T>(HttpRequest request) where T : class
    {
        string text;
        using (var reader = new StreamReader(request.Body)) text = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);
        try
        {
            return new Body<T>(KrevuJson.Read<T>(text), null);
        }
        catch (JsonException e)
        {
            var details = e.Message.Split("; ", StringSplitOptions.RemoveEmptyEntries).Select(Redactor.Text).ToList();
            return new Body<T>(null, Error(400, ApiErrorError.InvalidBody, "The body does not follow the contract.", details));
        }
    }

    /// <summary>An enum value as the contract writes it ("plan-gate", "api_backend").</summary>
    public static string Enum<T>(T value) where T : struct, System.Enum => JsonSerializer.Serialize(value, KrevuJson.Options).Trim('"');

    public static T ParseEnum<T>(string wire) where T : struct, System.Enum => JsonSerializer.Deserialize<T>($"\"{wire}\"", KrevuJson.Options);

    public static string NewId(string prefix) => $"{prefix}_{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6))}";
}

public readonly record struct Body<T>(T? Value, IResult? Problem) where T : class;

/// <summary>Times in the one wire form: 2026-12-02T09:30:00.000Z.</summary>
public static class Clock
{
    public static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
    public static string Now(TimeProvider time) => Iso(time.GetUtcNow());
}
