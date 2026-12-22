using MiniROP.Engine;
using MiniROP.Scenarios;
using MiniROP.Visualization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MiniROP;

public partial class MainWindow : Window
{
    private readonly RopServer _rop = new(); 
    private readonly MqttBroker _broker = new();
    private readonly EmsServer _ems = new(); //  신축 승강기 EMS 서버(:5002)

    private Visualization.RopMapWindow? _mapWindow;
    private Visualization.RnrAuditWindow? _rnrWindow;
    private readonly SceneMapBridge _mapBridge;

    private readonly Ex001Runner _ex001Runner = new();
    private readonly Ex002Runner _ex002Runner = new();
    private readonly Ex003Runner _ex003Runner = new();
    private readonly Ex004Runner _ex004Runner = new();
    private readonly Ex005Runner _ex005Runner = new();
    private readonly Ex006Runner _ex006Runner = new();
    private readonly Ex007Runner _ex007Runner = new();
    private readonly Ex008Runner _ex008Runner = new();
    private readonly Ex009Runner _ex009Runner = new();
    private readonly Ex010Runner _ex010Runner = new();

    public MainWindow()
    {
        InitializeComponent();
        TraceListBox.ItemsSource = SceneRuntime.Traces;
        _mapBridge = new Visualization.SceneMapBridge(() => _mapWindow);
        SceneRuntime.TraceHookAsync = _mapBridge.OnTraceAsync;

        UpdateScenarioLabels();

        SceneRuntime.TraceAdded += item =>
        {
            TraceListBox.SelectedItem = item;
            TraceListBox.ScrollIntoView(item);
        };

        SceneRuntime.StepWaitingChanged += isWaiting =>
        {
            BtnNextStep.IsEnabled = isWaiting;
        };

        Loaded += async (_, _) =>
        {
            await _broker.StartAsync();
            await _ems.StartAsync();
            await _rop.StartAsync();
            ServerStatusText.Text = $"● ROP(HTTP:5000) · EMS(:5002) · MQTT(:{MqttBroker.BrokerPort}) 구동 중";
            ServerStatusText.Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129));
            BtnOff.IsEnabled = true;
            BtnOn.IsEnabled = true;
        };

        Closed += async (_, _) =>
        {
            await _rop.StopAsync();
            await _ems.StopAsync();
            await _broker.StopAsync();
        };
    }
    private void BtnOpenMap_Click(object sender, RoutedEventArgs e)
    {
        if (_mapWindow == null)
        {
            _mapWindow = new Visualization.RopMapWindow { Owner = this };
            _mapWindow.Closed += (_, _) => _mapWindow = null;
            _mapWindow.Show();
        }
        else
        {
            _mapWindow.Activate();
        }
    }

    private void BtnOpenRnrLog_Click(object sender, RoutedEventArgs e)
    {
        if (_rnrWindow == null)
        {
            _rnrWindow = new Visualization.RnrAuditWindow { Owner = this };
            _rnrWindow.Closed += (_, _) => _rnrWindow = null;
            _rnrWindow.Show();
        }
        else
        {
            _rnrWindow.Activate();
        }
    }

    private void ScenarioCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BtnOff == null || BtnOn == null || ResultText == null) return;
        UpdateScenarioLabels();
    }

    private void UpdateScenarioLabels()
    {
        KpiBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85));
        ResultText.Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240));

        switch (ScenarioCombo.SelectedIndex)
        {
            case 0:
                BtnOff.Content = "1. 방어 OFF (중복 배차)";
                BtnOn.Content = "2. 방어 ON (멱등키 방어)";
                ResultText.Text = "[EX-001] 201 응답 유실(Timeout)로 클라이언트가 재전송할 때의 중복 배차 A/B 비교를 실행";
                break;
            case 1:
                BtnOff.Content = "1. 방어 OFF (폭주 무방비)";
                BtnOn.Content = "2. 방어 ON (429 미들웨어)";
                ResultText.Text = "[EX-002] 순간 4건 연속 폭주 호출 시 최전방 429 선제 차단 및 Retry-After 백오프 복구를 검증";
                break;
            case 2:
                BtnOff.Content = "1. 방어 OFF (유령 화물 사고)";
                BtnOn.Content = "2. 방어 ON (409 상태 방어)";
                ResultText.Text = "[EX-003] 화물 적재 주행 중(LOADED_MOVING)인 로봇에 강제 취소(DELETE)가 들어올 때의 상태 머신 방어 검증";
                break;
            case 3:
                BtnOff.Content = "1. 방어 OFF (역주행 사고)";
                BtnOn.Content = "2. 방어 ON (updateId 검증)";
                ResultText.Text = "[EX-004] Wi-Fi 로밍 중 MQTT QoS 1 옛날 패킷(updateId:1)이 뒤늦게 재수신될 때의 VDA 5050 주행 방어 검증";
                break;
            case 4:
                BtnOff.Content = "1. 방어 OFF (교차로 데드락)";
                BtnOn.Content = "2. 방어 ON (LWT & 우회 배차)";
                ResultText.Text = "[EX-005] 교차로(N2) 점유 로봇이 전원 차단으로 돌연사했을 때 MQTT LWT 감지 및 후속 로봇 우회 배차 검증";
                break;
            case 5:
                BtnOff.Content = "1. 방어 OFF (도어 끼임 사고)";
                BtnOn.Content = "2. 방어 ON (HOLD 인터락)";
                ResultText.Text = "[EX-006] 로봇이 엘리베이터 문턱에서 진입 지연될 때 상시 개방(HOLD_OPEN) 인터락 및 VDA 5050 단계별 탑승 제어 검증";
                break;
            case 6:
                BtnOff.Content = "1. 방어 OFF (202 조기 진입 사고)";
                BtnOn.Content = "2. 방어 ON (Webhook 이벤트 탑승)";
                ResultText.Text = "[EX-007] 승강기 EMS 서버(:5002)의 REST 202 Accepted 비동기 응답과 도착 Webhook 콜백(:5000) 기반 탑승 제어 검증";
                break;
            case 7:
                BtnOff.Content = "1. 방어 OFF (새치기 플랩 충돌)";
                BtnOn.Content = "2. 방어 ON (세션 홀드 & 보안 감사)";
                ResultText.Text = "[EX-008] 보행자 새치기로 스피드게이트 IR 1회권이 소진될 때의 플랩 충돌 방어 및 무단 동반 통과(Tailgating) 보안 경보를 검증하세요.";
                break;
            case 8:
                BtnOff.Content = "1. 방어 OFF (지연 영상 오판 충돌)";
                BtnOn.Content = "2. 방어 ON (TTL 폐기 & 서행 전환)";
                ResultText.Text = "[EX-009] 사각지대 AI CCTV의 추론 지연(5.2초 전 과거 프레임) 수신 시 TTL 신선도 검증 및 0.3m/s 서행(Fail-Safe) 제어를 검증하세요.";
                break;

            case 9:
                BtnOff.Content = "1. 방어 OFF (협로 정면 대치)";
                BtnOn.Content = "2. 방어 ON (포켓 양보 & Mutex)";
                ResultText.Text = "[EX-010] 단일 차선 협로 양 끝에서 적재 로봇(P:100)과 공차 로봇(P:20)이 마주칠 때 회피 포켓(POCKET_1) 양보 및 구간 Mutex 제어를 검증하세요.";
                break;
        }
    }


    private void ModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SceneRuntime.Mode = ModeCombo.SelectedIndex switch
        {
            0 => ReplayMode.SlowMotion,
            1 => ReplayMode.SingleStep,
            _ => ReplayMode.Instant
        };

        if (SceneRuntime.Mode != ReplayMode.SingleStep)
            SceneRuntime.ReleaseAllPendingSteps();
    }

    private void BtnNextStep_Click(object sender, RoutedEventArgs e)
    {
        SceneRuntime.NextStep();
    }

    private async void BtnDefenseOff_Click(object sender, RoutedEventArgs e)
        => await RunSimulationAsync(enableDefense: false);

    private async void BtnDefenseOn_Click(object sender, RoutedEventArgs e)
        => await RunSimulationAsync(enableDefense: true);



    private async Task RunSimulationAsync(bool enableDefense)
    {
        ScenarioCombo.IsEnabled = false;
        BtnOff.IsEnabled = false;
        BtnOn.IsEnabled = false;
        KpiBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85));
        ResultText.Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        ResultText.Text = "시퀀스 진행 중...";

        try
        {
            int scenarioIdx = ScenarioCombo.SelectedIndex;
            _mapBridge.PrepareScenario(scenarioIdx, enableDefense);

            if (scenarioIdx == 0)
            {
                await _ex001Runner.RunAsync(_rop, enableDefense);
                int count = SceneRuntime.DispatchedRobotCount;
                SetKpiResult(
                    isSuccess: count == 1,
                    failMsg: $"[방어 OFF 결과] 동일 오더에 출동한 로봇: {count}대 (AMR-01, AMR-02 중복 배차 사고 발생!)",
                    passMsg: $"[방어 ON 결과] 동일 오더에 출동한 로봇: {count}대 (Idempotency-Key 캐시 히트 → 중복 배차 0건 완벽 방어!)");
            }
            else if (scenarioIdx == 1)
            {
                await _ex002Runner.RunAsync(_rop, enableDefense);
                int blocked = SceneRuntime.Blocked429Count;
                SetKpiResult(
                    isSuccess: blocked > 0,
                    failMsg: "[방어 OFF 결과] 폭주 패킷 4건 전부 코어 엔드포인트 직격! (미들웨어 차단 0건 → 서버 과부하 위험)",
                    passMsg: $"[방어 ON 결과] 폭주 패킷 {blocked}건 미들웨어 선제 차단(429) 성공! → 클라이언트 Retry-After(2초) 대기 후 안전 복구 완료");
            }
            else if (scenarioIdx == 2)
            {
                await _ex003Runner.RunAsync(_rop, enableDefense);
                SetKpiResult(
                    isSuccess: !SceneRuntime.OrphanedCargoIncident,
                    failMsg: "[방어 OFF 결과] 적재 주행(LOADED_MOVING) 로봇 강제 취소됨! → 주행로 한가운데 유령 화물(PLT-990) 고립 사고 발생!",
                    passMsg: "[방어 ON 결과] 적재 주행 로봇 강제 취소 차단(409 Conflict) 성공! → 유령 화물 방지 및 하역 회송 절차로 안전 전환");
            }
            else if (scenarioIdx == 3)
            {
                var res = await _ex004Runner.RunAsync(_rop, enableDefense);
                SetKpiResult(
                    isSuccess: !res.ReverseDriveIncident && res.RejectedStaleCount > 0,
                    failMsg: "[방어 OFF 결과] 이미 N3에 도착한 로봇이 지연 수신된 옛날 패킷(updateId:1)으로 경로를 덮어써 N1 급제동·역주행 사고 발생!",
                    passMsg: $"[방어 ON 결과] 지연·중복 MQTT 패킷 {res.RejectedStaleCount}건 폐기(updateId 단조 증가 검증) → N3 주행 유지 및 상태 보고 완료!");
            }
            else if (scenarioIdx == 4)
            {
                var res = await _ex005Runner.RunAsync(_rop, enableDefense);
                SetKpiResult(
                    isSuccess: !res.DeadlockOccurred && res.LwtDetectedCount > 0 && res.ReroutedViaBypass,
                    failMsg: "[방어 OFF 결과] AMR-01 돌연사 미감지! → 교차로(N2) Lock이 풀리지 않아 후속 AMR-02 무한 대기(Deadlock) 발생!",
                    passMsg: "[방어 ON 결과] 브로커 LWT(CONNECTIONBROKEN) 즉시 수신 → N2 고장 격리 및 후속 AMR-02 우회 경로(N4→N6→N5) 무중단 주행 완료!");
            }
            else if (scenarioIdx == 5)
            {
                var res = await _ex006Runner.RunAsync(_rop, enableDefense);
                SetKpiResult(
                    isSuccess: !res.DoorCollisionIncident && res.AutoClosePreventedCount > 0 && res.ReachedTargetFloor,
                    failMsg: "[방어 OFF 결과] 상시 개방(HOLD_OPEN) 인터락 및 대기점 분할 미적용 → 문턱 진입 지연(4.5초) 중 승강기 자동 닫힘(3초) 발동으로 도어 충돌·끼임 사고 발생!",
                    passMsg: $"[방어 ON 결과] VDA 5050 대기점 분할(N2_WAIT) + 승강기 HOLD_OPEN 잠금(자동 닫힘 {res.AutoClosePreventedCount}회 차단) + 안착(N3_CABIN) 검증 후 5F 무사고 이송 완료!");
            }
            else if (scenarioIdx == 6)
            {
                var res = await _ex007Runner.RunAsync(_rop, _ems, enableDefense);
                SetKpiResult(
                    isSuccess: !res.ClosedDoorCollision && res.WebhookReceivedCount >= 2 && res.ReachedTargetFloor,
                    failMsg: "[방어 OFF 결과] HTTP 202 Accepted를 도착 완료로 오판해 조기 진입 → 승강기가 8F에서 내려오는 중 닫힌 1F 도어 앞 급정지 사고 발생!",
                    passMsg: $"[방어 ON 결과] REST 202 비동기 대기(N2_WAIT 홀딩) + EMS Webhook 콜백 {res.WebhookReceivedCount}건 수신 연동 → MQTT VDA 5050 탑승 및 5F 이송 완료!");
            }
            else if (scenarioIdx == 7)
            {
                var res = await _ex008Runner.RunAsync(_rop, enableDefense);
                SetKpiResult(
                    isSuccess: !res.FlapCollisionIncident && res.AutoSlamPreventedCount > 0 && res.TailgatingAlertRaised,
                    failMsg: "[방어 OFF 결과] 일반 1회 열림(OPEN_ONCE) 중 선행 보행자 새치기로 IR 1회권 조기 소진 → 유리 플랩 즉시 닫힘 발동으로 후속 로봇 정면충돌 사고 발생!",
                    passMsg: $"[방어 ON 결과] 로봇 통과 세션(ROBOT_PASS_HOLD)으로 플랩 급폐쇄 {res.AutoSlamPreventedCount}회 차단 + 통과 후 IR 카운트(2명) 감사로 무단 통과 보안 경보 발령 완료!");
            }
            else if (scenarioIdx == 8)
            {
                var res = await _ex009Runner.RunAsync(_rop, enableDefense);
                SetKpiResult(
                    isSuccess: !res.BlindCornerIncident && res.StaleFrameRejectedCount > 0 && res.FailSafeCreepApplied,
                    failMsg: "[방어 OFF 결과] 5.2초 지연된 과거 'ZONE_CLEAR' 영상을 무검증 신뢰해 1.2m/s 고속 코너 진입 → 사각지대 보행자와 급접근·비상정지 사고 발생!",
                    passMsg: $"[방어 ON 결과] TTL(1.0초) 초과 Stale 프레임 {res.StaleFrameRejectedCount}건 폐기 + Fail-Safe 서행(0.3m/s) 감속 진입으로 사각지대 보행자 안전 회피 완료!");
            }
            else if (scenarioIdx == 9)
            {
                var res = await _ex010Runner.RunAsync(_rop, enableDefense);
                SetKpiResult(
                    isSuccess: !res.HeadOnDeadlockOccurred && res.PocketYieldCount > 0 && res.BothReachedDestination,
                    failMsg: "[방어 OFF 결과] 단일 차선 협로(CORR_W↔CORR_E) 양방향 동시 진입 허가 → 복도 중앙 정면 대치(Head-on Standoff) 무한 데드락 발생!",
                    passMsg: $"[방어 ON 결과] 공차 AMR-02 회피 포켓(POCKET_1) 양보 {res.PocketYieldCount}회 + 협로 Mutex 독점 통과 → 양방향 로봇 모두 목적지 무사고 도착!");
            }
        }
        finally
        {
            ScenarioCombo.IsEnabled = true;
            BtnOff.IsEnabled = true;
            BtnOn.IsEnabled = true;
        }
    }

    private void SetKpiResult(bool isSuccess, string failMsg, string passMsg)
    {
        if (!isSuccess)
        {
            KpiBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
            ResultText.Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 165));
            ResultText.Text = failMsg;
        }
        else
        {
            KpiBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129));
            ResultText.Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183));
            ResultText.Text = passMsg;
        }
    }
}