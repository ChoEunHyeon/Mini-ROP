using MiniROP.Engine;
using System;

namespace MiniROP.Visualization;

public enum RnrDomain
{
    All,
    SlotA_UpperIt,     // 상위 기간계 (WMS/ERP/보안관제)
    Network_Infra,     // 사내망 / Wi-Fi AP / 브로커 구간
    SlotB_RopCore,     // 우리 시스템 (통합 관제 ROP)
    SlotC_Facility,    // 빌딩 설비 벤더 (EMS / 스피드게이트 / AI CCTV)
    SlotD_RobotVendor  // 로봇 하드웨어 / 제조사 RCS 벤더
}

public record RnrAuditEntry(
    int Seq,
    string Timestamp,
    long MonotonicMs,
    long DeltaMs,
    string BoundaryHop,
    RnrDomain OwnerDomain,
    string OwnerLabel,
    string VerdictTag,       // FAULT(귀책발생) | SLA_WARN(지연주의) | ROP_DEFENDED(관제방어) | NORMAL(정상)
    string IncidentSummary,
    string SlaActionGuide,
    string EvidenceReport);

public static class RnrAuditAnalyzer
{
    public static RnrAuditEntry Analyze(PacketTrace trace, long prevMonotonicMs)
    {
        long delta = Math.Max(0, trace.MonotonicMs - prevMonotonicMs);
        string hop = $"{trace.FromSlot} → {trace.ToSlot} ({trace.Protocol})";

        var (domain, ownerLabel, verdict, slaGuide) = ClassifyResponsibility(trace);

        string evidence =
            $"[R&R / SLA AUDIT EVIDENCE — SEQ #{trace.Seq}]\n" +
            $"• Wall-Clock Time   : {trace.Timestamp}\n" +
            $"• Monotonic Elapsed : +{trace.MonotonicMs} ms (Hop Δ: +{delta} ms)\n" +
            $"• Interface Hop     : {hop}\n" +
            $"• Accountable Party : {ownerLabel}\n" +
            $"• Audit Verdict     : {verdict}\n" +
            $"• PM / SLA Action   : {slaGuide}\n" +
            $"------------------------------------------------------------\n" +
            $"[RAW PROTOCOL PAYLOAD]\n{trace.RawDetail}";

        return new RnrAuditEntry(
            Seq: trace.Seq,
            Timestamp: trace.Timestamp,
            MonotonicMs: trace.MonotonicMs,
            DeltaMs: delta,
            BoundaryHop: hop,
            OwnerDomain: domain,
            OwnerLabel: ownerLabel,
            VerdictTag: verdict,
            IncidentSummary: trace.Summary,
            SlaActionGuide: slaGuide,
            EvidenceReport: evidence);
    }

    private static (RnrDomain Domain, string Label, string Verdict, string Guide) ClassifyResponsibility(PacketTrace t)
    {
        string s = t.Summary;
        string raw = t.RawDetail;

        // 1. 네트워크 / Wi-Fi 로밍 / 응답 순단 귀책 (고객사 IT 네트워크팀 소관)
        if (s.Contains("네트워크 순단 유실") || s.Contains("Wi-Fi 로밍 지연") || raw.Contains("DUP: 1"))
        {
            string v = t.StatusTag == "DROPPED" ? "FAULT" : "SLA_WARN";
            return (RnrDomain.Network_Infra, "Network / 고객사 IT망", v,
                "AP 로밍 음영구역 패킷 유실·재전송(DUP=1) 증적 → 고객사 IT 인프라팀에 무선망 품질 보강 요청 (ROP 과실 아님)");
        }

        // 2. 상위 기간계(Slot A: WMS/ERP) 귀책 (과도한 버스트 호출, 상태 무시 취소, 재시도)
        if (s.Contains("429 선제 차단") || s.Contains("429 수신"))
        {
            return (RnrDomain.SlotA_UpperIt, "Slot A (상위 WMS/ERP)", "ROP_DEFENDED",
                "상위 시스템의 SLA 쿼터 초과 버스트 호출 → ROP 최전방 429 미들웨어로 코어 보호 완료 (상위팀 호출 주기 조정 요청)");
        }
        if (s.Contains("409 상태 충돌 방어") || s.Contains("409 Conflict 감지"))
        {
            return (RnrDomain.SlotA_UpperIt, "Slot A (상위 WMS/ERP)", "ROP_DEFENDED",
                "적재 주행(LOADED_MOVING) 중 상위 시스템의 무리한 DELETE 요청 → 409 거절 및 회송 전환 유도 성공");
        }

        // 3. 빌딩 설비 벤더(Slot C: 승강기·스피드게이트·AI CCTV) 귀책 및 물리 돌발 변수
        if (t.Protocol == "AI-VISION" || s.Contains("Stale Frame 폐기"))
        {
            string v = t.Protocol == "TTL-GUARD" ? "ROP_DEFENDED" : "SLA_WARN";
            return (RnrDomain.SlotC_Facility, "Slot C (AI CCTV 벤더)", v,
                "비전 서버 GPU 큐 적체로 허용 TTL(1000ms) 초과(5200ms 지연) → CCTV 벤더 추론 지연 귀책 / ROP는 0.3m/s 서행으로 방어");
        }
        if (s.Contains("도어 충돌 사고") || s.Contains("유리 플랩 충돌 사고"))
        {
            return (RnrDomain.SlotC_Facility, "Slot C (승강기/ACS 설비)", "FAULT",
                "설비 자체 타이머/1회권 펄스와 로봇 통과 시간 불일치 충돌 → ROP-설비 간 HOLD 세션 인터락 미적용 사고");
        }
        if (s.Contains("자동 닫힘 차단") || s.Contains("급폐쇄 차단") || t.Protocol == "SECURITY-AUDIT")
        {
            return (RnrDomain.SlotC_Facility, "Slot C (승강기/ACS 설비)", "ROP_DEFENDED",
                "보행자 새치기·타이머 만료 발생했으나 HOLD 인터락으로 충돌 차단 및 보안관제실(Slot A) 감사 로그 이관 완료");
        }
        if (t.Protocol == "HUMAN-EVENT")
        {
            return (RnrDomain.SlotC_Facility, "현장 보행자 / 보안구역", "SLA_WARN",
                "현장 비인가 보행자 돌발 개입(Cut-in) 발생 → 설비 물리 충돌 억제 여부 및 IR 카운트 감사 추적");
        }

        // 4. 로봇 제조사(Slot D: AMR 온보드 하드웨어·펌웨어) 귀책
        if (s.Contains("돌연사") || t.Protocol == "MQTT-LWT")
        {
            string v = t.Protocol == "MQTT-LWT" ? "ROP_DEFENDED" : "FAULT";
            return (RnrDomain.SlotD_RobotVendor, "Slot D (로봇 HW 벤더)", v,
                "AMR 배터리 전원 단락(Unclean Disconnect) → 하드웨어 결함은 로봇 제조사 귀책 / ROP는 LWT로 고장 격리 및 우회 배차 완료");
        }
        if (s.Contains("탑승 지연"))
        {
            return (RnrDomain.SlotD_RobotVendor, "Slot D (로봇 주행/기구)", "SLA_WARN",
                "승강장 문턱(Sill) 단차로 인한 로봇 진입 감속(4.5s) → 하드웨어 주행 특성 확인 및 도어 HOLD 연동 필수 구간");
        }
        if (s.Contains("역주행 사고"))
        {
            return (RnrDomain.SlotD_RobotVendor, "Slot D (로봇 온보드 SW)", "FAULT",
                "구버전 orderUpdateId 패킷 무검증 덮어쓰기 → 로봇/어댑터 시퀀스 단조 증가 검증 누락 결함");
        }
        if (s.Contains("구버전 폐기") || t.Protocol == "LIDAR-SAFE")
        {
            return (RnrDomain.SlotD_RobotVendor, "Slot D (로봇 온보드 SW)", "ROP_DEFENDED",
                "VDA 5050 단조 증가 검증 또는 온보드 LiDAR 서행 감속으로 현장 사고 방어 완료");
        }
        if (s.Contains("비상 정지") || s.Contains("닫힌 승강장 도어 충돌 위험") || s.Contains("사각지대 급접근 사고"))
        {
            return (RnrDomain.SlotB_RopCore, "Slot B ↔ Slot D (인터락 실패)", "FAULT",
                "상위 관제(ROP)의 비동기/TTL/인터락 검증 누락으로 로봇이 위험 구간에 진입해 E-STOP 발생 → 관제 연동 로직 보완 대상");
        }
        // 4-2. 단일 차선 협로 양방향 조우 시 온보드 LiDAR 정지 vs 상위 ROP 구간 Mutex 책임 분리
        if (t.Protocol == "LIDAR-SAFETY")
        {
            return (RnrDomain.SlotD_RobotVendor, "Slot D (온보드 안전 LiDAR)", "SLA_WARN",
                "로봇 온보드 LiDAR는 충돌 직전 정상 감속·정지함(HW 결함 아님) → 원인: 상위 ROP의 단일 차선 구간 Mutex 미적용");
        }
        if (s.Contains("협로 정면 교착 발생"))
        {
            return (RnrDomain.SlotB_RopCore, "Slot B (우리 ROP 관제)", "FAULT",
                "단일 차선(CORR_W↔CORR_E) 양방향 동시 진입 허가로 정면 대치 유발 → ROP 트래픽 엔진 구간 Mutex 및 포켓 양보 로직 필수");
        }
        if (s.Contains("협로 우선순위 중재") || s.Contains("회피 안착 검증") || s.Contains("협로 진출 확인"))
        {
            return (RnrDomain.SlotB_RopCore, "Slot B (우리 ROP 관제)", "ROP_DEFENDED",
                "우선순위 기반 POCKET_1 퇴피 선행 및 ZONE_CORR_5F Mutex 잠금·해제로 양방향 정면 대치 무사고 방어 완료");
        }

        // 5. 우리 통합 관제(Slot B: ROP Core) 자체 버그(방어 OFF) vs 방어 성공(방어 ON)
        if (t.Protocol == "BUG" || s.Contains("유령 화물 고립") || s.Contains("교차로 데드락 발생"))
        {
            return (RnrDomain.SlotB_RopCore, "Slot B (우리 ROP 관제)", "FAULT",
                "방어 OFF 상태의 ROP 오케스트레이션 결함(202 오판 / TTL 미검증 / LWT 미적용 / 상태 검증 누락) → ROP 최우선 패치 대상");
        }
        if (s.Contains("멱등키 캐시 히트") || s.Contains("데드락 회피") || s.Contains("안착 검증 완료") || t.Protocol == "WEBHOOK-ACK")
        {
            return (RnrDomain.SlotB_RopCore, "Slot B (우리 ROP 관제)", "ROP_DEFENDED",
                "외부 장애/비동기 지연을 ROP 상태 머신(Idempotency / LWT 우회 / Webhook 인터락)이 무사고로 흡수·방어함");
        }

        // 6. 그 외 일반 정상 트랜잭션은 발신 주체 기준으로 매핑
        return t.FromSlot switch
        {
            "SlotA" => (RnrDomain.SlotA_UpperIt, "Slot A (상위 WMS/ERP)", "NORMAL", "상위 시스템 표준 API 요청/재시도 흐름"),
            "SlotC" => (RnrDomain.SlotC_Facility, "Slot C (빌딩 설비)", "NORMAL", "빌딩 설비 정상 상태 응답 / Webhook 콜백"),
            "SlotD" => (RnrDomain.SlotD_RobotVendor, "Slot D (현장 AMR)", "NORMAL", "VDA 5050 로봇 정상 주행 및 상태 보고"),
            "Broker" => (RnrDomain.Network_Infra, "MQTT Broker", "NORMAL", "브로커 정상 세션 이벤트"),
            _ => (RnrDomain.SlotB_RopCore, "Slot B (우리 ROP 관제)", "NORMAL", "통합 관제 표준 오케스트레이션 패킷")
        };
    }
}