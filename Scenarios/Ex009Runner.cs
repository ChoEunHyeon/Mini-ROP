using MiniROP.Engine;

namespace MiniROP.Scenarios;

// =========================================================================
// [Day 6 시나리오] EX-009: 사각지대 지능형 CCTV 추론 지연(Stale Frame TTL 검증) & 서행 Fail-Safe 주행
// =========================================================================
public class Ex009Runner
{
    public async Task<Ex009Result> RunAsync(RopServer server, bool enableDefense)
    {
        SceneRuntime.Reset();
        server.ResetServerState();
        SceneRuntime.DefenseEnabled = enableDefense;

        bool blindCornerIncident = false;

        await using var cctv01 = new CctvAgent("CCTV-01");
        await using var amr01 = new AmrAgent("AMR-01");

        await cctv01.ConnectAsync();
        await amr01.ConnectAsync();

        // 로봇이 ㄱ자 사각지대 코너(N3_BLIND_CORNER)로 진입할 때 진입 속도에 따른 물리적 제동 가능 여부 판정
        amr01.OnBeforeNodeArrivalAsync = async targetNode =>
        {
            if (targetNode != "N3_BLIND_CORNER") return true;

            // 1. [방어 OFF] 1.2m/s 고속으로 코너를 돌다가 사각지대 보행자와 마주쳐 제동 거리 부족 및 적재물 전도 위험 발생!
            if (amr01.CurrentMaxSpeedMps > 0.5)
            {
                blindCornerIncident = true;
                await SceneRuntime.LogAsync("SlotD", "SlotD", "HARDWARE",
                    $"⚡ [사각지대 급접근 사고] {amr01.CurrentMaxSpeedMps:0.0}m/s 고속 코너 진입 중 보행자 뒤늦게 조우 → 제동 거리 초과 및 적재물 쏟아짐 위험!",
                    "DROPPED",
                    $"EntrySpeed: {amr01.CurrentMaxSpeedMps:0.0} m/s (Full Speed)\nStoppingDistance: ~1.4m > SightLine: 0.6m\nIncident: Blind-corner collision / cargo spill hazard!");
                return false;
            }

            // 2. [방어 ON] 0.3m/s 서행(Creep Mode)으로 진입해 온보드 LiDAR 근거리 감지 즉시 부드럽게 감속·교행 성공
            await SceneRuntime.LogAsync("SlotD", "SlotD", "LIDAR-SAFE",
                $"[Fail-Safe 서행 회피 완료] {amr01.CurrentMaxSpeedMps:0.0}m/s 서행 진입 중 온보드 LiDAR로 코너 보행자 즉시 인지 → 충격 없는 안전 감속 통과!",
                "RECOVERED",
                $"EntrySpeed: {amr01.CurrentMaxSpeedMps:0.0} m/s (Creep Mode)\nStoppingDistance: < 0.2m (Within LiDAR reaction margin)\nResult: Safe yield & traversal without infrastructure vision.");
            return true;
        };

        // Step 1: 사각지대 코너 직전 경계선(N2_CORNER_WAIT)까지 1차 접근
        await server.Mqtt.SendOrderAsync("AMR-01",
            new Vda5050OrderMessage("ORD-9901", OrderUpdateId: 1, BaseNodes: ["N1_HALL", "N2_CORNER_WAIT"]),
            logSummary: "PUBLISH order (updateId: 1, Base: [N1_HALL→N2_CORNER_WAIT] 사각지대 코너 진입 전 대기점 접근)");

        // Step 2: [장애 주입] 천장 AI CCTV(Slot C)에서 GPU 추론 지연으로 5.2초 전 촬영된 'ZONE_CLEAR' 패킷이 뒤늦게 유입!
        server.Mqtt.PrepareCctvWaiter();
        await cctv01.PublishDelayedVisionFrameAsync(
            zoneId: "N3_BLIND_CORNER",
            staleStatus: "ZONE_CLEAR",
            frameAgeMs: 5200,
            ttlLimitMs: 1000);
        await server.Mqtt.WaitForCctvVisionAsync();

        // Step 3: ROP의 프레임 신선도(TTL <= 1000ms) 검증 여부에 따라 고속(1.2m/s) vs 서행(0.3m/s) 분기 배차
        await server.Mqtt.DispatchBlindCornerWithVisionGuardAsync(
            robotId: "AMR-01",
            orderId: "ORD-9901",
            updateId: 2,
            cornerPath: ["N2_CORNER_WAIT", "N3_BLIND_CORNER"],
            enableTtlGuard: enableDefense);

        return new Ex009Result(
            blindCornerIncident,
            server.Mqtt.StaleFrameRejectedCount,
            server.Mqtt.FailSafeCreepApplied);
    }
}