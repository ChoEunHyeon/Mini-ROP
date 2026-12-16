using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using System.Text.Json;

namespace MiniROP.Engine;

public class AmrAgent : IAsyncDisposable
{
    private readonly IMqttClient _client = new MqttFactory().CreateMqttClient();

    public string RobotId { get; }
    public string OrderTopic => $"vda5050/v2/agv/{RobotId}/order";
    public string StateTopic => $"vda5050/v2/agv/{RobotId}/state";

    // 로봇 온보드 메모리에 들고 있는 현재 주행 상태
    public string CurrentOrderId { get; private set; } = "";
    public int CurrentUpdateId { get; private set; } = 0;
    public string CurrentNode { get; private set; } = "N1";

    // 시나리오 결과 판정용 카운터
    public bool ReverseDriveIncident { get; private set; }
    public int RejectedStaleCount { get; private set; }

    public AmrAgent(string robotId)
    {
        RobotId = robotId;
        _client.ApplicationMessageReceivedAsync += OnOrderReceivedAsync;
    }

    public async Task ConnectAsync()
    {
        var options = new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", MqttBroker.BrokerPort)
            .WithClientId($"{RobotId}-{Guid.NewGuid():N}")
            .Build();

        await _client.ConnectAsync(options);
        await _client.SubscribeAsync(OrderTopic, MqttQualityOfServiceLevel.AtLeastOnce);
    }

    private async Task OnOrderReceivedAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        var json = e.ApplicationMessage.ConvertPayloadToString() ?? "";
        var order = JsonSerializer.Deserialize<Vda5050OrderMessage>(json)!;

        // 1. [방어 ON] 동일 OrderUpdateId에서 이미 처리한 번호 이하(<=)가 들어오면 즉시 폐기
        if (ChaosRuntime.DefenseEnabled && order.OrderId == CurrentOrderId && order.OrderUpdateId <= CurrentUpdateId)
        {
            RejectedStaleCount++;
            await ChaosRuntime.LogAsync("SlotD", "SlotD", "VDA5050",
                $"[{RobotId} 구버전 폐기] 수신 updateId({order.OrderUpdateId}) <= 현재 updateId({CurrentUpdateId}) → 경로 덮어쓰기 차단!",
                "BLOCKED",
                $"Rule: Monotonic orderUpdateId Check\nCurrentNode: {CurrentNode} (주행 유지)\nIgnored BaseNodes: [{string.Join(" → ", order.BaseNodes)}]");

            await ReportStateAsync($"KEEP_MOVING_{CurrentNode}", "STALE_UPDATE_IGNORED");
            return;
        }

        // 2. [방어 OFF] 구버전 패킷을 그대로 덮어써서 이미 지나간 노드로 역주행 사고 발생
        if (order.OrderId == CurrentOrderId && order.OrderUpdateId < CurrentUpdateId)
        {
            ReverseDriveIncident = true;
            string prevNode = CurrentNode;
            CurrentUpdateId = order.OrderUpdateId;
            CurrentNode = order.BaseNodes[0];

            await ChaosRuntime.LogAsync("SlotD", "SlotD", "VDA5050",
                $"⚠️ [{RobotId} 역주행 사고] 구버전(updateId:{order.OrderUpdateId}) 무검증 덮어쓰기 → {prevNode}에서 {CurrentNode}로 급제동·역주행!",
                "DROPPED",
                $"Overwrite Bug!\nRobot was at {prevNode}, forced back to [{string.Join(" → ", order.BaseNodes)}]");

            await ReportStateAsync($"REVERSE_JERK_TO_{CurrentNode}", "REVERSE_COLLISION_RISK");
            return;
        }

        // 3. 정상 신규 오더 또는 주행 구간(Base) 연장
        CurrentOrderId = order.OrderId;
        CurrentUpdateId = order.OrderUpdateId;
        CurrentNode = order.BaseNodes[^1];

        await ChaosRuntime.LogAsync("SlotD", "SlotD", "VDA5050",
            $"[{RobotId} 주행 갱신] updateId: {CurrentUpdateId} 승인 → [{string.Join(" → ", order.BaseNodes)}] 이동 완료 (현재: {CurrentNode})",
            "OK",
            $"Active OrderId: {CurrentOrderId}\nOrderUpdateId: {CurrentUpdateId}\nReached Node: {CurrentNode}");

        await ReportStateAsync("MOVING_NORMAL");
    }

    // mqtt 응답 작성 -> broker에 전송
    private async Task ReportStateAsync(string drivingStatus, string? errorCode = null)
    {
        var state = new Vda5050StateMessage(CurrentOrderId, CurrentUpdateId, CurrentNode, drivingStatus, errorCode);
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