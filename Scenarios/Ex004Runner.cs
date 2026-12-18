namespace MiniROP.Engine;

public class Ex004Runner
{
    public async Task<Ex004Result> RunAsync(RopServer server, bool enableDefense)
    {
        SceneRuntime.Reset();
        server.ResetServerState();
        SceneRuntime.DefenseEnabled = enableDefense;

        // ROP 서버(server.Mqtt)는 이미 상시 구동 중이므로, 테스트할 현장 로봇(Slot D)만 브로커에 투입
        await using var amr01 = new AmrAgent("AMR-01");
        await amr01.ConnectAsync();

        // Step 1: 1차 주행 허가 [N1 -> N2] (updateId = 1)
        await server.Mqtt.SendOrderAsync("AMR-01",
            new Vda5050OrderMessage("ORD-9001", OrderUpdateId: 1, BaseNodes: ["N1", "N2"]),
            logSummary: "PUBLISH order (updateId: 1, Base: [N1→N2] 1차 주행 허가)");

        // Step 2: 교차로 통과 후 구간 연장 [N2 -> N3] (updateId = 2)
        await server.Mqtt.SendOrderAsync("AMR-01",
            new Vda5050OrderMessage("ORD-9001", OrderUpdateId: 2, BaseNodes: ["N2", "N3"]),
            logSummary: "PUBLISH order (updateId: 2, Base: [N2→N3] 주행 구간 연장)");

        // Step 3: [장애 주입] Wi-Fi 로밍 중 밀렸던 옛날 패킷(updateId = 1)이 뒤늦게 중복 도착!
        await server.Mqtt.SendOrderAsync("AMR-01",
            new Vda5050OrderMessage("ORD-9001", OrderUpdateId: 1, BaseNodes: ["N1", "N2"], IsSimulatedDelayedDup: true),
            logSummary: "⚡ [Wi-Fi 로밍 지연/QoS1 재전송] 옛날 패킷(updateId: 1, [N1→N2]) 뒤늦게 중복 유입!",
            logTag: "WARN");

        return new Ex004Result(amr01.ReverseDriveIncident, amr01.RejectedStaleCount);
    }
}