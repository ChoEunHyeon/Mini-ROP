using MiniROP.Engine;

namespace MiniROP.Scenarios;

// =========================================================================
// [Day 4 시나리오] EX-005: 로봇 돌연사(전원 단락) & MQTT LWT 교차로 데드락 해제
// =========================================================================
public class Ex005Runner
{
    public async Task<Ex005Result> RunAsync(RopServer server, bool enableDefense)
    {
        SceneRuntime.Reset();
        server.ResetServerState();
        SceneRuntime.DefenseEnabled = enableDefense;

        // 로봇 두대 생성
        await using var amr01 = new AmrAgent("AMR-01");
        await using var amr02 = new AmrAgent("AMR-02");

        // 방어 ON일 때만 AMR-01이 브로커에 LWT(유언장)를 등록하고 접속
        await amr01.ConnectAsync(enableLwt: enableDefense, logLwtStatus: true);
        await amr02.ConnectAsync(enableLwt: enableDefense);

        // Step 1: AMR-01이 외길 교차로 N2 점유 Lock을 획득하고 진입 완료
        server.Mqtt.LockNode("N2", "AMR-01");
        await server.Mqtt.SendOrderAsync("AMR-01",
            new Vda5050OrderMessage("ORD-9501", OrderUpdateId: 1, BaseNodes: ["N1", "N2"]),
            logSummary: "PUBLISH order (AMR-01 교차로 N2 진입 허가 및 Node Lock 부여)");

        // Step 2: [장애 주입] 교차로 N2 한복판에서 AMR-01 배터리 전원 단락(돌연사)!
        if (enableDefense)
            server.Mqtt.PrepareLwtWaiter();

        await amr01.SimulatePowerLossAsync();

        if (enableDefense)
            await server.Mqtt.WaitForLwtAsync(); // 브로커가 LWT 유언장을 ROP에 배달할 때까지 동기화

        // Step 3: 후속 로봇 AMR-02가 교차로 N2 통과 경로([N4->N2->N5])로 배차 요청 (우회로: [N4->N6->N5])
        var (deadlock, rerouted) = await server.Mqtt.DispatchWithTrafficControlAsync(
            robotId: "AMR-02",
            orderId: "ORD-9502",
            primaryPath: ["N4", "N2", "N5"],
            bypassPath: ["N4", "N6", "N5"]);

        return new Ex005Result(deadlock, server.Mqtt.LwtDetectedCount, rerouted);
    }
}