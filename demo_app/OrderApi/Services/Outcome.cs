namespace OrderApi.Services;

/// <summary>What a service decided: the HTTP status and the JSON body to send back.</summary>
public record Outcome(int Status, object Body)
{
    public static Outcome Ok(object body) => new(StatusCodes.Status200OK, body);
    public static Outcome Created(object body) => new(StatusCodes.Status201Created, body);
    public static Outcome Error(int status, string message) => new(status, new { error = message });

    public IResult ToResult() => Results.Json(Body, statusCode: Status);
}
