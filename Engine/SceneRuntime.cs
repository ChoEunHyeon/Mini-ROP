using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace MiniROP.Engine;

public static class SceneRuntime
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
    public static event Action? TracesCleared; // 시나리오 재실행 시 감사 창 동기 초기화용
    public static event Action<bool>? StepWaitingChanged;
    
    public static Func<PacketTrace, Task>? TraceHookAsync { get; set; } // 패킷 발생 시 애니메이션을 동기 실행하는 훅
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
        Application.Current.Dispatcher.Invoke(() =>
        {
            Traces.Clear();
            TracesCleared?.Invoke();
        });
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
                    from, to, proto, summary, tag, raw,
                    (long)SimElapsed.TotalMilliseconds); // UI 딜레이가 제외된 순수 시뮬레이션 단조 시각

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

            static async Task RunMapHookSafeAsync(PacketTrace trace)
            {
                var hook = TraceHookAsync;
                var dispatcher = Application.Current?.Dispatcher;
                if (hook == null || dispatcher == null) return;

                try
                {
                    if (dispatcher.CheckAccess())
                        await hook(trace);
                    else
                        await dispatcher.InvokeAsync(() => hook(trace)).Task.Unwrap();
                }
                catch (OperationCanceledException) { }
            }

            if (Mode == ReplayMode.SlowMotion)
            {
                // 슬로우 모션 딜레이와 맵 이동 애니메이션이 모두 끝날 때 다음 패킷으로 진행
                await Task.WhenAll(Task.Delay(SlowMotionDelayMs), RunMapHookSafeAsync(item));
            }
            else if (Mode == ReplayMode.SingleStep)
            {
                // 수동 1스텝: 현재 패킷의 맵 동작을 먼저 보여준 뒤 [다음 패킷 ▶] 클릭 대기
                await RunMapHookSafeAsync(item);

                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _stepQueue.Enqueue(tcs);
                Application.Current.Dispatcher.Invoke(() => StepWaitingChanged?.Invoke(true));
                await tcs.Task;
            }
            else
            {
                await RunMapHookSafeAsync(item);
            }
        }
        finally
        {
            if (Interlocked.Decrement(ref _pauseDepth) == 0)
                _simClock.Start();
        }
    }
}
