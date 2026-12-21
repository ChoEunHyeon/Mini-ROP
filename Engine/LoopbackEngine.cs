namespace MiniROP.Engine;

public enum ReplayMode
{
    SlowMotion, // 0.8초 간격으로 한 줄씩 자동 재생
    SingleStep, // [다음 패킷 ▶] 버튼을 누를 때마다 1단계씩 진행
    Instant     // 지연 없이 즉시 실행
}
public record PacketTrace(
    int Seq,
    string Timestamp,
    string FromSlot,
    string ToSlot,
    string Protocol,
    string Summary,
    string StatusTag,
    string RawDetail,
    long MonotonicMs = 0); //NTP 시간 역행 영향을 받지 않는 단조 시계 경과값(ms)

public record OrderRequest(string ItemId, string From, string To);
public record OrderResponse(string OrderId, string AssignedRobot, string Status);
