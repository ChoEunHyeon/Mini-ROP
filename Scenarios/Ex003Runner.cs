using Microsoft.AspNetCore.Http;
using MiniROP.Engine;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;

namespace MiniROP.Scenarios;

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