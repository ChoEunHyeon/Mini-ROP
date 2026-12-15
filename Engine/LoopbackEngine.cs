using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace MiniROP.Engine;

public enum ReplayMode
{
    SlowMotion, // 0.8초 간격으로 한 줄씩 자동 재생
    SingleStep, // [다음 패킷 ▶] 버튼을 누를 때마다 1단계씩 진행
    Instant     // 지연 없이 즉시 실행
}

public record PacketTrace(
    int Seq,
    string Timestamp,
    string FromSlot,
    string ToSlot,
    string Protocol,
    string Summary,
    string StatusTag,
    string RawDetail);

public static class ChaosRuntime
{
    public static ObservableCollection<PacketTrace> Traces { get; } = [];
    private static readonly ConcurrentQueue<TaskCompletionSource<bool>> _stepQueue = new();
    private static int _seq;

    public static ReplayMode Mode { get; set; } = ReplayMode.SlowMotion;
    public static int SlowMotionDelayMs { get; set; } = 800;

    public static bool DefenseEnabled { get; set; } = true;
    public static bool DropNextResponse { get; set; } = false;
    public static int DispatchedRobotCount { get; set; } = 0;

    // 새 패킷이 추가될 때 UI 자동 선택·스크롤 및 대기 상태 알림용 이벤트
    public static event Action<PacketTrace>? TraceAdded;
    public static event Action<bool>? StepWaitingChanged;

    public static void Reset()
    {
        _seq = 0;
        DispatchedRobotCount = 0;
        ReleaseAllPendingSteps();
        Application.Current.Dispatcher.Invoke(() => Traces.Clear());
    }

    public static void NextStep()
    {
        if (_stepQueue.TryDequeue(out var tcs))
        {
            StepWaitingChanged?.Invoke(!_stepQueue.IsEmpty);
            tcs.TrySetResult(true);
        }
    }

    public static void ReleaseAllPendingSteps()
    {
        while (_stepQueue.TryDequeue(out var tcs))
            tcs.TrySetResult(true);
        StepWaitingChanged?.Invoke(false);
    }

    public static async Task LogAsync(string from, string to, string proto, string summary, string tag, string raw)
    {
        var item = new PacketTrace(
            Interlocked.Increment(ref _seq),
            DateTime.Now.ToString("HH:mm:ss.fff"),
            from, to, proto, summary, tag, raw);

        // 1. UI 컬렉션에 추가하고 화면 렌더링이 실제로 끝날 때까지(Background) 대기
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            Traces.Add(item);
            TraceAdded?.Invoke(item);
        }, DispatcherPriority.Background);

        // 2. 재생 모드에 따라 호흡 조절 또는 수동 버튼 입력 대기
        if (Mode == ReplayMode.SlowMotion)
        {
            await Task.Delay(SlowMotionDelayMs);
        }
        else if (Mode == ReplayMode.SingleStep)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _stepQueue.Enqueue(tcs);
            Application.Current.Dispatcher.Invoke(() => StepWaitingChanged?.Invoke(true));
            await tcs.Task;
        }
    }
}

public class LoopbackServerHost
{
    private WebApplication? _ropApp;
    private readonly ConcurrentDictionary<string, object> _idempotencyCache = new();

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://localhost:5000");
        _ropApp = builder.Build();

        // 비동기(async) 엔드포인트로 변경하여 서버 내부 단계도 화면에 하나씩 표시
        _ropApp.MapPost("/api/v1/orders", async (HttpContext ctx, OrderRequest req) =>
        {
            var idemKey = ctx.Request.Headers["Idempotency-Key"].ToString();

            if (ChaosRuntime.DefenseEnabled && !string.IsNullOrEmpty(idemKey)
                && _idempotencyCache.TryGetValue(idemKey, out var cachedResult))
            {
                await ChaosRuntime.LogAsync("SlotB", "SlotB", "INTERNAL",
                    $"멱등키 캐시 히트({idemKey}) → 중복 배차 차단!", "RECOVERED",
                    "Cached Response Replayed without dispatching new AMR.");
                return Results.Created("/api/v1/orders/replayed", cachedResult);
            }

            int robotNo = ++ChaosRuntime.DispatchedRobotCount;
            var orderId = $"ORD-{5000 + robotNo}";
            var assignedRobot = $"AMR-0{robotNo}";

            await ChaosRuntime.LogAsync("SlotB", "SlotD", "MQTT",
                $"{assignedRobot} 배차 하달 ({req.ItemId}: {req.From}→{req.To})", "OK",
                $"Topic: vda5050/agv/{assignedRobot}/order\nOrderId: {orderId}");

            var responseBody = new { orderId, assignedRobot, status = "DISPATCHED" };
            if (!string.IsNullOrEmpty(idemKey))
                _idempotencyCache[idemKey] = responseBody;

            return Results.Created($"/api/v1/orders/{orderId}", responseBody);
        });

        await _ropApp.StartAsync();
    }

    public async Task StopAsync()
    {
        ChaosRuntime.ReleaseAllPendingSteps();
        if (_ropApp != null) await _ropApp.StopAsync();
    }
}

//[DebuggerNonUserCode]
public class ChaosHttpHandler : DelegatingHandler
{
    public ChaosHttpHandler() : base(new HttpClientHandler()) { }

    //[DebuggerHidden]
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var idemKey = request.Headers.Contains("Idempotency-Key")
            ? string.Join(",", request.Headers.GetValues("Idempotency-Key")) : "(없음)";

        var reqBody = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
        await ChaosRuntime.LogAsync("SlotA", "SlotB", "REST",
            $"{request.Method} {request.RequestUri?.AbsolutePath}", "OK",
            $"Idempotency-Key: {idemKey}\nBody: {reqBody}");

        var response = await base.SendAsync(request, cancellationToken);
        var resBody = await response.Content.ReadAsStringAsync(cancellationToken);

        if (ChaosRuntime.DropNextResponse)
        {
            ChaosRuntime.DropNextResponse = false;
            await ChaosRuntime.LogAsync("SlotB", "SlotA", "REST",
                $"⚡ {(int)response.StatusCode} 응답 패킷 네트워크 순단 유실!", "DROPPED",
                $"서버는 이미 배차를 완료했으나 응답만 유실됨:\n{resBody}");

            throw new TaskCanceledException("Simulated Network Timeout (Response Dropped)");
        }

        var tag = ChaosRuntime.DefenseEnabled && idemKey != "(없음)" ? "RECOVERED" : "OK";
        await ChaosRuntime.LogAsync("SlotB", "SlotA", "REST",
            $"{(int)response.StatusCode} {response.StatusCode}", tag, resBody);

        return response;
    }
}

public class Ex001Runner
{
    private readonly HttpClient _client = new(new ChaosHttpHandler())
    {
        BaseAddress = new Uri("http://localhost:5000"),
        // 수동 1스텝이나 디버깅 중 오래 멈춰 있어도 자체 타임아웃이 나지 않도록 무한 대기 설정
        Timeout = Timeout.InfiniteTimeSpan
    };

    public async Task RunAsync(bool enableDefense, bool injectDropFault)
    {
        ChaosRuntime.Reset();
        ChaosRuntime.DefenseEnabled = enableDefense;
        ChaosRuntime.DropNextResponse = injectDropFault;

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

public record OrderRequest(string ItemId, string From, string To);