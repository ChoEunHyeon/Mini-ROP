using MiniROP.Engine;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace MiniROP.Visualization;

// MainWindow의 시나리오 패킷(SceneRuntime)을 RopMapWindow 시각 애니메이션으로 실시간 중계하는 브릿지
public class SceneMapBridge
{
    private readonly Func<IRopMapController?> _mapProvider;
    private CancellationToken _ct;
    private int _scenarioIdx = -1;
    private bool _defenseEnabled;

    public SceneMapBridge(Func<IRopMapController?> mapProvider)
    {
        _mapProvider = mapProvider;
    }

    // 현재 재생 모드(슬로우 모션 / 수동 1스텝 / 실시간)에 맞춘 이동 애니메이션 시간 산출
    private static int StepMs(int slowMs = 750, int singleStepMs = 420) => SceneRuntime.Mode switch
    {
        ReplayMode.Instant => 35,
        ReplayMode.SingleStep => singleStepMs,
        _ => slowMs
    };

    public void PrepareScenario(int scenarioIdx, bool enableDefense)
    {
        _scenarioIdx = scenarioIdx;
        _defenseEnabled = enableDefense;

        var map = _mapProvider();
        if (map == null) return;

        string modeLabel = enableDefense ? "방어 ON" : "방어 OFF";

        switch (scenarioIdx)
        {
            case 0: // EX-001: 1F 화물 도크 중복 배차 vs 멱등키 방어
                _ct = map.ResetForExternalScenario(8.0, 1, $"[EX-001 · {modeLabel}] 1F 인바운드 도크 배차 응답 유실 및 재전송 대기 중...");
                map.SpawnRobot("AMR-01", "CHG_1F", "STANDBY", 1);
                break;

            case 1: // EX-002: 1F 버스트 호출 429 Rate Limit
                _ct = map.ResetForExternalScenario(8.0, 1, $"[EX-002 · {modeLabel}] 1F 도크 연속 4건 버스트 배차 유입 모니터링...");
                map.SetSpeedGate(true, "LOGISTICS_OPEN");
                break;

            case 2: // EX-003: 1F 적재 주행 중 취소 & 409 유령 화물 방어
                _ct = map.ResetForExternalScenario(8.0, 1, $"[EX-003 · {modeLabel}] 1F 화물 적재 주행 AMR 취소 충돌 검증...");
                map.SetSpeedGate(true, "LOGISTICS_OPEN");
                map.SpawnRobot("AMR-01", "DOCK_1F", "IDLE", 1);
                break;

            case 3: // EX-004: 5F 직선 복도(CORR_W → N2 → N5) QoS 1 지연 패킷 역주행 방어
                _ct = map.ResetForExternalScenario(5.0, 5, $"[EX-004 · {modeLabel}] 5F 복도 Wi-Fi 로밍 지연 패킷(updateId:1) 역주행 검증...");
                map.SpawnRobot("AMR-01", "CORR_W", "UPD:0", 5);
                break;

            case 4: // EX-005: 5F 교차로(N2) 돌연사 & MQTT LWT 우회(N6)
                _ct = map.ResetForExternalScenario(5.0, 5, $"[EX-005 · {modeLabel}] 5F 중앙 교차로(N2) 돌연사 및 후속 로봇 우회 검증...");
                map.SpawnRobot("AMR-01", "CORR_W", "READY", 5);
                map.SpawnRobot("AMR-02", "N4", "STANDBY", 5);
                break;

            case 5: // EX-006: 1F 구형 엘리베이터(1F 대기) 문턱 지연 & HOLD_OPEN
                _ct = map.ResetForExternalScenario(1.0, 1, $"[EX-006 · {modeLabel}] 1F 구형 승강기 문턱 진입 지연(4.5s) vs 자동 닫힘(3.0s)...");
                map.SpawnRobot("AMR-01", "LOBBY_HUB", "1F_READY", 1);
                break;

            case 6: // EX-007: 1F←8F 신형 EMS(REST 202 + Webhook) 층간 연동
                _ct = map.ResetForExternalScenario(8.0, 1, $"[EX-007 · {modeLabel}] 8F 대기 승강기 비동기 호출(202 Accepted) 및 Webhook 탑승 검증...");
                map.SpawnRobot("AMR-01", "LOBBY_HUB", "1F_READY", 1);
                break;

            case 7: // EX-008: 1F 스피드게이트 보행자 새치기 & Tailgating 감사
                _ct = map.ResetForExternalScenario(8.0, 1, $"[EX-008 · {modeLabel}] 1F 보안 스피드게이트 보행자 새치기 및 IR 카운트 감사...");
                map.SpawnRobot("AMR-01", "N1_LOBBY", "TO_SECURE", 1);
                break;

            case 8: // EX-009: 5F 사각지대 코너(N5) AI CCTV TTL 지연 & 서행
                _ct = map.ResetForExternalScenario(5.0, 5, $"[EX-009 · {modeLabel}] 5F 사각지대 코너(N5) AI CCTV 추론 지연(5.2s) 검증...");
                map.SpawnRobot("AMR-01", "CORR_W", "1.2m/s", 5);
                break;
            case 9: // EX-010: 5F 단일 차선 협로 정면 대치 & 우선순위 양보
                _ct = map.ResetForExternalScenario(5.0, 5, $"[EX-010 · {modeLabel}] 5F 단일 차선 협로 양방향 경합 및 POCKET_1 우선순위 양보 검증...");
                map.SpawnRobot("AMR-01", "N2", "VIP(P:100)", 5);
                map.SpawnRobot("AMR-02", "N4", "EMPTY(P:20)", 5);
                break;
        }
    }

    public Task OnTraceAsync(PacketTrace t)
    {
        var map = _mapProvider();
        if (map == null) return Task.CompletedTask;

        return _scenarioIdx switch
        {
            0 => HandleEx001Async(map, t),
            1 => HandleEx002Async(map, t),
            2 => HandleEx003Async(map, t),
            3 => HandleEx004Async(map, t),
            4 => HandleEx005Async(map, t),
            5 => HandleEx006Async(map, t),
            6 => HandleEx007Async(map, t),
            7 => HandleEx008Async(map, t),
            8 => HandleEx009Async(map, t),
            9 => HandleEx010Async(map, t),
            _ => Task.CompletedTask
        };
    }

    // ==================== EX-001: 응답 유실 & Idempotency-Key ====================
    private async Task HandleEx001Async(IRopMapController map, PacketTrace t)
    {
        if (t.Summary.StartsWith("AMR-01 배차 하달"))
        {
            map.SetBanner("[EX-001] AMR-01 배차 완료 및 도크 이동 시작");
            map.SetVdaRoute(["CHG_1F", "LOBBY_HUB", "N1_LOBBY", "DOCK_1F"]);
            map.SetRobotStatus("AMR-01", "ORD-5001");
            await map.MoveRobotAsync("AMR-01", "CHG_1F", "LOBBY_HUB", StepMs(450, 220), _ct);
            await map.MoveRobotAsync("AMR-01", "LOBBY_HUB", "DOCK_1F", StepMs(500, 240), _ct);
        }
        else if (t.Summary.Contains("네트워크 순단 유실"))
        {
            map.SetBanner("⚡ [201 응답 유실] AMR-01은 이미 DOCK_1F에 출동했으나 상위 WMS는 타임아웃으로 오인!");
        }
        else if (t.Summary.Contains("멱등키 캐시 히트"))
        {
            map.SetBanner("✅ [Idempotency-Key 히트] 캐시 응답 재전송 → 추가 로봇 출동 없이 AMR-01 단독 작업 유지!");
            map.SetRobotStatus("AMR-01", "SINGLE_OK");
        }
        else if (t.Summary.StartsWith("AMR-02 배차 하달"))
        {
            map.SetBanner("🚨 [중복 배차 사고] 동일 화물(PLT-772)에 AMR-02까지 중복 출동하여 도크 충돌·혼선 발생!");
            map.SpawnRobot("AMR-02", "LOBBY_HUB", "ORD-5002!", 1);
            await map.MoveRobotPartialAsync("AMR-02", "LOBBY_HUB", "DOCK_1F", 0.82, StepMs(650, 350), _ct);
            map.SetRobotStatus("AMR-01", "DUP_CLASH!", isFault: true);
            map.SetRobotStatus("AMR-02", "DUP_CLASH!", isFault: true);
        }
    }

    // ==================== EX-002: 429 Rate Limit 미들웨어 ====================
    private async Task HandleEx002Async(IRopMapController map, PacketTrace t)
    {
        if (t.Summary.StartsWith("AMR-01 배차 하달"))
        {
            map.SpawnRobot("AMR-01", "DOCK_1F", "REQ #1", 1);
            await map.MoveRobotAsync("AMR-01", "DOCK_1F", "N1_LOBBY", StepMs(420, 220), _ct);
        }
        else if (t.Summary.StartsWith("AMR-02 배차 하달"))
        {
            map.SpawnRobot("AMR-02", "DOCK_1F", "REQ #2", 1);
            await map.MoveRobotAsync("AMR-02", "DOCK_1F", "N2_GATE_WAIT", StepMs(420, 220), _ct);
        }
        else if (t.Summary.StartsWith("AMR-03 배차 하달"))
        {
            map.SpawnRobot("AMR-03", "DOCK_1F", "REQ #3", 1);
            await map.MoveRobotAsync("AMR-03", "DOCK_1F", "N3_SECURE", StepMs(420, 220), _ct);
        }
        else if (t.Summary.Contains("429 선제 차단"))
        {
            map.SetBanner("🛡️ [429 Rate Limit 작동] 윈도우 허용량(3건/2s) 초과 요청 #4 최전방 차단 (Retry-After: 2s)");
        }
        else if (t.Summary.StartsWith("AMR-04 배차 하달"))
        {
            if (!_defenseEnabled)
            {
                map.SetBanner("🚨 [방어 OFF 과부하] 브레이크 없이 4번째 버스트 배차 직격 → 도크 병목 발생!");
                map.SpawnRobot("AMR-04", "DOCK_1F", "OVERLOAD!", 1);
                map.SetRobotStatus("AMR-04", "BURST_4!", isFault: true);
            }
            else
            {
                map.SetBanner("✅ [Retry-After 복구 완료] 2초 백오프 대기 후 AMR-04 안전 배차 성공!");
                map.SpawnRobot("AMR-04", "DOCK_1F", "PACED_OK", 1);
                await map.MoveRobotAsync("AMR-04", "DOCK_1F", "LOBBY_HUB", StepMs(550, 300), _ct);
            }
        }
    }

    // ==================== EX-003: 적재 취소 409 상태 충돌 방어 ====================
    private async Task HandleEx003Async(IRopMapController map, PacketTrace t)
    {
        if (t.Summary.StartsWith("AMR-01 배차 하달"))
        {
            map.SetVdaRoute(["DOCK_1F", "N1_LOBBY", "N2_GATE_WAIT", "GATE_1", "N3_SECURE"]);
            map.SetRobotStatus("AMR-01", "DISPATCHED");
        }
        else if (t.Summary.Contains("적재 완료 및 주행 중"))
        {
            map.SetBanner("[EX-003] AMR-01 화물(PLT-990) 적재 완료 → 주행 복도 진입(LOADED_MOVING)");
            map.SetRobotStatus("AMR-01", "LOADED:990");
            await map.MoveRobotAsync("AMR-01", "DOCK_1F", "N1_LOBBY", StepMs(400, 200), _ct);
            await map.MoveRobotAsync("AMR-01", "N1_LOBBY", "N2_GATE_WAIT", StepMs(450, 220), _ct);
        }
        else if (t.Summary.Contains("유령 화물 고립"))
        {
            map.SetBanner("🚨 [유령 화물 사고] 적재 주행 중 강제 취소(DELETE)됨 → 복도 한복판 화물 적재 로봇 고립!");
            map.SetRobotStatus("AMR-01", "ORPHANED!", isFault: true);
            map.SetNodeIsolated("N2_GATE_WAIT", true);
            map.SetVdaRoute([]);
        }
        else if (t.Summary.Contains("409 상태 충돌 방어"))
        {
            map.SetBanner("🛡️ [409 Conflict 거절] LOADED_MOVING 상태 즉시 취소 차단 → 회송 절차 유도");
        }
        else if (t.Summary.Contains("하역 버퍼 회송"))
        {
            map.SetBanner("✅ [안전 회송 전환] 유령 화물 방어 성공 → 하역 도크 버퍼(DOCK_1F)로 안전 복귀 완료");
            map.SetVdaRoute(["N2_GATE_WAIT", "N1_LOBBY", "DOCK_1F"]);
            map.SetRobotStatus("AMR-01", "RETURNING");
            await map.MoveRobotAsync("AMR-01", "N2_GATE_WAIT", "N1_LOBBY", StepMs(400, 200), _ct);
            await map.MoveRobotAsync("AMR-01", "N1_LOBBY", "DOCK_1F", StepMs(400, 200), _ct);
            map.SetRobotStatus("AMR-01", "RETURN_OK");
        }
    }

    // ==================== EX-004: QoS 1 지연 패킷 & updateId 역주행 방어 ====================
    private async Task HandleEx004Async(IRopMapController map, PacketTrace t)
    {
        // 5F 직선 구간 매핑: N1 -> CORR_W, N2 -> N2, N3 -> N5
        if (t.Summary.Contains("updateId: 1") && t.Summary.Contains("1차 주행 허가"))
        {
            map.SetVdaRoute(["CORR_W", "N2"], ["N2", "N5"]);
            map.SetBanner("[EX-004] 1차 Base 허가 (updateId: 1) — CORR_W → N2 이동");
        }
        else if (t.Summary.Contains("[AMR-01 주행 갱신] updateId: 1"))
        {
            map.SetRobotStatus("AMR-01", "UPD:1");
            await map.MoveRobotAsync("AMR-01", "CORR_W", "N2", StepMs(650, 350), _ct);
        }
        else if (t.Summary.Contains("updateId: 2") && t.Summary.Contains("주행 구간 연장"))
        {
            map.SetVdaRoute(["N2", "N5"]);
            map.SetBanner("[EX-004] 2차 Base 연장 (updateId: 2) — N2 → N5 통과");
        }
        else if (t.Summary.Contains("[AMR-01 주행 갱신] updateId: 2"))
        {
            map.SetRobotStatus("AMR-01", "UPD:2");
            await map.MoveRobotAsync("AMR-01", "N2", "N5", StepMs(650, 350), _ct);
        }
        else if (t.Summary.Contains("뒤늦게 중복 유입"))
        {
            map.SetBanner("⚡ [QoS 1 DUP=1 지연 유입] 이미 N5에 도착한 로봇에 옛날 패킷(updateId: 1)이 뒤늦게 도착!");
        }
        else if (t.Summary.Contains("역주행 사고"))
        {
            map.SetBanner("🚨 [역주행 사고] 구버전(updateId: 1) 덮어쓰기로 N5에서 시작점(CORR_W)으로 급제동·역주행!");
            map.SetVdaRoute(["N5", "N2", "CORR_W"]);
            map.SetRobotStatus("AMR-01", "REVERSE!", isFault: true);
            await map.MoveRobotAsync("AMR-01", "N5", "N2", StepMs(400, 200), _ct);
            await map.MoveRobotAsync("AMR-01", "N2", "CORR_W", StepMs(400, 200), _ct);
        }
        else if (t.Summary.Contains("구버전 폐기"))
        {
            map.SetBanner("✅ [단조 증가 검증 방어] updateId(1) <= 현재(2) 즉시 폐기 → 역주행 없이 N5 위치 유지!");
            map.SetRobotStatus("AMR-01", "UPD:2 OK");
        }
    }

    // ==================== EX-005: 로봇 돌연사 & MQTT LWT 데드락 해제 ====================
    private async Task HandleEx005Async(IRopMapController map, PacketTrace t)
    {
        if (t.Summary.Contains("AMR-01 교차로 N2 진입 허가"))
        {
            map.SetVdaRoute(["CORR_W", "N2"]);
        }
        else if (t.Summary.Contains("[AMR-01 주행 갱신]"))
        {
            map.SetRobotStatus("AMR-01", "LOCK:N2");
            await map.MoveRobotAsync("AMR-01", "CORR_W", "N2", StepMs(650, 350), _ct);
        }
        else if (t.Summary.Contains("[AMR-01 돌연사]"))
        {
            map.SetBanner("⚡ [전원 단락 돌연사] 교차로 N2 한복판에서 AMR-01 배터리 전원 차단!");
            map.SetRobotStatus("AMR-01", "DEAD(OFF)", isFault: true);
        }
        else if (t.Summary.Contains("브로커 LWT 유언 수신"))
        {
            map.SetBanner("🚨 [MQTT LWT 감지] 브로커 CONNECTIONBROKEN 수신 즉시 교차로 N2 고장 격리(✖)!");
            map.SetNodeIsolated("N2", true);
        }
        else if (t.Summary.Contains("교차로 데드락 발생"))
        {
            map.SetBanner("🚨 [교차로 데드락] LWT 미적용으로 돌연사 미감지 → 후속 AMR-02가 N2 앞에서 무한 대기!");
            map.SetVdaRoute(["N4", "CORR_E", "CORR_W"], ["CORR_W", "N2", "N5"]);
            map.SetRobotStatus("AMR-02", "MOVING");
            await map.MoveRobotAsync("AMR-02", "N4", "CORR_E", StepMs(380, 180), _ct);
            await map.MoveRobotAsync("AMR-02", "CORR_E", "CORR_W", StepMs(380, 180), _ct);
            map.SetRobotStatus("AMR-02", "DEADLOCK!", isFault: true);
        }
        else if (t.Summary.Contains("AMR-02 우회 경로"))
        {
            map.SetBanner("✅ [동적 우회 배차] 격리된 N2를 피해 남측 우회 복도(N4 → CORR_W → N6 → N5) 할당!");
            map.SetVdaRoute(["N4", "CORR_E", "CORR_W", "N6", "N5"]);
        }
        else if (t.Summary.Contains("[AMR-02 주행 갱신]"))
        {
            map.SetRobotStatus("AMR-02", "BYPASS_N6");
            await map.MoveRobotAsync("AMR-02", "N4", "CORR_E", StepMs(260, 120), _ct);
            await map.MoveRobotAsync("AMR-02", "CORR_E", "CORR_W", StepMs(260, 120), _ct);
            await map.MoveRobotAsync("AMR-02", "CORR_W", "N6", StepMs(320, 150), _ct);
            await map.MoveRobotAsync("AMR-02", "N6", "N5", StepMs(320, 150), _ct);
            map.SetRobotStatus("AMR-02", "ARRIVED");
        }
    }

    // ==================== EX-006: 구형 승강기(MQTT) 문턱 지연 & HOLD_OPEN ====================
    private async Task HandleEx006Async(IRopMapController map, PacketTrace t)
    {
        if (t.Summary.Contains("OPEN_TIMER_3S"))
        {
            map.SetElevatorState(ElevatorVisualState.AutoCloseTimer3s, "3.0s 자동닫힘 타이머");
        }
        else if (t.Summary.Contains("HELD_OPEN_LOCKED"))
        {
            map.SetElevatorState(ElevatorVisualState.HoldOpen, "HOLD_OPEN 상시 잠금");
            map.SetBanner("[EX-006] 승강기 도어 HOLD_OPEN 잠금 완료 → 내부 진입 연장 준비");
        }
        else if (t.Summary.Contains("[AMR-01 주행 갱신] updateId: 1") && _defenseEnabled)
        {
            map.SetVdaRoute(["LOBBY_HUB", "N2_WAIT"], ["N2_WAIT", "N3_CABIN_1F"]);
            map.SetRobotStatus("AMR-01", "WAIT_1F");
            await map.MoveRobotAsync("AMR-01", "LOBBY_HUB", "N2_WAIT", StepMs(650, 350), _ct);
        }
        else if (t.Summary.Contains("[AMR-01 탑승 지연]"))
        {
            map.SetVdaRoute(["N2_WAIT", "N3_CABIN_1F"]);
            map.SetRobotStatus("AMR-01", "SILL_SLOW");
            if (!_defenseEnabled)
                await map.MoveRobotAsync("AMR-01", "LOBBY_HUB", "N2_WAIT", StepMs(350, 180), _ct);

            // 문턱(도어 라인 X=831) 바로 위 지점(60%)까지 저속 진입
            await map.MoveRobotPartialAsync("AMR-01", "N2_WAIT", "N3_CABIN_1F", 0.60, StepMs(550, 280), _ct);
        }
        else if (t.Summary.Contains("도어 충돌 사고"))
        {
            map.SetElevatorState(ElevatorVisualState.Closed, "도어 끼임 충돌!");
            map.SetRobotStatus("AMR-01", "DOOR_JAM!", isFault: true);
            map.SetBanner("🚨 [승강기 도어 끼임] 문턱 통과(4.5s) 도중 3.0s 타이머 만료로 도어가 닫히며 로봇과 충돌!");
        }
        else if (t.Summary.Contains("[AMR-01 주행 갱신] updateId: 2"))
        {
            await map.MoveRobotAsync("AMR-01", "N2_WAIT", "N3_CABIN_1F", StepMs(450, 240), _ct);
            map.SetRobotStatus("AMR-01", "IN_CABIN");
        }
        else if (t.Summary.Contains("ARRIVED_5F_OPEN"))
        {
            map.SetBanner("✅ [안착 검증 & 5F 승강 완료] lastNodeId == N3_CABIN 확인 후 HOLD 해제 → 5F 무사고 도착!");
            map.SetVdaRoute([]);
            map.SetElevatorState(ElevatorVisualState.Closed, "1F→5F 이동 중");
            map.SetRobotStatus("AMR-01", "RIDING→5F");
            await map.MoveElevatorFloorAsync(5, StepMs(950, 500), "AMR-01", _ct);
            map.SetElevatorState(ElevatorVisualState.HoldOpen, "5F 도착 개방");
            map.SetRobotStatus("AMR-01", "5F_DONE");
        }
    }

    // ==================== EX-007: 신형 승강기 EMS(REST 202 + Webhook) ====================
    private async Task HandleEx007Async(IRopMapController map, PacketTrace t)
    {
        if (t.Summary.Contains("[AMR-01 주행 갱신] updateId: 1") && _defenseEnabled)
        {
            map.SetVdaRoute(["LOBBY_HUB", "N2_WAIT"], ["N2_WAIT", "N3_CABIN_1F"]);
            map.SetRobotStatus("AMR-01", "WAIT_HOOK");
            await map.MoveRobotAsync("AMR-01", "LOBBY_HUB", "N2_WAIT", StepMs(650, 350), _ct);
        }
        else if (t.Summary.Contains("202 Accepted") && t.RawDetail.Contains("ACCEPTED_MOVING_8F_TO_1F"))
        {
            map.SetElevatorState(ElevatorVisualState.Accepted202Moving, "8F→1F 호출 이동 중");
            // 아직 1층에 도착하지 않고 내려오는 중인 상태를 좌측 샤프트에서 직관적으로 표현
            int interimFloor = _defenseEnabled ? 3 : 6;
            await map.MoveElevatorFloorAsync(interimFloor, StepMs(650, 320), null, _ct);
        }
        else if (t.Summary.Contains("닫힌 승강장 도어 충돌 위험"))
        {
            map.SetVdaRoute(["LOBBY_HUB", "N2_WAIT", "N3_CABIN_1F"]);
            await map.MoveRobotAsync("AMR-01", "LOBBY_HUB", "N2_WAIT", StepMs(320, 160), _ct);
            await map.MoveRobotPartialAsync("AMR-01", "N2_WAIT", "N3_CABIN_1F", 0.36, StepMs(400, 200), _ct);
            map.SetRobotStatus("AMR-01", "DOOR_SHUT!", isFault: true);
            map.SetBanner("🚨 [202 오판 조기 진입] 승강기는 아직 상층 이동 중인데 닫힌 1F 도어로 진입해 E-STOP 발생!");
        }
        else if (t.Protocol == "WEBHOOK" && t.Summary.Contains("ELEVATOR_ARRIVED"))
        {
            await map.MoveElevatorFloorAsync(1, StepMs(550, 280), null, _ct);
            map.SetElevatorState(ElevatorVisualState.HoldOpen, "1F Webhook + HOLD");
            map.SetBanner("[Webhook 수신] EV-01 1F 착상 및 HELD_OPEN 확인 → 탑승 허가 연장");
        }
        else if (t.Summary.Contains("[AMR-01 주행 갱신] updateId: 2"))
        {
            map.SetVdaRoute(["N2_WAIT", "N3_CABIN_1F"]);
            map.SetRobotStatus("AMR-01", "BOARDING");
            await map.MoveRobotAsync("AMR-01", "N2_WAIT", "N3_CABIN_1F", StepMs(650, 350), _ct);
        }
        else if (t.Summary.Contains("202 Accepted") && t.RawDetail.Contains("DEPARTED_TO_5F"))
        {
            map.SetVdaRoute([]);
            map.SetElevatorState(ElevatorVisualState.Accepted202Moving, "1F→5F 승강 중");
            map.SetRobotStatus("AMR-01", "RIDING→5F");
            await map.MoveElevatorFloorAsync(3, StepMs(450, 220), "AMR-01", _ct);
        }
        else if (t.Protocol == "WEBHOOK" && t.Summary.Contains("DESTINATION_REACHED"))
        {
            await map.MoveElevatorFloorAsync(5, StepMs(550, 280), "AMR-01", _ct);
            map.SetElevatorState(ElevatorVisualState.HoldOpen, "5F 도착 Webhook");
            map.SetVdaRoute(["N3_CABIN_5F", "N4"]);
            await map.MoveRobotAsync("AMR-01", "N3_CABIN_5F", "N4", StepMs(450, 220), _ct);
            map.SetRobotStatus("AMR-01", "5F_ARRIVED");
            map.SetBanner("✅ [EX-007 완료] REST 202 대기 + 양방향 Webhook 콜백으로 1F 탑승 및 5F 하차 완료!");
        }
    }

    // ==================== EX-008: 스피드게이트 새치기 & 무단 통과 감사 ====================
    private async Task HandleEx008Async(IRopMapController map, PacketTrace t)
    {
        if (t.Summary.Contains("OPEN_SINGLE_PULSE"))
        {
            map.SetSpeedGate(true, "OPEN_ONCE (1회권)");
        }
        else if (t.Summary.Contains("[AMR-01 주행 갱신] updateId: 1") && _defenseEnabled)
        {
            map.SetVdaRoute(["N1_LOBBY", "N2_GATE_WAIT"], ["N2_GATE_WAIT", "GATE_1", "N3_SECURE"]);
            map.SetRobotStatus("AMR-01", "GATE_WAIT");
            await map.MoveRobotAsync("AMR-01", "N1_LOBBY", "N2_GATE_WAIT", StepMs(650, 350), _ct);
        }
        else if (t.Summary.Contains("HELD_FOR_ROBOT_SESSION"))
        {
            map.SetSpeedGate(true, "ROBOT_PASS_HOLD");
            map.SetBanner("[EX-008] 스피드게이트 ROBOT_PASS_HOLD 활성화 (IR 감지 급폐쇄 억제 & 카운트 감사)");
        }
        else if (t.Protocol == "HUMAN-EVENT")
        {
            if (!_defenseEnabled)
            {
                map.SetVdaRoute(["N1_LOBBY", "N2_GATE_WAIT", "GATE_1", "N3_SECURE"]);
                await map.MoveRobotAsync("AMR-01", "N1_LOBBY", "N2_GATE_WAIT", StepMs(300, 150), _ct);
            }

            // 주황색 새치기 보행자가 로봇 앞을 가로질러 게이트 광센서를 먼저 통과!
            map.SpawnRobot("PED-새치기", "N2_GATE_WAIT", "CUT-IN!", 1);
            await map.MoveRobotAsync("PED-새치기", "N2_GATE_WAIT", "GATE_1", StepMs(260, 140), _ct);
            await map.MoveRobotAsync("PED-새치기", "GATE_1", "N3_SECURE", StepMs(260, 140), _ct);
            await map.MoveRobotPartialAsync("PED-새치기", "N3_SECURE", "LOBBY_HUB", 0.55, StepMs(220, 110), _ct);
        }
        else if (t.Summary.Contains("유리 플랩 충돌 사고"))
        {
            map.SetSpeedGate(false, "SLAMMED! (1회권 소진)");
            await map.MoveRobotPartialAsync("AMR-01", "N2_GATE_WAIT", "GATE_1", 0.80, StepMs(380, 200), _ct);
            map.SetRobotStatus("AMR-01", "FLAP_HIT!", isFault: true);
            map.SetBanner("🚨 [유리 플랩 충돌] 새치기 보행자가 IR 1회권을 소진해 닫힌 플랩에 후속 로봇 정면충돌!");
        }
        else if (t.Summary.Contains("급폐쇄 차단 & 카운트 기록"))
        {
            map.SetSpeedGate(true, "HOLD 유지 (IR=2 감지)");
        }
        else if (t.Summary.Contains("[AMR-01 주행 갱신] updateId: 2"))
        {
            map.SetVdaRoute(["N2_GATE_WAIT", "GATE_1", "N3_SECURE"]);
            map.SetRobotStatus("AMR-01", "PASS_SAFE");
            await map.MoveRobotAsync("AMR-01", "N2_GATE_WAIT", "GATE_1", StepMs(350, 180), _ct);
            await map.MoveRobotAsync("AMR-01", "GATE_1", "N3_SECURE", StepMs(350, 180), _ct);
        }
        else if (t.Protocol == "SECURITY-AUDIT")
        {
            map.SetSpeedGate(false, "CLOSED · 🚨IR=2 경보!");
            map.SetRobotStatus("PED-새치기", "TAILGATER!", isFault: true);
            map.SetBanner("✅ [충돌 방어 & 보안 경보] 로봇 무사고 통과 후 게이트 폐쇄 + 초과 인원(IR=2) 보안실 경보 발령!");
        }
    }

    // ==================== EX-009: 사각지대 AI CCTV TTL 지연 & 서행 Fail-Safe ====================
    private async Task HandleEx009Async(IRopMapController map, PacketTrace t)
    {
        // 5F 코너 매핑: N1_HALL -> CORR_W, N2_CORNER_WAIT -> N2, N3_BLIND_CORNER -> N5(CCTV 감지 원 중심)
        if (t.Summary.Contains("[AMR-01 주행 갱신] updateId: 1"))
        {
            map.SetVdaRoute(["CORR_W", "N2"], ["N2", "N5"]);
            map.SetRobotStatus("AMR-01", "CORNER_WAIT");
            await map.MoveRobotAsync("AMR-01", "CORR_W", "N2", StepMs(650, 350), _ct);
        }
        else if (t.Protocol == "AI-VISION")
        {
            map.SetCctvZone(CctvVisualState.StaleTtlSlow, "CCTV: 5.2s 지연 'CLEAR'");
            map.SpawnRobot("PED-보행자", "ST_502", "WALKING", 5);
            await map.MoveRobotAsync("PED-보행자", "ST_502", "N5", StepMs(500, 260), _ct);
            map.SetBanner("⚠️ [Stale Frame 유입] CCTV는 5.2초 전 'ZONE_CLEAR'를 보냈으나 실제 코너(N5)에는 보행자 진입!");
        }
        else if (t.Protocol == "TTL-GUARD")
        {
            map.SetCctvZone(CctvVisualState.StaleTtlSlow, "TTL 만료 폐기 → 0.3m/s 서행");
            map.SetRobotStatus("AMR-01", "CREEP 0.3");
            map.SetBanner("🛡️ [TTL 초과 폐기] 5200ms > 1000ms 감지 → 과거 비전 불신 및 0.3m/s 서행(Creep) 전환!");
        }
        else if (t.Summary.Contains("사각지대 급접근 사고"))
        {
            map.SetVdaRoute(["N2", "N5"]);
            map.SetCctvZone(CctvVisualState.ObjectDetectedStop, "🚨 고속 진입 급접근 사고!");
            await map.MoveRobotPartialAsync("AMR-01", "N2", "N5", 0.55, StepMs(260, 150), _ct);
            map.SetRobotStatus("AMR-01", "E-STOP 1.2!", isFault: true);
            map.SetBanner("🚨 [사각지대 급접근] 과거 'CLEAR'만 믿고 1.2m/s 고속 진입 중 코너 보행자와 조우해 급제동 사고!");
        }
        else if (t.Protocol == "LIDAR-SAFE")
        {
            map.SetVdaRoute(["N2", "N5"]);
            // 로봇이 0.3m/s로 서행 진입하는 사이 코너 보행자가 안전하게 빠져나가고 교행 완료
            var pedClearTask = map.MoveRobotAsync("PED-보행자", "N5", "ST_501", StepMs(750, 380), _ct);
            var creepMoveTask = map.MoveRobotAsync("AMR-01", "N2", "N5", StepMs(950, 480), _ct);
            await Task.WhenAll(pedClearTask, creepMoveTask);

            map.SetRobotStatus("AMR-01", "SAFE_0.3m/s");
            map.SetBanner("✅ [Fail-Safe 서행 통과] 0.3m/s 저속 진입 중 온보드 LiDAR 근거리 인지로 보행자 충격 없이 안전 통과!");
        }

    }

    // ==================== EX-010: 단일 차선 협로 정면 대치 & POCKET_1 우선순위 양보 ====================
    private async Task HandleEx010Async(IRopMapController map, PacketTrace t)
    {
        if (t.Summary.Contains("[AMR-01 주행 갱신] updateId: 1"))
        {
            map.SetVdaRoute(["N2", "CORR_W"], ["CORR_W", "CORR_E", "N4"]);
            map.SetRobotStatus("AMR-01", "WAIT:CORR_W");
            await map.MoveRobotAsync("AMR-01", "N2", "CORR_W", StepMs(520, 260), _ct);
        }
        else if (t.Summary.Contains("[AMR-02 주행 갱신] updateId: 1"))
        {
            map.SetVdaRoute(["N4", "CORR_E"], ["CORR_E", "CORR_W", "N2"]);
            map.SetRobotStatus("AMR-02", "WAIT:CORR_E");
            await map.MoveRobotAsync("AMR-02", "N4", "CORR_E", StepMs(520, 260), _ct);
        }
        else if (t.Summary.Contains("[양방향 협로 동시 승인]"))
        {
            map.SetVdaRoute(["CORR_W", "CORR_E"]);
            map.SetBanner("⚠️ [구간 Mutex 미적용] 양측 입구 로봇(AMR-01, AMR-02)에 단일 차선 협로 동시 진입 허가!");
        }
        else if (t.Summary.Contains("[AMR-01 비상 정지]"))
        {
            // 협로 서측에서 28% 지점까지 진입 후 맞은편 로봇 감지로 정지
            await map.MoveRobotPartialAsync("AMR-01", "CORR_W", "CORR_E", 0.28, StepMs(420, 220), _ct);
            map.SetRobotStatus("AMR-01", "STANDOFF!", isFault: true);
        }
        else if (t.Summary.Contains("[AMR-02 비상 정지]"))
        {
            // 협로 동측에서 28% 지점까지 진입 -> AMR-01 바로 코앞에서 범퍼 맞대고 대치!
            await map.MoveRobotPartialAsync("AMR-02", "CORR_E", "CORR_W", 0.28, StepMs(420, 220), _ct);
            map.SetRobotStatus("AMR-02", "STANDOFF!", isFault: true);
        }
        else if (t.Summary.Contains("[협로 정면 교착 발생]"))
        {
            map.SetBanner("🚨 [정면 대치 데드락] 협로 중앙에서 AMR-01 ↔ AMR-02 마주 보고 고립! (후진 불가 · 무한 대기)");
        }
        else if (t.Summary.Contains("[협로 우선순위 중재]"))
        {
            map.SetVdaRoute(["CORR_E", "POCKET_1"], ["CORR_W", "CORR_E", "N4"]);
            map.SetRobotStatus("AMR-01", "HOLD(P:100)");
            map.SetRobotStatus("AMR-02", "YIELD→PKT");
            map.SetBanner("🛡️ [우선순위 중재] VIP 화물 AMR-01(P:100) 통과를 위해 공차 AMR-02(P:20)를 POCKET_1으로 먼저 대피!");
        }
        else if (_defenseEnabled && t.Summary.Contains("[AMR-02 주행 갱신] updateId: 2"))
        {
            await map.MoveRobotAsync("AMR-02", "CORR_E", "POCKET_1", StepMs(520, 260), _ct);
            map.SetRobotStatus("AMR-02", "IN_POCKET");
        }
        else if (t.Summary.Contains("[회피 안착 검증 & Mutex 잠금]"))
        {
            map.SetCorridorMutex("AMR-01");
            map.SetVdaRoute(["CORR_W", "CORR_E", "N4"]);
            map.SetBanner("🔒 [협로 Mutex 잠금] AMR-02 포켓 안착 검증 완료 → ZONE_CORR_5F 독점권 AMR-01 부여!");
        }
        else if (_defenseEnabled && t.Summary.Contains("[AMR-01 주행 갱신] updateId: 2"))
        {
            map.SetRobotStatus("AMR-01", "VIP_PASS");
            await map.MoveRobotAsync("AMR-01", "CORR_W", "CORR_E", StepMs(480, 240), _ct);
            await map.MoveRobotAsync("AMR-01", "CORR_E", "N4", StepMs(450, 220), _ct);
            map.SetRobotStatus("AMR-01", "ARRIVED_N4");
        }
        else if (t.Summary.Contains("[협로 진출 확인 & Mutex 해제]"))
        {
            map.SetCorridorMutex(null);
            map.SetVdaRoute(["POCKET_1", "CORR_E", "CORR_W", "N2"]);
            map.SetBanner("🔓 [Mutex 해제 & 복귀 허가] AMR-01 협로 진출 완료 → 포켓 대기 중이던 AMR-02 본선 주행 재개!");
        }
        else if (t.Summary.Contains("[AMR-02 주행 갱신] updateId: 3"))
        {
            map.SetRobotStatus("AMR-02", "RESUMING");
            await map.MoveRobotAsync("AMR-02", "POCKET_1", "CORR_E", StepMs(320, 160), _ct);
            await map.MoveRobotAsync("AMR-02", "CORR_E", "CORR_W", StepMs(380, 180), _ct);
            await map.MoveRobotAsync("AMR-02", "CORR_W", "N2", StepMs(350, 170), _ct);
            map.SetRobotStatus("AMR-02", "ARRIVED_N2");
            map.SetBanner("✅ [EX-010 완료] 단일 차선 구간 Mutex + POCKET_1 우선순위 양보로 양방향 로봇 무충돌 교행 완료!");
        }
    }
}