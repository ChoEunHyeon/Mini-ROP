using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace MiniROP.Engine;

// 신축 빌딩 승강기 EMS 전용 HTTP DTO
public record EmsCallRequest(string RobotId, string TargetFloor, bool HoldDoor, string CallbackUrl);
public record EmsDepartRequest(string TargetFloor, string CallbackUrl);
public record EmsAcceptedResponse(string CallId, string ElevatorId, string CurrentFloor, string DoorState, string Status);
public record EmsWebhookPayload(string EventType, string ElevatorId, string Floor, string DoorState, bool IsHoldLocked);
public record Ex007Result(bool ClosedDoorCollision, int WebhookReceivedCount, bool ReachedTargetFloor);

// Slot C: 신축 빌딩 승강기 제조사 연동 서버 (MQTT 미사용 / 순수 REST + Webhook, Port: 5002)
public class EmsServer
{
    public const string BaseUrl = "http://localhost:5002";
    private WebApplication? _emsApp;
    private readonly HttpClient _webhookClient = new() { Timeout = Timeout.InfiniteTimeSpan };

    public string CurrentFloor { get; private set; } = "8F";
    public string DoorState { get; private set; } = "CLOSED";
    public bool IsHoldLocked { get; private set; }

    private string _registeredCallbackUrl = "";
    private bool _pendingHoldDoor;

    public void ResetState()
    {
        CurrentFloor = "8F"; // 초기 상태: 8층에 닫힌 채 대기 중
        DoorState = "CLOSED";
        IsHoldLocked = false;
        _registeredCallbackUrl = "";
        _pendingHoldDoor = false;
    }

    public bool IsReadyForBoardingAt1F => CurrentFloor == "1F" && DoorState is "OPEN" or "HELD_OPEN";
    public bool ReachedTargetFloor => CurrentFloor == "5F";

    public async Task StartAsync()
    {
        if (_emsApp != null) return;

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(BaseUrl);
        _emsApp = builder.Build();

        // 1. 승강기 호출 API: 물리적 이동 시간이 걸리므로 200 OK 대신 202 Accepted 즉시 반환
        _emsApp.MapPost("/ems/v1/elevators/{elevatorId}/calls", (string elevatorId, EmsCallRequest req) =>
        {
            _registeredCallbackUrl = req.CallbackUrl;
            _pendingHoldDoor = req.HoldDoor;

            var callId = $"CALL-{Random.Shared.Next(100, 999)}";
            var res = new EmsAcceptedResponse(
                CallId: callId,
                ElevatorId: elevatorId,
                CurrentFloor: CurrentFloor,
                DoorState: DoorState,
                Status: $"ACCEPTED_MOVING_{CurrentFloor}_TO_{req.TargetFloor}");

            return Results.Accepted($"/ems/v1/calls/{callId}", res);
        });

        // 2. 탑승 완료 후 목적층 출발 API: 도어 잠금 해제 후 202 Accepted 반환
        _emsApp.MapPost("/ems/v1/elevators/{elevatorId}/depart", (string elevatorId, EmsDepartRequest req) =>
        {
            _registeredCallbackUrl = req.CallbackUrl;
            IsHoldLocked = false;
            DoorState = "CLOSED_MOVING";

            var callId = $"MOVE-{Random.Shared.Next(100, 999)}";
            var res = new EmsAcceptedResponse(
                CallId: callId,
                ElevatorId: elevatorId,
                CurrentFloor: CurrentFloor,
                DoorState: DoorState,
                Status: $"DEPARTED_TO_{req.TargetFloor}");

            return Results.Accepted($"/ems/v1/calls/{callId}", res);
        });

        await _emsApp.StartAsync();
    }

    // 승강기가 층 이동을 마쳤을 때 ROP의 Webhook URL로 역방향 HTTP POST 콜백 발송
    public async Task CompleteTravelAndFireWebhookAsync(string elevatorId, string arrivedFloor, string eventType)
    {
        CurrentFloor = arrivedFloor;
        IsHoldLocked = eventType == "ELEVATOR_ARRIVED" && _pendingHoldDoor;
        DoorState = IsHoldLocked ? "HELD_OPEN" : "OPEN";

        if (string.IsNullOrEmpty(_registeredCallbackUrl)) return;

        var payload = new EmsWebhookPayload(eventType, elevatorId, CurrentFloor, DoorState, IsHoldLocked);
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });

        await ChaosRuntime.LogAsync("SlotC", "SlotB", "WEBHOOK",
            $"POST /api/v1/webhooks/elevator ({eventType}: {arrivedFloor} 도착 및 도어 {DoorState})",
            "OK",
            $"POST {_registeredCallbackUrl}\nContent-Type: application/json\n\n{json}");

        await _webhookClient.PostAsJsonAsync(_registeredCallbackUrl, payload);
    }

    public async Task StopAsync()
    {
        if (_emsApp != null)
            await _emsApp.StopAsync();
    }
}