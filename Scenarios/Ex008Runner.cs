using MiniROP.Engine;

namespace MiniROP.Scenarios;

// =========================================================================
// [Day 6 시나리오] EX-008: 스피드게이트 보행자 새치기(IR 1회권 소진) 충돌 & 무단 통과(Tailgating) 방어
// =========================================================================
public class Ex008Runner
{
    public async Task<Ex008Result> RunAsync(RopServer rop, bool enableDefense)
    {
        SceneRuntime.Reset();
        rop.ResetServerState();
        SceneRuntime.DefenseEnabled = enableDefense;

        await using var gate01 = new SpeedGateAgent("GATE-01");
        await using var amr01 = new AmrAgent("AMR-01");

        await gate01.ConnectAsync();
        await amr01.ConnectAsync();

        // [장애 주입] 로봇이 게이트 건너편 보안 구역(N3_SECURE)으로 통과하려는 순간 급한 보행자가 앞으로 새치기 진입!
        amr01.OnBeforeNodeArrivalAsync = async targetNode =>
        {
            if (targetNode != "N3_SECURE") return true;

            await SceneRuntime.LogAsync("SlotC", "SlotC", "HUMAN-EVENT",
                "⚠️ [돌발 보행자 새치기] 열린 스피드게이트(GATE-01) 사이로 비인가 보행자가 AMR-01 앞을 가로질러 먼저 통과!",
                "WARN",
                "Unexpected Pedestrian Cut-in!\nIR Beam Crossed before AMR-01 cleared the gate.");

            if (!enableDefense)
                rop.Mqtt.PrepareGateWaiter();

            bool safeToPass = await gate01.SimulatePedestrianCutInAsync("AMR-01");

            if (!enableDefense)
                await rop.Mqtt.WaitForGateStateAsync(); // 충돌 에러 패킷 동기화

            return safeToPass;
        };

        if (!enableDefense)
        {
            // [방어 OFF] 사원증과 동일한 일반 1회 열림(OPEN_ONCE) 호출 후 게이트 통과 일괄 지시
            await rop.Mqtt.SendGateCommandAsync("GATE-01",
                new SpeedGateCommandMessage("GATE-01", "OPEN_ONCE", "AMR-01"),
                logSummary: "PUBLISH gate/cmd (일반 1회 통과 펄스 OPEN_ONCE — IR 1회 감지 시 즉시 닫힘)");

            await rop.Mqtt.SendOrderAsync("AMR-01",
                new Vda5050OrderMessage("ORD-9801", OrderUpdateId: 1, BaseNodes: ["N1_LOBBY", "N2_GATE_WAIT", "N3_SECURE"]),
                logSummary: "PUBLISH order (updateId: 1, Base: [N1_LOBBY→N2_GATE_WAIT→N3_SECURE] 게이트 통과 주행)");
        }
        else
        {
            // [방어 ON - Step 1] 게이트 직전 대기선(N2_GATE_WAIT)까지만 1차 이동
            await rop.Mqtt.SendOrderAsync("AMR-01",
                new Vda5050OrderMessage("ORD-9801", OrderUpdateId: 1, BaseNodes: ["N1_LOBBY", "N2_GATE_WAIT"]),
                logSummary: "PUBLISH order (updateId: 1, Base: [N1_LOBBY→N2_GATE_WAIT] 게이트 대기선 정차)");

            // [방어 ON - Step 2] 로봇 전용 통과 세션(ROBOT_PASS_HOLD) 개시 요청 (IR 자동 닫힘 억제 + 카운팅 시작)
            await rop.Mqtt.SendGateCommandAsync("GATE-01",
                new SpeedGateCommandMessage("GATE-01", "ROBOT_PASS_HOLD", "AMR-01"),
                logSummary: "PUBLISH gate/cmd (로봇 통과 세션 ROBOT_PASS_HOLD — 플랩 급폐쇄 억제 및 IR 감사 활성화)");

            // [방어 ON - Step 3] 게이트 홀드 확인 후 보안 구역(N3_SECURE)으로 주행 구간 연장 (updateId = 2)
            await rop.Mqtt.SendOrderAsync("AMR-01",
                new Vda5050OrderMessage("ORD-9801", OrderUpdateId: 2, BaseNodes: ["N2_GATE_WAIT", "N3_SECURE"]),
                logSummary: "PUBLISH order (updateId: 2, Base: [N2_GATE_WAIT→N3_SECURE] 보안 구역 통과 연장)");

            // [방어 ON - Step 4] 로봇 통과 안착 확인 후 게이트 폐쇄 및 IR 카운트(2명 감지) 보안 감사 경보 발송
            await rop.Mqtt.VerifyGateClearedAndAuditSecurityAsync(
                robotId: "AMR-01",
                requiredSecureNode: "N3_SECURE",
                gateId: "GATE-01");
        }

        return new Ex008Result(
            gate01.FlapCollisionIncident,
            gate01.AutoSlamPreventedCount,
            rop.Mqtt.TailgatingAlertRaised);
    }
}