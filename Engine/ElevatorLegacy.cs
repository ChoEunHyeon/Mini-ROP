using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using System.Text.Json;

namespace MiniROP.Engine;

// Slot C: 빌딩 엘리베이터 제어 에이전트
public class ElevatorLegacy : IAsyncDisposable
{
    private readonly IMqttClient _client = new MqttFactory().CreateMqttClient();

    public string ElevatorId { get; }
    public string CommandTopic => $"facility/v1/elevator/{ElevatorId}/cmd";
    public string StateTopic => $"facility/v1/elevator/{ElevatorId}/state";

    public string CurrentFloor { get; private set; } = "1F";
    public string DoorState { get; private set; } = "CLOSED";
    public bool IsHoldLocked { get; private set; }

    // 시나리오 KPI 판정용 카운터
    public bool DoorCollisionIncident { get; private set; }
    public int AutoClosePreventedCount { get; private set; }
    public bool ReachedTargetFloor => CurrentFloor == "5F";

    public ElevatorLegacy(string elevatorId)
    {
        ElevatorId = elevatorId;
        _client.ApplicationMessageReceivedAsync += OnCommandReceivedAsync;
    }

    public async Task ConnectAsync()
    {
        var options = new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", MqttBroker.BrokerPort)
            .WithClientId($"{ElevatorId}-{Guid.NewGuid():N}")
            .Build();

        await _client.ConnectAsync(options);
        await _client.SubscribeAsync(CommandTopic, MqttQualityOfServiceLevel.AtLeastOnce);
    }

    private async Task OnCommandReceivedAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        var json = e.ApplicationMessage.ConvertPayloadToString() ?? "";
        var cmd = JsonSerializer.Deserialize<ElevatorCommandMessage>(json)!;

        switch (cmd.Command)
        {
            // [방어 OFF] 일반 승객용 열림 (3초 뒤 자체 타이머로 자동 닫힘)
            case "OPEN_AUTO_CLOSE":
                CurrentFloor = cmd.TargetFloor;
                IsHoldLocked = false;
                DoorState = "OPEN_TIMER_3S";
                await ReportStateAsync();
                break;

            // [방어 ON] 로봇 탑승용 상시 개방 고정 (ROP가 해제할 때까지 자동 닫힘 차단)
            case "HOLD_OPEN":
                CurrentFloor = cmd.TargetFloor;
                IsHoldLocked = true;
                DoorState = "HELD_OPEN_LOCKED";
                await ReportStateAsync();
                break;

            // [방어 ON] 로봇 내부 안착 확인 후 도어 잠금 해제 및 목적층 이동
            case "RELEASE_AND_MOVE":
                IsHoldLocked = false;
                CurrentFloor = cmd.TargetFloor;
                DoorState = $"ARRIVED_{CurrentFloor}_OPEN";
                await ReportStateAsync();
                break;
        }
    }

    // 로봇이 문턱에서 지연(4.5초)되는 도중 승강기 기본 닫힘 타이머(3.0초)가 만료되는 순간 재현
    public async Task<bool> SimulateAutoCloseTimerTickAsync(string crossingRobotId)
    {
        // 1. [방어 ON] HOLD_OPEN 인터락이 걸려 있으면 자체 타이머 닫힘을 차단하고 개방 유지
        if (IsHoldLocked)
        {
            AutoClosePreventedCount++;
            await SceneRuntime.LogAsync("SlotC", "SlotC", "INTERLOCK",
                $"[{ElevatorId} 자동 닫힘 차단] 기본 3초 타이머가 경과했으나 HOLD_OPEN 잠금 활성화 중 → 도어 상시 개방 유지!",
                "BLOCKED",
                $"ElevatorId: {ElevatorId}\nHoldOpenLock: TRUE\nCrossingRobot: {crossingRobotId}\nAction: Auto-Close Suppressed (Safe to Board)");

            return true; // 로봇 계속 진입 가능
        }

        // 2. [방어 OFF] 일반 열림 상태에서는 3초 만료 즉시 문이 닫히며 문턱 위의 로봇과 충돌!
        DoorCollisionIncident = true;
        DoorState = "JAMMED_ON_ROBOT";

        await SceneRuntime.LogAsync("SlotC", "SlotC", "FACILITY",
            $"⚡ [{ElevatorId} 도어 충돌 사고] 승객용 자동 닫힘(3초) 만료 → 문턱 통과 중인 {crossingRobotId}에 도어 닫힘·끼임 발생!",
            "DROPPED",
            $"ElevatorId: {ElevatorId}\nHoldOpenLock: FALSE\nIncident: Door closed while {crossingRobotId} was straddling the sill!");

        await ReportStateAsync(errorCode: "DOOR_STRUCK_OBSTACLE");
        return false; // 로봇 진입 실패
    }

    private async Task ReportStateAsync(string? errorCode = null)
    {
        var state = new ElevatorStateMessage(ElevatorId, CurrentFloor, DoorState, IsHoldLocked, errorCode);
        var json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });

        var msg = new MqttApplicationMessageBuilder()
            .WithTopic(StateTopic)
            .WithPayload(json)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build();

        await _client.PublishAsync(msg);
    }

    public async ValueTask DisposeAsync()
    {
        if (_client.IsConnected)
            await _client.DisconnectAsync();
        _client.Dispose();
    }
}