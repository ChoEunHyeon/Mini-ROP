using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using System.Text.Json;

namespace MiniROP.Engine;

public class RopMqtt : IAsyncDisposable
{
    private readonly IMqttClient _client = new MqttFactory().CreateMqttClient();
    private TaskCompletionSource<Vda5050StateMessage>? _stateAckWaiter;

    public RopMqtt()
    {
        _client.ApplicationMessageReceivedAsync += OnRobotStateReceivedAsync;
    }

    public async Task ConnectAsync()
    {
        var options = new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", MqttBroker.BrokerPort)
            .WithClientId($"ROP-Core-{Guid.NewGuid():N}")
            .Build();

        await _client.ConnectAsync(options);
        await _client.SubscribeAsync("vda5050/v2/agv/+/state", MqttQualityOfServiceLevel.AtLeastOnce);
    }

    public async Task SendOrderAsync(string robotId, Vda5050OrderMessage order, string logSummary, string logTag = "OK")
    {
        _stateAckWaiter = new TaskCompletionSource<Vda5050StateMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        string topic = $"vda5050/v2/agv/{robotId}/order";
        var json = JsonSerializer.Serialize(order, new JsonSerializerOptions { WriteIndented = true });
        string dupHeader = order.IsSimulatedDelayedDup
            ? "QoS: 1 (AtLeastOnce) | DUP: 1 (Broker Retransmission)"
            : "QoS: 1 (AtLeastOnce) | DUP: 0";

        await ChaosRuntime.LogAsync("SlotB", "SlotD", "MQTT",
            logSummary, logTag,
            $"Broker: tcp://127.0.0.1:{MqttBroker.BrokerPort}\nTopic: {topic}\n{dupHeader}\n\n{json}");

        var msg = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(json)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build();

        await _client.PublishAsync(msg);
        await _stateAckWaiter.Task; // 로봇이 state 보고를 올려줄 때까지 스텝 동기화 대기
    }

    // 로봇에게 메시지 받았을때
    private async Task OnRobotStateReceivedAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        var json = e.ApplicationMessage.ConvertPayloadToString() ?? "";
        var state = JsonSerializer.Deserialize<Vda5050StateMessage>(json)!;

        string tag = state.ErrorCode switch
        {
            "REVERSE_COLLISION_RISK" => "DROPPED",
            "STALE_UPDATE_IGNORED" => "RECOVERED",
            _ => "OK"
        };

        await ChaosRuntime.LogAsync("SlotD", "SlotB", "MQTT",
            $"STATE 수신 (lastNode: {state.LastNodeId}, updateId: {state.OrderUpdateId}, status: {state.DrivingStatus})",
            tag,
            $"Topic: {e.ApplicationMessage.Topic} (QoS 1)\nPayload:\n{json}");

        _stateAckWaiter?.TrySetResult(state);
    }

    public async ValueTask DisposeAsync()
    {
        if (_client.IsConnected)
            await _client.DisconnectAsync();
        _client.Dispose();
    }
}