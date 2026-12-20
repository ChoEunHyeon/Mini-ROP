using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using System.Text.Json;

namespace MiniROP.Engine;

// Slot C: 빌딩 사각지대(Blind Corner) 모니터링 지능형 CCTV 에이전트
public class CctvAgent : IAsyncDisposable
{
    private readonly IMqttClient _client = new MqttFactory().CreateMqttClient();

    public string CameraId { get; }
    public string VisionTopic => $"facility/v1/cctv/{CameraId}/vision";

    public CctvAgent(string cameraId)
    {
        CameraId = cameraId;
    }

    public async Task ConnectAsync()
    {
        var options = new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", MqttBroker.BrokerPort)
            .WithClientId($"{CameraId}-{Guid.NewGuid():N}")
            .Build();

        await _client.ConnectAsync(options);
    }

    // RTSP 스트림 버퍼링 및 AI 추론 서버 GPU 큐 적체로 과거 프레임 판정 결과가 뒤늦게 발행되는 현상 재현
    public async Task PublishDelayedVisionFrameAsync(
        string zoneId, string staleStatus, int frameAgeMs, int ttlLimitMs = 1000)
    {
        await SceneRuntime.LogAsync("SlotC", "SlotC", "AI-VISION",
            $"⚠️ [{CameraId} 추론 지연] GPU 큐 적체로 {frameAgeMs}ms 전 촬영 프레임('{staleStatus}') 뒤늦게 발행! (실제 현재 코너: 보행자 진입 중)",
            "WARN",
            $"CameraId: {CameraId}\nTargetZone: {zoneId}\nCapturedFrameAge: {frameAgeMs} ms ago (Stale!)\nActualPhysicalState: PEDESTRIAN_WALKING_IN_BLIND_CORNER");

        var payload = new CctvVisionMessage(CameraId, zoneId, staleStatus, frameAgeMs, ttlLimitMs);
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });

        var msg = new MqttApplicationMessageBuilder()
            .WithTopic(VisionTopic)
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