using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using System.Text.Json;

namespace MiniROP.Engine;

public class AmrAgent : IAsyncDisposable
{
    private readonly IMqttClient _client = new MqttFactory().CreateMqttClient();
    private readonly string _clientId;

    public string RobotId { get; }
    public string OrderTopic => $"vda5050/v2/agv/{RobotId}/order";
    public string StateTopic => $"vda5050/v2/agv/{RobotId}/state";
    public string ConnectionTopic => $"vda5050/v2/agv/{RobotId}/connection";

    // 로봇 온보드 메모리에 들고 있는 현재 주행 상태
    public string CurrentOrderId { get; private set; } = "";
    public int CurrentUpdateId { get; private set; } = 0;
    public string CurrentNode { get; private set; } = "N1";
    public double CurrentMaxSpeedMps { get; private set; } = 1.2;

    // 시나리오 결과 판정용 카운터
    public bool ReverseDriveIncident { get; private set; }
    public int RejectedStaleCount { get; private set; }

    // 진입 전 동작 지정 
    public Func<string, Task<bool>>? OnBeforeNodeArrivalAsync { get; set; }

    public string AbortReasonLabel { get; set; } = "설비/사각지대 충돌 위험";
    public string AbortErrorCode { get; set; } = "DOOR_COLLISION_ABORT";

    public AmrAgent(string robotId)
    {
        RobotId = robotId;
        _clientId = $"{RobotId}-{Guid.NewGuid():N}";
        _client.ApplicationMessageReceivedAsync += OnOrderReceivedAsync;
    }

    public async Task ConnectAsync(bool enableLwt = false, bool logLwtStatus = false)
    {
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", MqttBroker.BrokerPort)
            .WithClientId(_clientId);

        // 브로커 접속 시 LWT(유언장) 사전 등록
        if (enableLwt)
        {
            var willPayload = JsonSerializer.Serialize(
                new Vda5050ConnectionMessage(RobotId, "CONNECTIONBROKEN"));

            // "vda5050/v2/agv/{RobotId}/connection"에 "CONNECTIONBROKEN" 메시지(페이로드) QOS1로 등록
            // 루프백 단일 프로세스에서는 동작안함
            //builder.WithWillTopic(ConnectionTopic)
            //       .WithWillPayload(willPayload)
            //       .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce);

            MqttBroker.RegisterWill(_clientId, ConnectionTopic, willPayload);
        }

        await _client.ConnectAsync(builder.Build());
        await _client.SubscribeAsync(OrderTopic, MqttQualityOfServiceLevel.AtLeastOnce);

        if (logLwtStatus)
        {
            if (enableLwt)
            {
                await SceneRuntime.LogAsync("SlotD", "Broker", "MQTT-CONNECT",
                    $"[{RobotId} 접속] 브로커에 LWT 유언장(CONNECTIONBROKEN) 사전 등록 완료",
                    "OK",
                    $"Topic: {ConnectionTopic}\nWill QoS: 1 (AtLeastOnce)\nWill Payload: {{\"RobotId\":\"{RobotId}\",\"ConnectionState\":\"CONNECTIONBROKEN\"}}");
            }
            else
            {
                await SceneRuntime.LogAsync("SlotD", "Broker", "MQTT-CONNECT",
                    $"[{RobotId} 접속] LWT(유언장) 미설정 상태로 브로커 연결",
                    "WARN",
                    "Will Message: (None) → 로봇 돌연사 시 브로커가 ROP에 알림을 보내지 않음");
            }
        }
    }

    // 배터리 단락 돌연사 재현 (정상 유언장 해제 없이 연결이 끊겨 브로커 LWT가 즉시 발동됨)
    public async Task SimulatePowerLossAsync()
    {
        await SceneRuntime.LogAsync("SlotD", "SlotD", "HARDWARE",
            $"⚡ [{RobotId} 돌연사] 교차로({CurrentNode}) 위에서 배터리 전원 단락! (TCP 소켓 비정상 끊김)",
            "DROPPED",
            $"RobotId: {RobotId}\nOccupiedNode: {CurrentNode}\nSocket Action: Abrupt Close without Clean Disconnect");

        if (_client.IsConnected)
            await _client.DisconnectAsync();

        // 실제 현장에서는 전원/네트워크 단절로 Keep-Alive가 끊길 때 브로커가 자동 발송하지만,
        // 단일 프로세스 시뮬레이터에서는 물리적 단절 재현이 어렵고 DisconnectAsync()는 정상 종료로 처리되므로
        // LWT 발행을 명시적으로 트리거함
        await MqttBroker.TriggerLwtAsync(_clientId); 
    }


    private async Task OnOrderReceivedAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        var json = e.ApplicationMessage.ConvertPayloadToString() ?? "";
        var order = JsonSerializer.Deserialize<Vda5050OrderMessage>(json)!;

        // 1. [방어 ON] 동일 OrderId에서 이미 처리한 번호 이하(<=)가 들어오면 즉시 폐기
        if (SceneRuntime.DefenseEnabled && order.OrderId == CurrentOrderId && order.OrderUpdateId <= CurrentUpdateId)
        {
            RejectedStaleCount++;
            await SceneRuntime.LogAsync("SlotD", "SlotD", "VDA5050",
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

            await SceneRuntime.LogAsync("SlotD", "SlotD", "VDA5050",
                $"⚠️ [{RobotId} 역주행 사고] 구버전(updateId:{order.OrderUpdateId}) 무검증 덮어쓰기 → {prevNode}에서 {CurrentNode}로 급제동·역주행!",
                "DROPPED",
                $"Overwrite Bug!\nRobot was at {prevNode}, forced back to [{string.Join(" → ", order.BaseNodes)}]");

            await ReportStateAsync($"REVERSE_JERK_TO_{CurrentNode}", "REVERSE_COLLISION_RISK");
            return;
        }

        // 목적지 노드 진입 직전 문턱 단차 지연 및 설비 충돌 여부 검사
        string targetNode = order.BaseNodes[^1];
        // 목적지까지 각 경유 간선(Hop)별로 진입 전 문턱·설비·협로 충돌 여부 검사
        CurrentMaxSpeedMps = order.MaxSpeedMps;

        // 로봇이 실제 하나하나 노드를 움직이는 것처럼 가정함
        if (OnBeforeNodeArrivalAsync != null)
        {
            int startIdx = order.BaseNodes.Length >= 2 ? 1 : 0; // 목적지 노드만 들어오는것 대비 방어 코드
            for (int i = startIdx; i < order.BaseNodes.Length; i++)
            {
                if (i > 0)
                    CurrentNode = order.BaseNodes[i - 1]; // 직전 출발 노드 위치 기록

                string hopTarget = order.BaseNodes[i];
                bool canArrive = await OnBeforeNodeArrivalAsync(hopTarget);
                if (!canArrive)
                {
                    CurrentOrderId = order.OrderId;
                    CurrentUpdateId = order.OrderUpdateId;

                    await SceneRuntime.LogAsync("SlotD", "SlotD", "VDA5050",
                        $"🚨 [{RobotId} 비상 정지] {AbortReasonLabel} 감지로 경계선 급정지(E-STOP) — {hopTarget} 진입 실패!",
                        "DROPPED",
                        $"OrderId: {CurrentOrderId}\nStoppedAt: {CurrentNode}\nSpeedAtEntry: {CurrentMaxSpeedMps:0.0} m/s\nFailedTarget: {hopTarget}");

                    await ReportStateAsync("E_STOP_THRESHOLD_JAM", AbortErrorCode);
                    return;
                }
            }
        }

        // 3. 정상 신규 오더 또는 주행 구간(Base) 연장
        CurrentOrderId = order.OrderId;
        CurrentUpdateId = order.OrderUpdateId;
        CurrentNode = order.BaseNodes[^1];

        string driveStatus = CurrentMaxSpeedMps < 1.0
            ? $"MOVING_CREEP_{CurrentMaxSpeedMps:0.0}MPS"
            : "MOVING_NORMAL";

        await SceneRuntime.LogAsync("SlotD", "SlotD", "VDA5050",
            $"[{RobotId} 주행 갱신] updateId: {CurrentUpdateId} ({CurrentMaxSpeedMps:0.0}m/s) → [{string.Join(" → ", order.BaseNodes)}] 이동 완료",
            "OK",
            $"Active OrderId: {CurrentOrderId}\nOrderUpdateId: {CurrentUpdateId}\nMaxSpeedMps: {CurrentMaxSpeedMps:0.0} m/s\nReached Node: {CurrentNode}");

        await ReportStateAsync(driveStatus);
    }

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
        MqttBroker.ClearWill(_clientId); // 정상 종료 시에는 브로커 유언장 폐기

        if (_client.IsConnected)
            await _client.DisconnectAsync();
        _client.Dispose();
    }
}