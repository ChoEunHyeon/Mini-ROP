using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace MiniROP.Engine;

public static class ChaosRuntime
{
    public static ObservableCollection<PacketTrace> Traces { get; } = [];
    private static readonly ConcurrentQueue<TaskCompletionSource<bool>> _stepQueue = new();
    private static readonly Stopwatch _simClock = Stopwatch.StartNew();
    private static int _pauseDepth;
    private static int _seq;

    public static ReplayMode Mode { get; set; } = ReplayMode.SlowMotion;
    public static int SlowMotionDelayMs { get; set; } = 1200;

    // UI 렌더링/싱글스텝 대기 시간을 제외한 순수 시뮬레이션 경과 시각 (Rate Limit 윈도우 계산용)
    public static TimeSpan SimElapsed => _simClock.Elapsed;

    // 시나리오 공통 제어 스위치 및 집계 카운터
    public static bool DefenseEnabled { get; set; } = true;
    public static bool RateLimitEnabled { get; set; } = false;
    public static bool DropNextResponse { get; set; } = false;

    public static int DispatchedRobotCount { get; set; } = 0;
    public static int Blocked429Count { get; set; } = 0;
    public static bool OrphanedCargoIncident { get; set; } = false;

    public static event Action<PacketTrace>? TraceAdded;
    public static event Action<bool>? StepWaitingChanged;

    public static void Reset()
    {
        _seq = 0;
        DispatchedRobotCount = 0;
        Blocked429Count = 0;
        OrphanedCargoIncident = false;
        DropNextResponse = false;
        RateLimitEnabled = false;

        ReleaseAllPendingSteps();
        _pauseDepth = 0;
        _simClock.Restart();
        Application.Current.Dispatcher.Invoke(() => Traces.Clear());
    }

    public static void NextStep()
    {
        if (_stepQueue.TryDequeue(out var tcs))
        {
            StepWaitingChanged?.Invoke(!_stepQueue.IsEmpty);
            tcs.TrySetResult(true);
        }
    }

    public static void ReleaseAllPendingSteps()
    {
        while (_stepQueue.TryDequeue(out var tcs))
            tcs.TrySetResult(true);
        StepWaitingChanged?.Invoke(false);
    }

    public static async Task LogAsync(string from, string to, string proto, string summary, string tag, string raw)
    {
        var item = new PacketTrace(
            Interlocked.Increment(ref _seq),
            DateTime.Now.ToString("HH:mm:ss.fff"),
            from, to, proto, summary, tag, raw);

        // UI 애니메이션 및 싱글스텝 대기 중에는 Rate Limit 시계를 일시정지
        if (Interlocked.Increment(ref _pauseDepth) == 1)
            _simClock.Stop();

        try
        {
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                Traces.Add(item);
                TraceAdded?.Invoke(item);
            }, DispatcherPriority.Background);

            if (Mode == ReplayMode.SlowMotion)
            {
                await Task.Delay(SlowMotionDelayMs);
            }
            else if (Mode == ReplayMode.SingleStep)
            {
                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _stepQueue.Enqueue(tcs);
                Application.Current.Dispatcher.Invoke(() => StepWaitingChanged?.Invoke(true));
                await tcs.Task;
            }
        }
        finally
        {
            if (Interlocked.Decrement(ref _pauseDepth) == 0)
                _simClock.Start();
        }
    }
}
