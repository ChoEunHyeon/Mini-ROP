using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using MQTTnet.Server;
using System.Collections.Concurrent;
using System.Net;

namespace MiniROP.Engine;

public record Vda5050OrderMessage(
    string OrderId,
    int OrderUpdateId,
    string[] BaseNodes,
    bool IsSimulatedDelayedDup = false,
    double MaxSpeedMps = 1.2);

public record Vda5050StateMessage(
    string OrderId,
    int OrderUpdateId,
    string LastNodeId,
    string DrivingStatus,
    string? ErrorCode = null);

public record Ex004Result(bool ReverseDriveIncident, int RejectedStaleCount);

// 연결 수립 메시지
public record Vda5050ConnectionMessage(string RobotId, string ConnectionState);
public record Ex005Result(bool DeadlockOccurred, int LwtDetectedCount, bool ReroutedViaBypass);

public record ElevatorCommandMessage(string ElevatorId, string Command, string TargetFloor);
public record ElevatorStateMessage(string ElevatorId, string CurrentFloor, string DoorState, bool IsHoldLocked, string? ErrorCode = null);
public record Ex006Result(bool DoorCollisionIncident, int AutoClosePreventedCount, bool ReachedTargetFloor);

public record SpeedGateCommandMessage(string GateId, string Command, string SessionRobotId);
public record SpeedGateStateMessage(string GateId, string FlapState, bool IsRobotSessionHold, int IrPassCount, string? ErrorCode = null);
public record Ex008Result(bool FlapCollisionIncident, int AutoSlamPreventedCount, bool TailgatingAlertRaised);

public record CctvVisionMessage(string CameraId, string ZoneId, string ZoneStatus, int FrameAgeMs, int TtlLimitMs);
public record Ex009Result(bool BlindCornerIncident, int StaleFrameRejectedCount, bool FailSafeCreepApplied);

// 단일 경로 우선순위 지정
public record CorridorParticipant(
    string RobotId,
    string OrderId,
    int Priority,
    string LoadStatus,
    string EntryNode,
    string[] TargetPath,
    string? PocketNode = null);

public record Ex010Result(bool HeadOnDeadlockOccurred, int PocketYieldCount, bool BothReachedDestination);


public class MqttBroker
{
    public const int BrokerPort = 21883; 
    private MqttServer? _mqttServer;

    // 로컬 환경에서 LWT가 정상적으로 동작하지 않음
    // 원인은 MQTTnet 내장 브로커가 로컬 루프백(127.0.0.1) 환경에서 소켓 단절을 감지할 때
    // 내부 Keep-Alive 대기 주기나 세션 정리 타이밍에 걸려 자체 LWT 발송이 즉시 트리거되지 않는 특성 때문.

    // 브로커가 클라이언트별로 맡아두는 LWT 유언장 보관 테이블 및 대리 발행용 내부 클라이언트
    private static readonly ConcurrentDictionary<string, (string Topic, string Payload)> _willTable = new();
    private static IMqttClient? _brokerPublisher;

    #region LWT 기능 구현

    // 1. 로봇 CONNECT 시 유언장 보관
    public static void RegisterWill(string clientId, string topic, string payload)
        => _willTable[clientId] = (topic, payload);

    // 2. 로봇 정상 DISCONNECT 시 유언장 폐기
    public static void ClearWill(string clientId)
        => _willTable.TryRemove(clientId, out _);

    // 3. 로봇 비정상 단절(돌연사) 시 브로커가 맡아둔 유언장을 실제 MQTT 토픽으로 즉시 발행
    public static async Task TriggerLwtAsync(string clientId)
    {
        if (!_willTable.TryRemove(clientId, out var will)) return;
        if (_brokerPublisher is not { IsConnected: true }) return;

        var msg = new MqttApplicationMessageBuilder()
            .WithTopic(will.Topic)
            .WithPayload(will.Payload)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build();

        await _brokerPublisher.PublishAsync(msg);
    }

    #endregion

    public async Task StartAsync()
    {
        if (_mqttServer is { IsStarted: true }) return;

        var options = new MqttServerOptionsBuilder()
            .WithDefaultEndpoint()
            .WithDefaultEndpointBoundIPAddress(IPAddress.Loopback) // IPv4 127.0.0.1 고정
            .WithDefaultEndpointBoundIPV6Address(IPAddress.None)   // IPv6 이중 바인딩 충돌 방지
            .WithDefaultEndpointPort(BrokerPort)
            .Build();

        _mqttServer = new MqttFactory().CreateMqttServer(options);
        await _mqttServer.StartAsync();

        //  브로커가 메시지를 먼저 보내는 척 하기 위함 (단일 프로세스에서의 LWT 전달을 흉내내기 위함)
        _brokerPublisher = new MqttFactory().CreateMqttClient();
        var pubOptions = new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", BrokerPort)
            .WithClientId($"Broker-LWT-Dispatcher-{Guid.NewGuid():N}")
            .Build();

        await _brokerPublisher.ConnectAsync(pubOptions);
    }

    public async Task StopAsync()
    {
        _willTable.Clear();

        if (_brokerPublisher != null)
        {
            if (_brokerPublisher.IsConnected)
                await _brokerPublisher.DisconnectAsync();
            _brokerPublisher.Dispose();
        }

        if (_mqttServer != null)
            await _mqttServer.StopAsync();
    }
}