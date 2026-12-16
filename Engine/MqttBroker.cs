using MQTTnet;
using MQTTnet.Server;
using System.Net;

namespace MiniROP.Engine;

public record Vda5050OrderMessage(
    string OrderId,
    int OrderUpdateId,
    string[] BaseNodes,
    bool IsSimulatedDelayedDup = false);

public record Vda5050StateMessage(
    string OrderId,
    int OrderUpdateId,
    string LastNodeId,
    string DrivingStatus,
    string? ErrorCode = null);

public record Ex004Result(bool ReverseDriveIncident, int RejectedStaleCount);


public class MqttBroker
{
    public const int BrokerPort = 21883; 
    private MqttServer? _mqttServer;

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
    }

    public async Task StopAsync()
    {
        if (_mqttServer != null)
            await _mqttServer.StopAsync();
    }
}