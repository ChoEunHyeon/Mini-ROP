using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using System.Collections.Concurrent;
using System.Text.Json;

namespace MiniROP.Engine;

public class RopMqtt : IAsyncDisposable
{
    private readonly IMqttClient _client = new MqttFactory().CreateMqttClient();
    private TaskCompletionSource<Vda5050StateMessage>? _stateAckWaiter;

    private TaskCompletionSource<bool>? _lwtAckWaiter; //UI 전달 지연 해결을 위함
    private TaskCompletionSource<ElevatorStateMessage>? _elevatorAckWaiter; //UI 전달 지연 해결을 위함

    // 교차로 노드 점유 테이블 (Key: NodeId, Value: 점유 중인 RobotId) 및 고장 격리 노드 목록
    private readonly ConcurrentDictionary<string, string> _nodeLocks = new();
    private readonly ConcurrentDictionary<string, string> _faultIsolatedNodes = new();
    private readonly ConcurrentDictionary<string, string> _lastRobotNodes = new();


    public int LwtDetectedCount { get; private set; }

    public RopMqtt()
    {
        _client.ApplicationMessageReceivedAsync += OnMqttMessageReceivedAsync;
    }

    public void ResetTrafficState()
    {
        _nodeLocks.Clear();
        _faultIsolatedNodes.Clear();
        _lastRobotNodes.Clear();
        LwtDetectedCount = 0;
    }

    // 다른 로봇 이동 불가능하도록 노드 잠금
    public void LockNode(string nodeId, string robotId) => _nodeLocks[nodeId] = robotId;

    // UI 지연 해결을 위함
    public void PrepareLwtWaiter()
        => _lwtAckWaiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    public void PrepareElevatorWaiter()
        => _elevatorAckWaiter = new TaskCompletionSource<ElevatorStateMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task WaitForLwtAsync() => _lwtAckWaiter?.Task ?? Task.CompletedTask;
    public Task WaitForElevatorStateAsync() => _elevatorAckWaiter?.Task ?? Task.CompletedTask;

    public async Task ConnectAsync()
    {
        var options = new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", MqttBroker.BrokerPort)
            .WithClientId($"ROP-Core-{Guid.NewGuid():N}")
            .Build();

        await _client.ConnectAsync(options);
        await _client.SubscribeAsync("vda5050/v2/agv/+/state", MqttQualityOfServiceLevel.AtLeastOnce);
        await _client.SubscribeAsync("vda5050/v2/agv/+/connection", MqttQualityOfServiceLevel.AtLeastOnce);
        await _client.SubscribeAsync("facility/v1/elevator/+/state", MqttQualityOfServiceLevel.AtLeastOnce);
    }

    public async Task SendOrderAsync(string robotId, Vda5050OrderMessage order, string logSummary, string logTag = "OK")
    {
        _stateAckWaiter = new TaskCompletionSource<Vda5050StateMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        string topic = $"vda5050/v2/agv/{robotId}/order";
        var json = JsonSerializer.Serialize(order, new JsonSerializerOptions { WriteIndented = true });
        string dupHeader = order.IsSimulatedDelayedDup
            ? "QoS: 1 (AtLeastOnce) | DUP: 1 (Broker Retransmission)"
            : "QoS: 1 (AtLeastOnce) | DUP: 0";

        await SceneRuntime.LogAsync("SlotB", "SlotD", "MQTT",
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

    // [EX-006] Slot C 빌딩 엘리베이터로 제어 명령 발행 및 상태 응답 대기
    public async Task<ElevatorStateMessage> SendElevatorCommandAsync(
        string elevatorId, ElevatorCommandMessage cmd, string logSummary, string logTag = "OK")
    {
        _elevatorAckWaiter = new TaskCompletionSource<ElevatorStateMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        string topic = $"facility/v1/elevator/{elevatorId}/cmd";
        var json = JsonSerializer.Serialize(cmd, new JsonSerializerOptions { WriteIndented = true });

        await SceneRuntime.LogAsync("SlotB", "SlotC", "MQTT",
            logSummary, logTag,
            $"Broker: tcp://127.0.0.1:{MqttBroker.BrokerPort}\nTopic: {topic}\n\n{json}");

        var msg = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(json)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build();

        await _client.PublishAsync(msg);
        return await _elevatorAckWaiter.Task;
    }

    // [EX-006] 로봇의 VDA 5050 최종 위치가 케이지 내부(N3_CABIN)인지 검증한 뒤 목적층 출발 지시
    public async Task VerifyCabinBoardedAndMoveAsync(
        string robotId, string requiredCabinNode, string elevatorId, string targetFloor)
    {
        _lastRobotNodes.TryGetValue(robotId, out var currentNode);
        if (currentNode != requiredCabinNode)
        {
            await SceneRuntime.LogAsync("SlotB", "SlotB", "INTERLOCK",
                $"[출발 보류] {robotId} 내부 안착 미확인(현재: {currentNode ?? "알수없음"}) → 승강기 출발 차단!",
                "BLOCKED",
                $"RequiredNode: {requiredCabinNode}\nReportedNode: {currentNode}");
            return;
        }

        await SendElevatorCommandAsync(
            elevatorId,
            new ElevatorCommandMessage(elevatorId, "RELEASE_AND_MOVE", targetFloor),
            logSummary: $"[안착 검증 완료: {robotId} == {requiredCabinNode}] HOLD 잠금 해제 및 {targetFloor} 이동 지시",
            logTag: "RECOVERED");
    }

    // 후속 로봇 배차 시 교차로 점유/고장 상태를 확인해 대기 또는 우회 경로 하달
    public async Task<(bool DeadlockOccurred, bool Rerouted)> DispatchWithTrafficControlAsync(
        string robotId, string orderId, string[] primaryPath, string[] bypassPath)
    {
        // 1. LWT로 고장 격리된 노드가 경로에 있으면 기다리지 않고 즉시 우회 경로로 배차
        var isolatedNode = primaryPath.FirstOrDefault(n => _faultIsolatedNodes.ContainsKey(n));
        if (isolatedNode != null)
        {
            string deadRobot = _faultIsolatedNodes[isolatedNode];
            await SceneRuntime.LogAsync("SlotB", "SlotB", "TRAFFIC",
                $"[데드락 회피 & 우회 전환] {isolatedNode} 고장 격리({deadRobot}) 확인 → {robotId} 우회 경로([{string.Join("→", bypassPath)}]) 산출!",
                "RECOVERED",
                $"Blocked Primary Path: [{string.Join(" → ", primaryPath)}]\nBypass Path Selected: [{string.Join(" → ", bypassPath)}]");

            await SendOrderAsync(robotId,
                new Vda5050OrderMessage(orderId, OrderUpdateId: 1, BaseNodes: bypassPath),
                logSummary: $"PUBLISH order ({robotId} 우회 경로 [{string.Join("→", bypassPath)}] 즉시 주행 허가)");

            return (DeadlockOccurred: false, Rerouted: true);
        }

        // 2. LWT 미적용 시: 죽은 로봇이 여전히 정상 점유 중인 줄 알고 후속 로봇이 무한 대기(데드락)
        var lockedNode = primaryPath.FirstOrDefault(n => _nodeLocks.TryGetValue(n, out var holder) && holder != robotId);
        if (lockedNode != null)
        {
            string holder = _nodeLocks[lockedNode];
            await SceneRuntime.LogAsync("SlotB", "SlotB", "TRAFFIC",
                $"⚠️ [교차로 데드락 발생] {lockedNode} 점유 로봇({holder}) 돌연사 미감지 → 후속 {robotId} 진입 허가 무한 대기!",
                "DROPPED",
                $"Requested Path: [{string.Join(" → ", primaryPath)}]\nLocked Node: {lockedNode} (Held by dead {holder})\nStatus: INFINITE_WAIT_DEADLOCK");

            return (DeadlockOccurred: true, Rerouted: false);
        }
        await SendOrderAsync(robotId,
                new Vda5050OrderMessage(orderId, OrderUpdateId: 1, BaseNodes: primaryPath),
                logSummary: $"PUBLISH order ({robotId} 기본 경로 [{string.Join("→", primaryPath)}] 주행 허가)");

        return (DeadlockOccurred: false, Rerouted: false);
    }

    // Connection으로 끝나면 Connection 처리 구문, 나머지는 State 처리 구문
    private Task OnMqttMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        string topic = e.ApplicationMessage.Topic;
        if (topic.StartsWith("facility/v1/elevator/"))
            return OnElevatorStateReceivedAsync(e);

        if (e.ApplicationMessage.Topic.EndsWith("/connection"))
            return OnRobotConnectionReceivedAsync(e);

        return OnRobotStateReceivedAsync(e);
    }
    #region Elevator Event Handler
    private async Task OnElevatorStateReceivedAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        var json = e.ApplicationMessage.ConvertPayloadToString() ?? "";
        var state = JsonSerializer.Deserialize<ElevatorStateMessage>(json)!;

        string tag = state.ErrorCode != null ? "DROPPED"
            : state.DoorState.StartsWith("ARRIVED_") ? "RECOVERED"
            : !state.IsHoldLocked && state.DoorState.Contains("TIMER") ? "WARN"
            : "OK";

        await SceneRuntime.LogAsync("SlotC", "SlotB", "MQTT",
            $"EV STATE 수신 ({state.ElevatorId} | 층: {state.CurrentFloor}, 도어: {state.DoorState}, Hold잠금: {state.IsHoldLocked})",
            tag,
            $"Topic: {e.ApplicationMessage.Topic}\nPayload:\n{json}");

        _elevatorAckWaiter?.TrySetResult(state);
    }
    #endregion

    #region Robot Event Handler
    // 브로커가 대신 발송한 LWT(CONNECTIONBROKEN) 수신 시 데드락 해제
    private async Task OnRobotConnectionReceivedAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        var json = e.ApplicationMessage.ConvertPayloadToString() ?? "";
        var conn = JsonSerializer.Deserialize<Vda5050ConnectionMessage>(json)!;

        if (conn.ConnectionState == "CONNECTIONBROKEN")
        {
            LwtDetectedCount++;

            var heldNodes = _nodeLocks.Where(kv => kv.Value == conn.RobotId).Select(kv => kv.Key).ToList();
            foreach (var node in heldNodes)
            {
                _nodeLocks.TryRemove(node, out _);
                _faultIsolatedNodes[node] = conn.RobotId; // 대기 Lock은 풀고 물리적 장애 구역으로 전환
            }

            string nodeInfo = heldNodes.Count > 0 ? string.Join(", ", heldNodes) : "(없음)";
            await SceneRuntime.LogAsync("Broker", "SlotB", "MQTT-LWT",
                $"🚨 [브로커 LWT 유언 수신] {conn.RobotId} 돌연사 즉시 감지(CONNECTIONBROKEN) → 점유 노드({nodeInfo}) 대기 해제 및 고장 격리!",
                "RECOVERED",
                $"Topic: {e.ApplicationMessage.Topic}\nTriggered By: MqttBroker LWT (Unclean TCP Disconnect)\nPayload: {json}\nAction: Node [{nodeInfo}] Lock Revoked -> FAULT_ISOLATED");

            _lwtAckWaiter?.TrySetResult(true);
        }
    }

    // 로봇에게 메시지 받았을때
    private async Task OnRobotStateReceivedAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        var json = e.ApplicationMessage.ConvertPayloadToString() ?? "";
        var state = JsonSerializer.Deserialize<Vda5050StateMessage>(json)!;

        // 토픽(vda5050/v2/agv/{robotId}/state)에서 로봇 ID 추출 후 현재 위치 기록
        var parts = e.ApplicationMessage.Topic.Split('/');
        if (parts.Length >= 4)
            _lastRobotNodes[parts[3]] = state.LastNodeId;

        string tag = state.ErrorCode switch
        {
            "REVERSE_COLLISION_RISK" or "DOOR_COLLISION_ABORT" => "DROPPED",
            "STALE_UPDATE_IGNORED" => "RECOVERED",
            _ => "OK"
        };

        await SceneRuntime.LogAsync("SlotD", "SlotB", "MQTT",
            $"STATE 수신 (lastNode: {state.LastNodeId}, updateId: {state.OrderUpdateId}, status: {state.DrivingStatus})",
            tag,
            $"Topic: {e.ApplicationMessage.Topic} (QoS 1)\nPayload:\n{json}");

        _stateAckWaiter?.TrySetResult(state);
    }
    #endregion


    public async ValueTask DisposeAsync()
    {
        if (_client.IsConnected)
            await _client.DisconnectAsync();
        _client.Dispose();
    }
}