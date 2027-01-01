using System.Text.Json;

namespace InternalAssetLibrary.Server.Security;

internal sealed class ApiException(
    int statusCode,
    string code,
    string message,
    string? challenge = null) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
    public string? Challenge { get; } = challenge;
}

internal sealed class ApiExceptionMiddleware(RequestDelegate next, ILogger<ApiExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (ApiException exception) when (!context.Response.HasStarted)
        {
            if (exception.Challenge is not null)
            {
                context.Response.Headers.WWWAuthenticate = exception.Challenge;
            }

            await WriteProblemAsync(context, exception.StatusCode, exception.Code, exception.Message);
        }
        catch (BadHttpRequestException exception) when (!context.Response.HasStarted)
        {
            logger.LogInformation(exception, "Invalid HTTP request for {Method} {Path}.", context.Request.Method, context.Request.Path);
            await WriteProblemAsync(
                context,
                StatusCodes.Status400BadRequest,
                "invalid_request",
                "请求正文或参数格式无效。");
        }
        catch (Exception exception) when (!context.Response.HasStarted)
        {
            logger.LogError(exception, "Unhandled API error for {Method} {Path}.", context.Request.Method, context.Request.Path);
            await WriteProblemAsync(
                context,
                StatusCodes.Status500InternalServerError,
                "server_error",
                "服务器处理请求时发生错误。");
        }
    }

    private static async Task WriteProblemAsync(HttpContext context, int status, string code, string detail)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/problem+json; charset=utf-8";
        var problem = new
        {
            type = "about:blank",
            title = status switch
            {
                StatusCodes.Status400BadRequest => "请求无效",
                StatusCodes.Status401Unauthorized => "身份验证失败",
                StatusCodes.Status403Forbidden => "没有操作权限",
                StatusCodes.Status404NotFound => "资源不存在",
                StatusCodes.Status409Conflict => "请求发生冲突",
                StatusCodes.Status413PayloadTooLarge => "请求内容过大",
                StatusCodes.Status415UnsupportedMediaType => "不支持的媒体类型",
                StatusCodes.Status426UpgradeRequired => "需要更新客户端",
                StatusCodes.Status429TooManyRequests => "请求过于频繁",
                _ => "服务器错误"
            },
            status,
            detail,
            code,
            traceId = context.TraceIdentifier
        };
        await JsonSerializer.SerializeAsync(context.Response.Body, problem, cancellationToken: context.RequestAborted);
    }
}
