using MiniROP.Engine;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace MiniROP.Scenarios;

// =========================================================================
// [Day 5 시나리오] EX-007: 신축 빌딩 승강기 EMS 연동 (REST 202 Accepted + Webhook 콜백)
// =========================================================================
public class Ex007Runner
{
    private readonly HttpClient _emsClient = new()
    {
        BaseAddress = new Uri(EmsServer.BaseUrl),
        Timeout = Timeout.InfiniteTimeSpan
    };
    private const string RopWebhookUrl = "http://localhost:5000/api/v1/webhooks/elevator";

    public async Task<Ex007Result> RunAsync(RopServer rop, EmsServer ems, bool enableDefense)
    {
        ChaosRuntime.Reset();
        rop.ResetServerState();
        ems.ResetState(); // EV-01 초기 위치: 8F 닫힘 상태
        ChaosRuntime.DefenseEnabled = enableDefense;

        bool closedDoorCollision = false;

        await using var amr01 = new AmrAgent("AMR-01");
        await amr01.ConnectAsync();

        // 로봇이 케이지 내부(N3_CABIN)로 진입하려 할 때 실제 1층 승강기 문이 열려 있는지 검증
        amr01.OnBeforeNodeArrivalAsync = async targetNode =>
        {
            if (targetNode != "N3_CABIN") return true;

            if (!ems.IsReadyForBoardingAt1F)
            {
                closedDoorCollision = true;
                await ChaosRuntime.LogAsync("SlotD", "SlotC", "HARDWARE",
                    $"⚡ [닫힌 승강장 도어 충돌 위험] EV-01은 아직 {ems.CurrentFloor}에서 이동 중(1F 도어: {ems.DoorState}) → 진입 불가!",
                    "DROPPED",
                    $"AMR-01 tried to enter N3_CABIN before Arrival Webhook!\nElevator Actual Floor: {ems.CurrentFloor}\n1F Landing Door: CLOSED");
                return false;
            }

            return true;
        };

        if (!enableDefense)
        {
            // [방어 OFF] 1. REST로 승강기 1F 호출 (응답: 202 Accepted - 아직 8F에서 출발만 한 상태)
            await PostToEmsAsync("/ems/v1/elevators/EV-01/calls",
                new EmsCallRequest("AMR-01", "1F", HoldDoor: false, CallbackUrl: RopWebhookUrl),
                "POST /ems/v1/elevators/EV-01/calls (1F 승강기 호출 요청)");

            // [방어 OFF] 2. 202 Accepted(2xx)를 '도착 완료'로 착각해 Webhook 대기 없이 즉시 진입 하달!
            await ChaosRuntime.LogAsync("SlotB", "SlotB", "BUG",
                "⚠️ [비동기 상태 오판] HTTP 202(접수됨)를 도착 완료로 착각 → Webhook 수신 전 탑승 명령 조기 발행!",
                "WARN",
                "Misinterpreted HTTP 202 Accepted as synchronous 200 OK (Door Open).");

            await rop.Mqtt.SendOrderAsync("AMR-01",
                new Vda5050OrderMessage("ORD-9701", OrderUpdateId: 1, BaseNodes: ["N1_1F", "N2_WAIT", "N3_CABIN"]),
                logSummary: "PUBLISH order (Webhook 미대기 상태로 [N1_1F→N2_WAIT→N3_CABIN] 조기 진입 하달)");
        }
        else
        {
            // [방어 ON - Step 1] 로봇을 1F 승강장 대기선(N2_WAIT)까지만 1차 이동 (MQTT VDA 5050)
            await rop.Mqtt.SendOrderAsync("AMR-01",
                new Vda5050OrderMessage("ORD-9701", OrderUpdateId: 1, BaseNodes: ["N1_1F", "N2_WAIT"]),
                logSummary: "PUBLISH order (updateId: 1, Base: [N1_1F→N2_WAIT] 승강장 대기점까지만 1차 이동)");

            // [방어 ON - Step 2] EMS 서버(:5002)로 1F 호출 + 도어 홀드 + Webhook 콜백 URL 등록 (REST)
            await PostToEmsAsync("/ems/v1/elevators/EV-01/calls",
                new EmsCallRequest("AMR-01", "1F", HoldDoor: true, CallbackUrl: RopWebhookUrl),
                "POST /ems/v1/elevators/EV-01/calls (1F 호출 + HoldDoor + Webhook URL 등록)");

            await ChaosRuntime.LogAsync("SlotB", "SlotB", "ASYNC-STATE",
                "[202 Accepted 비동기 대기] 승강기 이동 중(8F→1F) 인지 → AMR-01을 N2_WAIT에 홀딩하고 Webhook 대기",
                "OK",
                "ROP State: WAITING_FOR_EMS_WEBHOOK (Polling 불필요)");

            // [방어 ON - Step 3] 승강기 8F->1F 도착 완료 시 EMS(:5002)가 ROP(:5000)로 Webhook 콜백 전송!
            await ems.CompleteTravelAndFireWebhookAsync("EV-01", arrivedFloor: "1F", eventType: "ELEVATOR_ARRIVED");

            // [방어 ON - Step 4] Webhook 확인 직후 로봇에게 케이지 내부(N3_CABIN)로 Base 연장 (MQTT VDA 5050)
            await rop.Mqtt.SendOrderAsync("AMR-01",
                new Vda5050OrderMessage("ORD-9701", OrderUpdateId: 2, BaseNodes: ["N2_WAIT", "N3_CABIN"]),
                logSummary: "PUBLISH order (updateId: 2, [Webhook 검증 완료] N2_WAIT→N3_CABIN 내부 탑승 연장)");

            // [방어 ON - Step 5] 로봇 탑승 state 확인 후 EMS에 5F 목적층 출발 REST 요청 + 5F 도착 Webhook 수신
            await PostToEmsAsync("/ems/v1/elevators/EV-01/depart",
                new EmsDepartRequest("5F", RopWebhookUrl),
                "POST /ems/v1/elevators/EV-01/depart (탑승 안착 확인 → 홀드 해제 및 5F 출발 요청)");

            await ems.CompleteTravelAndFireWebhookAsync("EV-01", arrivedFloor: "5F", eventType: "DESTINATION_REACHED");
        }

        return new Ex007Result(closedDoorCollision, rop.WebhookReceivedCount, ems.ReachedTargetFloor);
    }

    private async Task PostToEmsAsync<T>(string path, T body, string summary)
    {
        var reqJson = JsonSerializer.Serialize(body, new JsonSerializerOptions { WriteIndented = true });
        await ChaosRuntime.LogAsync("SlotB", "SlotC", "REST",
            summary, "OK",
            $"POST {EmsServer.BaseUrl}{path}\nContent-Type: application/json\n\n{reqJson}");

        var res = await _emsClient.PostAsJsonAsync(path, body);
        var resBody = await res.Content.ReadAsStringAsync();
        var location = res.Headers.Location?.ToString() ?? "(none)";

        await ChaosRuntime.LogAsync("SlotC", "SlotB", "REST",
            $"{(int)res.StatusCode} {res.StatusCode} (비동기 작업 접수 완료 — Location: {location})",
            "OK",
            $"HTTP {(int)res.StatusCode} {res.StatusCode}\nLocation: {location}\n\n{resBody}");
    }
}