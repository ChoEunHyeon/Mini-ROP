using MiniROP.Engine;
using MiniROP.Scenarios;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MiniROP;

public partial class MainWindow : Window
{
    private readonly RopServer _rop = new(); 
    private readonly MqttBroker _broker = new();   
    private readonly Ex001Runner _ex001Runner = new();
    private readonly Ex002Runner _ex008Runner = new();
    private readonly Ex003Runner _ex014Runner = new();
    private readonly Ex004Runner _ex004Runner = new();
    private readonly Ex005Runner _ex005Runner = new();

    public MainWindow()
    {
        InitializeComponent();
        TraceListBox.ItemsSource = ChaosRuntime.Traces;
        UpdateScenarioLabels();

        ChaosRuntime.TraceAdded += item =>
        {
            TraceListBox.SelectedItem = item;
            TraceListBox.ScrollIntoView(item);
        };

        ChaosRuntime.StepWaitingChanged += isWaiting =>
        {
            BtnNextStep.IsEnabled = isWaiting;
        };

        Loaded += async (_, _) =>
        {
            await _broker.StartAsync();
            await _rop.StartAsync();
            ServerStatusText.Text = "● ROP(HTTP:5000) & MQTT(:11883) 구동 중";
            ServerStatusText.Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129));
            BtnOff.IsEnabled = true;
            BtnOn.IsEnabled = true;
        };

        Closed += async (_, _) =>
        {
            await _rop.StopAsync();
            await _broker.StopAsync();
        };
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
                ResultText.Text = "[EX-001] 201 응답 유실(Timeout)로 클라이언트가 재전송할 때의 중복 배차 A/B 비교를 실행하세요.";
                break;
            case 1:
                BtnOff.Content = "1. 방어 OFF (폭주 무방비)";
                BtnOn.Content = "2. 방어 ON (429 미들웨어)";
                ResultText.Text = "[EX-008] 순간 4건 연속 폭주 호출 시 최전방 429 선제 차단 및 Retry-After 백오프 복구를 검증하세요.";
                break;
            case 2:
                BtnOff.Content = "1. 방어 OFF (유령 화물 사고)";
                BtnOn.Content = "2. 방어 ON (409 상태 방어)";
                ResultText.Text = "[EX-014] 화물 적재 주행 중(LOADED_MOVING)인 로봇에 강제 취소(DELETE)가 들어올 때의 상태 머신 방어를 검증하세요.";
                break;
            case 3:
                BtnOff.Content = "1. 방어 OFF (역주행 사고)";
                BtnOn.Content = "2. 방어 ON (updateId 검증)";
                ResultText.Text = "[EX-004] Wi-Fi 로밍 중 MQTT QoS 1 옛날 패킷(updateId:1)이 뒤늦게 재수신될 때의 VDA 5050 주행 방어를 검증하세요.";
                break;
            case 4:
                BtnOff.Content = "1. 방어 OFF (교차로 데드락)";
                BtnOn.Content = "2. 방어 ON (LWT & 우회 배차)";
                ResultText.Text = "[EX-005] 교차로(N2) 점유 로봇이 전원 차단으로 돌연사했을 때 MQTT LWT 감지 및 후속 로봇 우회 배차를 검증하세요.";
                break;

        }
    }

    private void ModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ChaosRuntime.Mode = ModeCombo.SelectedIndex switch
        {
            0 => ReplayMode.SlowMotion,
            1 => ReplayMode.SingleStep,
            _ => ReplayMode.Instant
        };

        if (ChaosRuntime.Mode != ReplayMode.SingleStep)
            ChaosRuntime.ReleaseAllPendingSteps();
    }

    private void BtnNextStep_Click(object sender, RoutedEventArgs e)
    {
        ChaosRuntime.NextStep();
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

            if (scenarioIdx == 0)
            {
                await _ex001Runner.RunAsync(_rop, enableDefense);
                int count = ChaosRuntime.DispatchedRobotCount;
                SetKpiResult(
                    isSuccess: count == 1,
                    failMsg: $"[방어 OFF 결과] 동일 오더에 출동한 로봇: {count}대 (AMR-01, AMR-02 중복 배차 사고 발생!)",
                    passMsg: $"[방어 ON 결과] 동일 오더에 출동한 로봇: {count}대 (Idempotency-Key 캐시 히트 → 중복 배차 0건 완벽 방어!)");
            }
            else if (scenarioIdx == 1)
            {
                await _ex008Runner.RunAsync(_rop, enableDefense);
                int blocked = ChaosRuntime.Blocked429Count;
                SetKpiResult(
                    isSuccess: blocked > 0,
                    failMsg: "[방어 OFF 결과] 폭주 패킷 4건 전부 코어 엔드포인트 직격! (미들웨어 차단 0건 → 서버 과부하 위험)",
                    passMsg: $"[방어 ON 결과] 폭주 패킷 {blocked}건 미들웨어 선제 차단(429) 성공! → 클라이언트 Retry-After(2초) 대기 후 안전 복구 완료");
            }
            else if (scenarioIdx == 2)
            {
                await _ex014Runner.RunAsync(_rop, enableDefense);
                SetKpiResult(
                    isSuccess: !ChaosRuntime.OrphanedCargoIncident,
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