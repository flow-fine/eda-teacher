using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

static class Chat
{
    public const string Greeting = "你好，请用一句中文问候我。";
    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 1024 * 1024 };
    public static async Task<object> Test((string Url,string Model,string? Key) d, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        using var req = new HttpRequestMessage(HttpMethod.Post, d.Url + "/chat/completions");
        if (d.Key != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", d.Key);
        req.Content = JsonContent.Create(new { model = d.Model, messages = new[] { new { role = "user", content = Greeting } }, stream = false });
        try
        {
            using var response = await Client.SendAsync(req, ct);
            JsonDocument? json = null;
            try { json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct)); }
            catch (JsonException) { }
            using (json)
            {
                var root = json?.RootElement ?? default;
                if (!response.IsSuccessStatusCode) throw new InputError(Error((int)response.StatusCode, root));
                var choices = Field(root,"choices");
                if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                    throw new InputError("服务回复格式不符，请检查协议和请求地址。");
                var content = Str(Field(choices[0],"message"),"content");
                if (string.IsNullOrWhiteSpace(content)) throw new InputError("服务未返回有效文本，请核对模型与协议。");
                return new { reply = content, requestedModel = d.Model, returnedModel = Str(root,"model"),
                    elapsedMs = timer.ElapsedMilliseconds, time = DateTimeOffset.Now };
            }
        }
        catch (OperationCanceledException) { throw new InputError("请求已取消或超时（30 秒），请检查服务后重试。"); }
        catch (HttpRequestException ex)
        {
            throw new InputError(ex.HttpRequestError switch {
                HttpRequestError.NameResolutionError => "无法解析服务地址，请检查主机名。",
                HttpRequestError.SecureConnectionError => "TLS 连接失败，请检查服务证书。",
                _ => "无法完成连接，请检查地址、端口、网络及响应大小。" });
        }
    }
    static JsonElement Field(JsonElement e,string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k,out var v) ? v : default;
    static string? Str(JsonElement e,string k) => Field(e,k) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    static string Error(int status, JsonElement root)
    {
        var e = Field(root,"error");
        string? code = Str(e,"code");
        var why = status switch {
            401 => "鉴权失败，请检查 API Key。",
            403 => "服务拒绝访问，请检查账户及模型权限。",
            429 => "请求受限，请检查额度或稍后重试。",
            >= 500 => "模型服务端异常，请稍后重试。",
            >= 300 and < 400 => "服务要求跳转，请核对并填写最终服务根地址。",
            _ when code?.Contains("model",StringComparison.OrdinalIgnoreCase) == true
                || Str(e,"param") == "model" || (Str(e,"message") ?? (root.ValueKind == JsonValueKind.Object ? Str(root,"error") : null)) is string msg
                && msg.Contains("model",StringComparison.OrdinalIgnoreCase) && (msg.Contains("not found",StringComparison.OrdinalIgnoreCase) || msg.Contains("does not exist",StringComparison.OrdinalIgnoreCase)) => "模型不可用，请检查模型 ID、安装状态或访问权限。",
            404 => "请求路径不存在，请核对服务根地址和协议前缀。",
            _ => "服务未接受请求，请检查地址、模型与聊天协议。" };
        return $"HTTP {status} · {why}";
    }
}
