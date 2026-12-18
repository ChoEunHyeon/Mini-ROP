using System.Diagnostics;
using System.Net.Http;

namespace MiniROP.Engine;

[DebuggerNonUserCode]
public class SceneHttpHandler : DelegatingHandler
{
    public SceneHttpHandler() : base(new HttpClientHandler()) { }

    [DebuggerHidden]
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var idemKey = request.Headers.Contains("Idempotency-Key")
            ? string.Join(",", request.Headers.GetValues("Idempotency-Key")) : "(없음)";

        var reqBody = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "(empty)";
        await SceneRuntime.LogAsync("SlotA", "SlotB", "REST",
            $"{request.Method} {request.RequestUri?.PathAndQuery}", "OK",
            $"Request: {request.Method} {request.RequestUri?.PathAndQuery}\nIdempotency-Key: {idemKey}\nBody: {reqBody}");

        var response = await base.SendAsync(request, cancellationToken);
        var resBody = await response.Content.ReadAsStringAsync(cancellationToken);

        if (SceneRuntime.DropNextResponse)
        {
            SceneRuntime.DropNextResponse = false;
            await SceneRuntime.LogAsync("SlotB", "SlotA", "REST",
                $"⚡ {(int)response.StatusCode} 응답 패킷 네트워크 순단 유실!", "DROPPED",
                $"서버는 이미 배차를 완료했으나 응답만 유실됨:\n{resBody}");

            throw new TaskCanceledException("Simulated Network Timeout (Response Dropped)");
        }

        // 우측 Raw 인스펙터에서 Retry-After, Location 등 응답 헤더까지 확인할 수 있도록 조합
        var headerLines = string.Join("\n", response.Headers.Select(h => $"{h.Key}: {string.Join(", ", h.Value)}"));
        var rawDetail = string.IsNullOrEmpty(headerLines)
            ? $"HTTP {(int)response.StatusCode} {response.StatusCode}\n\n{resBody}"
            : $"HTTP {(int)response.StatusCode} {response.StatusCode}\n{headerLines}\n\n{resBody}";

        bool isIdempotentReplay = response.Headers.Location?.OriginalString.Contains("replayed") == true;
        string tag = (int)response.StatusCode switch
        {
            429 or 409 => "BLOCKED",
            _ when isIdempotentReplay => "RECOVERED",
            _ => "OK"
        };

        await SceneRuntime.LogAsync("SlotB", "SlotA", "REST",
            $"{(int)response.StatusCode} {response.StatusCode}", tag, rawDetail);

        return response;
    }
}
