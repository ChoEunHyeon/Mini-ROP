using MiniROP.Engine;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;

namespace MiniROP.Scenarios;

// =========================================================================
// [Day 2 시나리오 A] EX-002: API 트래픽 폭주 & 429 Rate Limit / Retry-After
// =========================================================================
public class Ex002Runner
{
    private readonly HttpClient _client = new(new ChaosHttpHandler())
    {
        BaseAddress = new Uri("http://localhost:5000"),
        Timeout = Timeout.InfiniteTimeSpan
    };

    public async Task RunAsync(LoopbackServerHost server, bool enableDefense)
    {
        ChaosRuntime.Reset();
        server.ResetServerState();
        ChaosRuntime.DefenseEnabled = enableDefense;
        ChaosRuntime.RateLimitEnabled = enableDefense; // 방어 ON일 때만 429 미들웨어 활성화

        // 짧은 순간에 4건 연속 버스트 요청 발사 (윈도우 허용량은 2초당 최대 3건)
        for (int seq = 1; seq <= 4; seq++)
        {
            var payload = new OrderRequest($"PLT-80{seq}", "INBOUND", $"CELL-0{seq}");

            while (true)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders")
                {
                    Content = JsonContent.Create(payload)
                };

                var res = await _client.SendAsync(req);

                if (res.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    int waitSec = 2;
                    if (res.Headers.TryGetValues("Retry-After", out var vals) &&
                        int.TryParse(vals.FirstOrDefault(), out int parsed))
                    {
                        waitSec = parsed;
                    }

                    await ChaosRuntime.LogAsync("SlotA", "SlotA", "INTERNAL",
                        $"요청 #{seq} [429 수신] → Retry-After({waitSec}초) 백오프 대기 후 재전송",
                        "WARN", $"RateLimit Backoff Triggered: Waiting {waitSec}s before retry.");

                    // 실제 대기 동안 ChaosRuntime._simClock이 흘러 서버 윈도우가 리셋됨
                    await Task.Delay(TimeSpan.FromSeconds(waitSec + 0.15));

                    await ChaosRuntime.LogAsync("SlotA", "SlotA", "INTERNAL",
                        $"백오프({waitSec}초) 완료 → 요청 #{seq} 안전 재전송",
                        "RECOVERED", "Window reset elapsed. Retrying burst request.");
                    continue;
                }

                break;
            }
        }
    }
}
