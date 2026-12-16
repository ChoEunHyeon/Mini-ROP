using MiniROP.Engine;
using System.Net.Http;
using System.Net.Http.Json;

namespace MiniROP.Scenarios;

// =========================================================================
// [Day 1 시나리오] EX-001: 응답 유실 타임아웃 & Idempotency-Key 방어
// =========================================================================
public class Ex001Runner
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
        ChaosRuntime.DropNextResponse = true;

        var txKey = $"tx-{Guid.NewGuid().ToString()[..8]}";
        var payload = new OrderRequest("PLT-772", "DOCK-A", "LINE-03");

        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders")
                {
                    Content = JsonContent.Create(payload)
                };
                req.Headers.Add("Idempotency-Key", txKey);

                await _client.SendAsync(req);
                break;
            }
            catch (TaskCanceledException)
            {
                await ChaosRuntime.LogAsync("SlotA", "SlotA", "INTERNAL",
                    $"응답 타임아웃 감지 → 동일 Idempotency-Key({txKey})로 자동 재전송(Retry #{attempt})",
                    "WARN", "Client Retry Policy Triggered");
            }
        }
    }
}
