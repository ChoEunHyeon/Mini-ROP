using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using System.Text.Json;

namespace MiniROP.Engine;

// Slot C: 오피스 빌딩 출입통제(ACS) 스피드게이트 에이전트
public class SpeedGateAgent : IAsyncDisposable
{
    private readonly IMqttClient _client = new MqttFactory().CreateMqttClient();

    public string GateId { get; }
    public string CommandTopic => $"facility/v1/gate/{GateId}/cmd";
    public string StateTopic => $"facility/v1/gate/{GateId}/state";

    public string FlapState { get; private set; } = "CLOSED_LOCKED";
    public bool IsRobotSessionHold { get; private set; }
    public int IrPassCount { get; private set; }

    // KPI 판정용 카운터
    public bool FlapCollisionIncident { get; private set; }
    public int AutoSlamPreventedCount { get; private set; }

    public SpeedGateAgent(string gateId)
    {
        GateId = gateId;
        _client.ApplicationMessageReceivedAsync += OnCommandReceivedAsync;
    }

    public async Task ConnectAsync()
    {
        var options = new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", MqttBroker.BrokerPort)
            .WithClientId($"{GateId}-{Guid.NewGuid():N}")
            .Build();

        await _client.ConnectAsync(options);
        await _client.SubscribeAsync(CommandTopic, MqttQualityOfServiceLevel.AtLeastOnce);
    }

    private async Task OnCommandReceivedAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        var json = e.ApplicationMessage.ConvertPayloadToString() ?? "";
        var cmd = JsonSerializer.Deserialize<SpeedGateCommandMessage>(json)!;

        switch (cmd.Command)
        {
            // [방어 OFF] 일반 사원증 1회 통과 펄스 (IR 센서 1회 감지 즉시 플랩 폐쇄)
            case "OPEN_ONCE":
                IsRobotSessionHold = false;
                IrPassCount = 0;
                FlapState = "OPEN_SINGLE_PULSE";
                await ReportStateAsync();
                break;

            // [방어 ON] 로봇 전용 통과 트랜잭션 (ROP가 해제할 때까지 IR 감지 자동 닫힘 억제 + 통과 수 카운트)
            case "ROBOT_PASS_HOLD":
                IsRobotSessionHold = true;
                IrPassCount = 0;
                FlapState = "HELD_FOR_ROBOT_SESSION";
                await ReportStateAsync();
                break;

            // [방어 ON] 로봇 보안 구역 진입 완료 후 홀드 해제 및 플랩 잠금
            case "CLOSE_RELEASE":
                IsRobotSessionHold = false;
                FlapState = "CLOSED_LOCKED";
                await ReportStateAsync();
                break;
        }
    }

    // 로봇이 게이트에 진입하는 순간 보행자가 먼저 가로질러 통과(새치기/무단 동반 통과)하는 상황 재현
    public async Task<bool> SimulatePedestrianCutInAsync(string crossingRobotId)
    {
        // 선행 보행자가 광센서(IR) 라인을 먼저 통과함 -> 카운트 1 증가
        IrPassCount++;

        // 1. [방어 ON] 로봇 전용 세션 홀드 중이면 플랩 닫힘을 억제하고 보행자 통과 카운트만 누적 기록
        if (IsRobotSessionHold)
        {
            AutoSlamPreventedCount++;
            IrPassCount++; // 뒤따라 정상 통과한 로봇까지 합산 (총 2개 객체 통과)

            await SceneRuntime.LogAsync("SlotC", "SlotC", "ACS-SENSOR",
                $"[{GateId} 급폐쇄 차단 & 카운트 기록] 보행자 새치기(IR #1) 감지됐으나 ROBOT_PASS_HOLD 유지 → 플랩 충돌 방지 및 총 통과 수({IrPassCount}) 기록!",
                "BLOCKED",
                $"GateId: {GateId}\nRobotSessionHold: TRUE\nIR Sensor Events: #1 Pedestrian (Cut-in), #2 {crossingRobotId}\nAction: Flap Slam Suppressed, Audit Counter = {IrPassCount}");

            return true; // 로봇 안전 통과
        }

        // 2. [방어 OFF] 일반 1회권 모드에서는 보행자가 지나가는 순간 1회권이 소진되어 0.5초 만에 유리 날개 즉시 폐쇄!
        FlapCollisionIncident = true;
        FlapState = "SLAMMED_ON_ROBOT";

        await SceneRuntime.LogAsync("SlotC", "SlotC", "FACILITY",
            $"⚡ [{GateId} 유리 플랩 충돌 사고] 새치기 보행자로 1회 통과권 소진(IR #1) → 플랩 즉시 닫힘 발동으로 진입 중이던 {crossingRobotId} 정면충돌!",
            "DROPPED",
            $"GateId: {GateId}\nMode: OPEN_ONCE (1-Person Pulse)\nIncident: Pedestrian consumed IR pulse -> Flap closed on {crossingRobotId}!");

        await ReportStateAsync(errorCode: "FLAP_STRUCK_ROBOT");
        return false; // 로봇 진입 실패
    }

    private async Task ReportStateAsync(string? errorCode = null)
    {
        var state = new SpeedGateStateMessage(GateId, FlapState, IsRobotSessionHold, IrPassCount, errorCode);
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