using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using System.Collections.Concurrent;

namespace MiniROP.Engine;

public class RopServer
{
    private WebApplication? _ropApp;
    
    public RopMqtt Mqtt { get; } = new();// ROP 서버 본체가 자신의 하위 MQTT 관제 모듈을 부품으로 소유!
    private readonly ConcurrentDictionary<string, OrderResponse> _idempotencyCache = new();
    private readonly ConcurrentDictionary<string, string> _orderStates = new();

    private readonly object _rateLimitLock = new();
    private int _windowRequestCount = 0;
    private TimeSpan _windowResetAt = TimeSpan.Zero;

    public int MaxRequestsPerWindow { get; set; } = 3;
    public int RetryAfterSeconds { get; set; } = 2;
    public int WebhookReceivedCount { get; private set; } = 0; //  EMS 웹훅 수신 카운터

    // 로직 재시작, 초기화 위함
    public void ResetServerState()
    {
        _idempotencyCache.Clear();
        _orderStates.Clear();
        Mqtt.ResetTrafficState(); // 교차로 Lock 초기화 추가
        WebhookReceivedCount = 0; // 웹훅 카운터 초기화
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


        // =====================================================================
        // [Day 5 / EX-007] 신축 승강기 EMS(:5002) 도착 이벤트를 수신하는 Webhook 엔드포인트
        // =====================================================================
        _ropApp.MapPost("/api/v1/webhooks/elevator", async (EmsWebhookPayload payload) =>
        {
            WebhookReceivedCount++;

            await ChaosRuntime.LogAsync("SlotB", "SlotB", "WEBHOOK-ACK",
                $"[Webhook 수신 완료] {payload.ElevatorId} {payload.Floor} 도착 (도어: {payload.DoorState}) → 200 OK 응답 반환",
                "RECOVERED",
                $"HTTP 200 OK\nEventType: {payload.EventType}\nFloor: {payload.Floor}\nDoorState: {payload.DoorState}\nHoldLocked: {payload.IsHoldLocked}");

            return Results.Ok(new { received = true, elevatorId = payload.ElevatorId, floor = payload.Floor });
        });

        await _ropApp.StartAsync();
        await Mqtt.ConnectAsync();
    }

    public async Task StopAsync()
    {
        ChaosRuntime.ReleaseAllPendingSteps();
        await Mqtt.DisposeAsync();
        if (_ropApp != null) await _ropApp.StopAsync();


    }
}
