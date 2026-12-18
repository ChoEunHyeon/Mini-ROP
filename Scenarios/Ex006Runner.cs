using MiniROP.Engine;

namespace MiniROP.Scenarios;

// =========================================================================
// [Day 5 시나리오] EX-006: 빌딩 엘리베이터 탑승 지연 & 3자 설비 인터락(HOLD_OPEN) 방어
// =========================================================================
public class Ex006Runner
{
    public async Task<Ex006Result> RunAsync(RopServer server, bool enableDefense)
    {
        ChaosRuntime.Reset();
        server.ResetServerState();
        ChaosRuntime.DefenseEnabled = enableDefense;

        await using var ev01 = new ElevatorLegacy("EV-01");
        await using var amr01 = new AmrAgent("AMR-01");

        await ev01.ConnectAsync();
        await amr01.ConnectAsync();

        // [장애 주입] 로봇이 엘리베이터 내부(N3_CABIN) 문턱을 넘을 때 단차 감속으로 4.5초 지연 발생
        amr01.OnBeforeNodeArrivalAsync = async targetNode =>
        {
            if (targetNode != "N3_CABIN") return true;

            await ChaosRuntime.LogAsync("SlotD", "SlotD", "HARDWARE",
                "⚠️ [AMR-01 탑승 지연] 승강장 문턱(Sill) 단차 감속 진입 중... (소요 시간 4.5초 > 기본 도어 타이머 3.0초)",
                "WARN",
                "Obstacle/Sill Detected at Elevator Threshold.\nBoarding Duration: 4.5s (Exceeds standard 3.0s passenger door timer)");

            if (!enableDefense)
                server.Mqtt.PrepareElevatorWaiter();

            bool safeToEnter = await ev01.SimulateAutoCloseTimerTickAsync("AMR-01");

            if (!enableDefense)
                await server.Mqtt.WaitForElevatorStateAsync(); // 충돌 상태 보고 패킷 동기화

            return safeToEnter;
        };

        if (!enableDefense)
        {
            // [방어 OFF] 일반 열림(3초 자동 닫힘)만 호출하고, 대기점 분할 없이 내부까지 한 번에 진입 하달
            await server.Mqtt.SendElevatorCommandAsync("EV-01",
                new ElevatorCommandMessage("EV-01", "OPEN_AUTO_CLOSE", "1F"),
                logSummary: "PUBLISH elevator/cmd (1F 호출 및 일반 열림 OPEN_AUTO_CLOSE — 3초 후 자동 닫힘)");

            await server.Mqtt.SendOrderAsync("AMR-01",
                new Vda5050OrderMessage("ORD-9601", OrderUpdateId: 1, BaseNodes: ["N1_1F", "N2_WAIT", "N3_CABIN"]),
                logSummary: "PUBLISH order (updateId: 1, Base: [N1_1F→N2_WAIT→N3_CABIN] 대기 분할 없이 일괄 진입)");
        }
        else
        {
            // [방어 ON - Step 1] 승강장 대기 노드(N2_WAIT)까지만 1차 주행 허가
            await server.Mqtt.SendOrderAsync("AMR-01",
                new Vda5050OrderMessage("ORD-9601", OrderUpdateId: 1, BaseNodes: ["N1_1F", "N2_WAIT"]),
                logSummary: "PUBLISH order (updateId: 1, Base: [N1_1F→N2_WAIT] 승강장 대기점까지만 1차 주행 허가)");

            // [방어 ON - Step 2] 엘리베이터 상시 개방 잠금(HOLD_OPEN) 요청 및 잠금 응답 확인
            await server.Mqtt.SendElevatorCommandAsync("EV-01",
                new ElevatorCommandMessage("EV-01", "HOLD_OPEN", "1F"),
                logSummary: "PUBLISH elevator/cmd (1F 호출 및 로봇 탑승용 상시 개방 고정 HOLD_OPEN 요청)");

            // [방어 ON - Step 3] 도어 잠금 확인 후 케이지 내부(N3_CABIN)로 Base 연장 (updateId = 2)
            await server.Mqtt.SendOrderAsync("AMR-01",
                new Vda5050OrderMessage("ORD-9601", OrderUpdateId: 2, BaseNodes: ["N2_WAIT", "N3_CABIN"]),
                logSummary: "PUBLISH order (updateId: 2, Base: [N2_WAIT→N3_CABIN] 도어 고정 확인 후 내부 진입 연장)");

            // [방어 ON - Step 4] 로봇의 VDA 5050 state(lastNode == N3_CABIN) 안착 검증 후 HOLD 해제 및 5F 이동
            await server.Mqtt.VerifyCabinBoardedAndMoveAsync(
                robotId: "AMR-01",
                requiredCabinNode: "N3_CABIN",
                elevatorId: "EV-01",
                targetFloor: "5F");
        }

        return new Ex006Result(ev01.DoorCollisionIncident, ev01.AutoClosePreventedCount, ev01.ReachedTargetFloor);
    }
}