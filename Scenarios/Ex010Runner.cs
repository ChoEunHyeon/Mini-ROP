using MiniROP.Engine;

namespace MiniROP.Scenarios;

// =========================================================================
//  EX-010: 단일 차선 협로 양방향 정면 대치 & 회피 포켓(POCKET_1) 우선순위 양보
// =========================================================================
public class Ex010Runner
{
    public async Task<Ex010Result> RunAsync(RopServer server, bool enableDefense)
    {
        SceneRuntime.Reset();
        server.ResetServerState();
        SceneRuntime.DefenseEnabled = enableDefense;

        await using var amr01 = new AmrAgent("AMR-01")
        {
            AbortReasonLabel = "단일 차선 협로 맞은편 로봇 근접(LiDAR 정면 대치)",
            AbortErrorCode = "HEAD_ON_DEADLOCK_ABORT"
        };
        await using var amr02 = new AmrAgent("AMR-02")
        {
            AbortReasonLabel = "단일 차선 협로 맞은편 로봇 근접(LiDAR 정면 대치)",
            AbortErrorCode = "HEAD_ON_DEADLOCK_ABORT"
        };

        await amr01.ConnectAsync();
        await amr02.ConnectAsync();

        // [장애 주입] 방어 OFF 상태에서 두 로봇이 단일 차선 협로(CORR_W <-> CORR_E)에 동시 진입하면 중앙에서 정면 대치 발생
        bool amr01EnteredCorridor = false;

        amr01.OnBeforeNodeArrivalAsync = async targetNode =>
        {
            if (!enableDefense && targetNode == "CORR_E")
            {
                amr01EnteredCorridor = true;
                await SceneRuntime.LogAsync("SlotD", "SlotD", "LIDAR-SAFETY",
                    "⚠️ [AMR-01 전방 장애물 감지] 협로(CORR_W→CORR_E) 진입 중 맞은편 AMR-02 접근 감지로 중앙 감속 정지!",
                    "WARN",
                    "Zone: ZONE_CORR_5F (Single-Lane)\nRobot: AMR-01 (VIP_LOADED, Priority 100)\nObstacle: Oncoming AMR-02 in narrow corridor");
                return false;
            }
            return true;
        };

        amr02.OnBeforeNodeArrivalAsync = async targetNode =>
        {
            if (!enableDefense && targetNode == "CORR_W" && amr01EnteredCorridor)
            {
                await SceneRuntime.LogAsync("SlotD", "SlotD", "LIDAR-SAFETY",
                    "⚠️ [AMR-02 정면 대치 고립] 협로(CORR_E→CORR_W) 반대편 진입 중 AMR-01과 정면 조우 → 양방향 퇴로 막힘!",
                    "WARN",
                    "Zone: ZONE_CORR_5F (Single-Lane)\nRobot: AMR-02 (EMPTY_RETURN, Priority 20)\nStandoff: Nose-to-nose deadlock with AMR-01");
                return false;
            }
            return true;
        };

        // Step 1: 두 로봇이 각각 협로 서측 입구(CORR_W)와 동측 입구(CORR_E)까지 1차 접근
        await server.Mqtt.SendOrderAsync("AMR-01",
            new Vda5050OrderMessage("ORD-1001", OrderUpdateId: 1, BaseNodes: ["N2", "CORR_W"]),
            logSummary: "PUBLISH order (AMR-01 [VIP 화물 적재 / P:100] 협로 서측 입구 CORR_W 접근)");

        await server.Mqtt.SendOrderAsync("AMR-02",
            new Vda5050OrderMessage("ORD-1002", OrderUpdateId: 1, BaseNodes: ["N4", "CORR_E"]),
            logSummary: "PUBLISH order (AMR-02 [공차 복귀 / P:20] 협로 동측 입구 CORR_E 접근)");

        // Step 2: 단일 차선 협로(CORR_W <-> CORR_E) 동시 통과 요청 및 ROP 중재 실행
        var vipParticipant = new CorridorParticipant(
            RobotId: "AMR-01",
            OrderId: "ORD-1001",
            Priority: 100,
            LoadStatus: "VIP_LOADED",
            EntryNode: "CORR_W",
            TargetPath: ["CORR_W", "CORR_E", "N4"]);

        var emptyParticipant = new CorridorParticipant(
            RobotId: "AMR-02",
            OrderId: "ORD-1002",
            Priority: 20,
            LoadStatus: "EMPTY_RETURN",
            EntryNode: "CORR_E",
            TargetPath: ["CORR_E", "CORR_W", "N2"],
            PocketNode: "POCKET_1");

        bool deadlock = await server.Mqtt.ArbitrateSingleLaneCorridorAsync(
            vipParticipant,
            emptyParticipant,
            enableMutexArbitration: enableDefense);

        bool bothArrived = amr01.CurrentNode == "N4" && amr02.CurrentNode == "N2";

        return new Ex010Result(
            HeadOnDeadlockOccurred: deadlock,
            PocketYieldCount: server.Mqtt.PocketYieldCount,
            BothReachedDestination: bothArrived);
    }
}