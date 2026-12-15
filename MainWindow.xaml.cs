using MiniROP.Engine;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MiniROP;

public partial class MainWindow : Window
{
    private readonly LoopbackServerHost _serverHost = new();
    private readonly Ex001Runner _ex001Runner = new();

    public MainWindow()
    {
        InitializeComponent();
        TraceListBox.ItemsSource = ChaosRuntime.Traces;

        // 패킷이 1줄 추가될 때마다 즉시 포커스 이동 -> 우측 Raw 인스펙터 실시간 변경!
        ChaosRuntime.TraceAdded += item =>
        {
            TraceListBox.SelectedItem = item;
            TraceListBox.ScrollIntoView(item);
        };

        // 수동 1스텝 모드에서 다음 단계 대기 중일 때만 [다음 패킷 ▶] 버튼 활성화
        ChaosRuntime.StepWaitingChanged += isWaiting =>
        {
            BtnNextStep.IsEnabled = isWaiting;
        };

        Loaded += async (_, _) =>
        {
            await _serverHost.StartAsync();
            ServerStatusText.Text = "● 내장 ROP 서버 구동 중 (localhost:5000)";
            ServerStatusText.Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129));
            BtnOff.IsEnabled = true;
            BtnOn.IsEnabled = true;
        };

        Closed += async (_, _) => await _serverHost.StopAsync();
    }

    private void ModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ChaosRuntime.Mode = ModeCombo.SelectedIndex switch
        {
            0 => ReplayMode.SlowMotion,
            1 => ReplayMode.SingleStep,
            _ => ReplayMode.Instant
        };

        // 수동 모드에서 멈춰 있다가 슬로우/실시간으로 바꾸면 즉시 나머지 진행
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
        BtnOff.IsEnabled = false;
        BtnOn.IsEnabled = false;
        ResultText.Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        ResultText.Text = "시퀀스 진행 중...";

        try
        {
            await _ex001Runner.RunAsync(enableDefense: enableDefense, injectDropFault: true);

            int count = ChaosRuntime.DispatchedRobotCount;
            if (count > 1)
            {
                KpiBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
                ResultText.Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 165));
                ResultText.Text = $"[방어 OFF 결과] 동일 오더에 출동한 로봇: {count}대 (AMR-01, AMR-02 중복 배차 사고 발생!)";
            }
            else
            {
                KpiBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                ResultText.Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183));
                ResultText.Text = $"[방어 ON 결과] 동일 오더에 출동한 로봇: {count}대 (Idempotency-Key 캐시 히트 → 중복 배차 0건 완벽 방어!)";
            }
        }
        finally
        {
            BtnOff.IsEnabled = true;
            BtnOn.IsEnabled = true;
        }
    }
}