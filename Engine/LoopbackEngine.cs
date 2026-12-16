using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Threading;

namespace MiniROP.Engine;
aaa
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

public record OrderRequest(string ItemId, string From, string To);
public record OrderResponse(string OrderId, string AssignedRobot, string Status);

public static class ChaosRuntime
{
    public static ObservableCollection<PacketTrace> Traces { get; } = [];
    private static readonly ConcurrentQueue<TaskCompletionSource<bool>> _stepQueue = new();
    private static readonly Stopwatch _simClock = Stopwatch.StartNew();
    private static int _pauseDepth;
    private static int _seq;

    public static ReplayMode Mode { get; set; } = ReplayMode.SlowMotion;
    public static int SlowMotionDelayMs { get; set; } = 1200;

    // UI 렌더링/싱글스텝 대기 시간을 제외한 순수 시뮬레이션 경과 시각 (Rate Limit 윈도우 계산용)
    public static TimeSpan SimElapsed => _simClock.Elapsed;

    // 시나리오 공통 제어 스위치 및 집계 카운터
    public static bool DefenseEnabled { get; set; } = true;
    public static bool RateLimitEnabled { get; set; } = false;
    public static bool DropNextResponse { get; set; } = false;

    public static int DispatchedRobotCount { get; set; } = 0;
    public static int Blocked429Count { get; set; } = 0;
    public static bool OrphanedCargoIncident { get; set; } = false;

    public static event Action<PacketTrace>? TraceAdded;
    public static event Action<bool>? StepWaitingChanged;

    public static void Reset()
    {
        _seq = 0;
        DispatchedRobotCount = 0;
        Blocked429Count = 0;
        OrphanedCargoIncident = false;
        DropNextResponse = false;
        RateLimitEnabled = false;

        ReleaseAllPendingSteps();
        _pauseDepth = 0;
        _simClock.Restart();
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

        // UI 애니메이션 및 싱글스텝 대기 중에는 Rate Limit 시계를 일시정지
        if (Interlocked.Increment(ref _pauseDepth) == 1)
            _simClock.Stop();

        try
        {
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                Traces.Add(item);
                TraceAdded?.Invoke(item);
            }, DispatcherPriority.Background);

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
        finally
        {
            if (Interlocked.Decrement(ref _pauseDepth) == 0)
                _simClock.Start();
        }
    }
}

public class LoopbackServerHost
{
    private WebApplication? _ropApp;
    private readonly ConcurrentDictionary<string, OrderResponse> _idempotencyCache = new();
    private readonly ConcurrentDictionary<string, string> _orderStates = new();

    private readonly object _rateLimitLock = new();
    private int _windowRequestCount = 0;
    private TimeSpan _windowResetAt = TimeSpan.Zero;

    public int MaxRequestsPerWindow { get; set; } = 3;
    public int RetryAfterSeconds { get; set; } = 2;

    public void ResetServerState()
    {
        _idempotencyCache.Clear();
        _orderStates.Clear();
        lock (_rateLimitLock)
        {
            _windowRequestCount = 0;
            _windowResetAt = TimeSpan.Zero;
        }
    }

    // 현장 AMR(SlotD)이 화물을 적재하고 주행을 시작했음을 MQTT로 보고하는 단계 시뮬레이션
    public async Task SimulateAmrLoadedMovingAsync(string orderId, string robotId, string itemId)
    {
        _orderStates[orderId] = "LOADED_MOVING";
        await ChaosRuntime.LogAsync("SlotD", "SlotB", "MQTT",
            $"{robotId} 상태 보고: 화물({itemId}) 적재 완료 및 주행 중(LOADED_MOVING)", "OK",
            $"Topic: vda5050/agv/{robotId}/state\nOrderId: {orderId}\ndriving: true\nloads: [{{ \"loadId\": \"{itemId}\" }}]\ninternalState: LOADED_MOVING");
    }

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://localhost:5000");
        _ropApp = builder.Build();

        // =====================================================================
        // [Day 2 추가 1] 최전방 429 Rate Limiting 미들웨어 (엔드포인트 진입 전 차단)
        // =====================================================================

        // 모든 요청을 처리하기 전에 최상단에서 예외처리
        _ropApp.Use(async (context, next) =>
        {
            // RateLimit 기능이 켜져있을때 
            if (ChaosRuntime.RateLimitEnabled && context.Request.Path.StartsWithSegments("/api/v1"))
            {
                bool isAllowed = true;
                int currentCount;

                lock (_rateLimitLock)
                {

                    // 특정기간(2초)동안 얼마나 많이 명령이 시도되었는지 체크하여 이후 진입 허용 여부 체크
                    var now = ChaosRuntime.SimElapsed;
                    if (now >= _windowResetAt)
                    {
                        _windowRequestCount = 0;
                        _windowResetAt = now + TimeSpan.FromSeconds(RetryAfterSeconds);
                    }

                    _windowRequestCount++;
                    currentCount = _windowRequestCount;

                    if (_windowRequestCount > MaxRequestsPerWindow)
                        isAllowed = false;
                }

                
                if (!isAllowed) // 이후 진입 허용 안함
                {
                    ChaosRuntime.Blocked429Count++;
                    await ChaosRuntime.LogAsync("SlotB", "SlotB", "MIDDLEWARE",
                        $"[429 선제 차단] 윈도우 허용량 초과({currentCount}/{MaxRequestsPerWindow}) → 엔드포인트 진입 전 즉시 거절!",
                        "BLOCKED",
                        $"Pipeline: RateLimitMiddleware (Short-Circuit)\nWindowQuota: {MaxRequestsPerWindow} req / {RetryAfterSeconds}s\nAction: Return 429 + Retry-After: {RetryAfterSeconds}");

                    context.Response.StatusCode = StatusCodes.Status429TooManyRequests; 
                    context.Response.Headers["Retry-After"] = RetryAfterSeconds.ToString();
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = "TOO_MANY_REQUESTS",
                        message = $"Rate limit exceeded ({MaxRequestsPerWindow} req/{RetryAfterSeconds}s). Retry after {RetryAfterSeconds}s.",
                        retryAfterSeconds = RetryAfterSeconds
                    });
                    return; // next() 미호출: 뒷단 비즈니스 로직/DB 보호
                }
            }

            await next();
        });

        // =====================================================================
        // [Day 1] 배차 생성 및 Idempotency-Key 중복 배차 방어 API
        // =====================================================================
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
            _orderStates[orderId] = "DISPATCHED";

            await ChaosRuntime.LogAsync("SlotB", "SlotD", "MQTT",
                $"{assignedRobot} 배차 하달 ({req.ItemId}: {req.From}→{req.To})", "OK",
                $"Topic: vda5050/agv/{assignedRobot}/order\nOrderId: {orderId}\nState: DISPATCHED");

            var responseBody = new OrderResponse(orderId, assignedRobot, "DISPATCHED");
            if (!string.IsNullOrEmpty(idemKey))
                _idempotencyCache[idemKey] = responseBody;

            return Results.Created($"/api/v1/orders/{orderId}", responseBody);
        });

        // =====================================================================
        // [Day 2 추가 2] 주문 취소 요청 시 도메인 상태 머신 검증 (409 Conflict 방어)
        // =====================================================================
        _ropApp.MapDelete("/api/v1/orders/{orderId}", async (string orderId) =>
        {
            if (!_orderStates.TryGetValue(orderId, out var currentState))
                return Results.NotFound(new { error = "ORDER_NOT_FOUND", orderId });

            // 방어 ON일 때: 화물 적재 주행 중(LOADED_MOVING)이면 강제 취소 거절!
            if (ChaosRuntime.DefenseEnabled && currentState == "LOADED_MOVING")
            {
                await ChaosRuntime.LogAsync("SlotB", "SlotB", "DOMAIN",
                    $"[409 상태 충돌 방어] {orderId} 화물 적재 주행 중({currentState}) → 강제 취소 거절!",
                    "BLOCKED",
                    $"OrderId: {orderId}\nCurrentState: {currentState}\nRule: LOADED_MOVING 상태에서는 즉시 DELETE 불가 (하역 또는 회송 선행 필수)");

                // 409 에러 발생 (현재 상태와 요청이 안맞음)
                return Results.Conflict(new
                {
                    error = "STATE_CONFLICT_LOADED_AMR",
                    orderId,
                    currentState,
                    resolution = "REROUTE_TO_RETURN_BUFFER",
                    message = "화물 적재 주행 중인 로봇은 즉시 취소할 수 없습니다. 회송 오더를 발행하세요."
                });
            }

            // 방어 OFF일 때: 적재 여부를 무시하고 취소시켜 현장에 유령 화물(Orphaned Cargo) 사고 발생!
            if (currentState == "LOADED_MOVING")
            {
                ChaosRuntime.OrphanedCargoIncident = true;
                await ChaosRuntime.LogAsync("SlotB", "SlotD", "MQTT",
                    $"⚠️ 상태 검증 미적용 → 적재 주행 중인 로봇 강제 정지/취소 하달! (유령 화물 고립)",
                    "DROPPED",
                    $"OrderId: {orderId}\nPreviousState: {currentState} -> CANCELED\nIncident: AMR stopped mid-corridor with loaded pallet!");
            }

            _orderStates[orderId] = "CANCELED";
            return Results.Ok(new { orderId, currentState = "CANCELED" });
        });

        await _ropApp.StartAsync();
    }

    public async Task StopAsync()
    {
        ChaosRuntime.ReleaseAllPendingSteps();
        if (_ropApp != null) await _ropApp.StopAsync();
    }
}

[DebuggerNonUserCode]
public class ChaosHttpHandler : DelegatingHandler
{
    public ChaosHttpHandler() : base(new HttpClientHandler()) { }

    [DebuggerHidden]
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var idemKey = request.Headers.Contains("Idempotency-Key")
            ? string.Join(",", request.Headers.GetValues("Idempotency-Key")) : "(없음)";

        var reqBody = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "(empty)";
        await ChaosRuntime.LogAsync("SlotA", "SlotB", "REST",
            $"{request.Method} {request.RequestUri?.PathAndQuery}", "OK",
            $"Request: {request.Method} {request.RequestUri?.PathAndQuery}\nIdempotency-Key: {idemKey}\nBody: {reqBody}");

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

        await ChaosRuntime.LogAsync("SlotB", "SlotA", "REST",
            $"{(int)response.StatusCode} {response.StatusCode}", tag, rawDetail);

        return response;
    }
}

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

// =========================================================================
// [Day 2 시나리오 B] EX-003: 적재 주행 중 취소 & 409 Conflict 상태 충돌 방어
// =========================================================================
public class Ex003Runner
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

        // 1. 정상 배차 생성 (ORD-5001 / AMR-01)
        var createRes = await _client.PostAsJsonAsync("/api/v1/orders",
            new OrderRequest("PLT-990", "DOCK-B", "LINE-07")); // 오더 생성됨
        var created = await createRes.Content.ReadFromJsonAsync<OrderResponse>(); // 받아온 오더를 Json로 역직렬화

        // orderID, robotID 가져오기
        string orderId = created?.OrderId ?? "ORD-5001"; 
        string robotId = created?.AssignedRobot ?? "AMR-01";

        // 2. 현장 로봇(SlotD)이 화물을 싣고 주행을 시작한다고 가정함 (상태값 변경)
        await server.SimulateAmrLoadedMovingAsync(orderId, robotId, "PLT-990"); 

        // 3. 상위 WMS(SlotA)가 현장 적재 사실을 모른 채 뒤늦게 배차 취소(DELETE) 전송
        var delRes = await _client.DeleteAsync($"/api/v1/orders/{orderId}");

        // 4. 409 Conflict 수신 시 상위 시스템이 회송 오더 절차로 안전 전환
        if (delRes.StatusCode == HttpStatusCode.Conflict)
        {
            var errBody = await delRes.Content.ReadAsStringAsync();
            await ChaosRuntime.LogAsync("SlotA", "SlotA", "INTERNAL",
                $"409 Conflict 감지 → 강제 취소 중단 및 '하역 버퍼 회송(Return-to-Buffer)' 절차로 전환",
                "RECOVERED",
                $"WMS Fallback Triggered:\n{errBody}");
        }
    }
}