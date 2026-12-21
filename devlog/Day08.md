1. 단조 시계(Monotonic Clock) 도입: 서버 간 NTP 시간 동기화 오차로 인한 공방을 줄이기 위해 PacketTrace에 UI 대기 시간이 제외된 순수 시뮬레이션 경과 시각(MonotonicMs)과 직전 스텝 대비 구간 소요 시간(Hop Δms)을 추가.
2. 다중 벤더의 R&R을 판별하기 위한 패킷 콘솔
3. 패킷 로그 ↔ 다층 빌딩 맵 실시간 시각화 연동

## 다이어그램
```mermaid
%%{init: {"flowchart": {"wrappingWidth": 520, "padding": 18}}}%%
flowchart TB
    subgraph Runners["시나리오 & 프로토콜 실행 계층 (EX-001 ~ EX-009)"]
        direction LR
        SlotA["Slot A: 상위 WMS/클라이언트<br/>REST 배차·취소·폭주·재전송"]
        SlotB["Slot B: RopServer (:5000) & RopMqtt<br/>멱등키 · 429 · 409 · LWT 우회<br/>설비 HOLD 인터락 · CCTV TTL 검증"]
        SlotC["Slot C: 빌딩 설비 계층<br/>EmsServer(:5002) · ElevatorLegacy<br/>SpeedGateAgent · CctvAgent"]
        SlotD["Slot D: AmrAgent (현장 로봇)<br/>VDA 5050 orderUpdateId 검증<br/>Creep 서행(0.3m/s) · LWT 유언"]
    end

    subgraph Runtime["중앙 이벤트 & 타이밍 동기화 버스 (SceneRuntime)"]
        Bus["PacketTrace 스트림 + 단조 시계 (MonotonicMs / SimElapsed)<br/>재생 모드 제어 (SlowMotion · SingleStep · Instant) & UI Dispatcher 마샬링"]
    end

    subgraph Views["3대 관제 & 감사 시각화 UI 계층 (WPF)"]
        direction LR
        MainUI["1. MainWindow<br/>패킷 시퀀스 카드 &<br/>Raw 헤더/페이로드 인스펙터"]
        RnrUI["2. RnrAuditWindow (신규)<br/>RnrAuditAnalyzer 기반 5대 주체<br/>귀책(FAULT) vs 관제방어(SLA) 감사"]
        MapUI["3. SceneMapBridge → RopMapWindow (신규 연동)<br/>8F~1F 수직 승강 샤프트 · 1F/5F 층 자동 전환<br/>보행자 새치기 및 경계선 부분 이동(E-STOP) 재현"]
    end

    Runners ==>|"LogAsync() 패킷·상태 기록"| Runtime
    Runtime ==>|"Traces 바인딩"| MainUI
    Runtime ==>|"TraceAdded 구독<br/>(Hop Δms & 귀책 분류)"| RnrUI
    Runtime ==>|"TraceHookAsync 비동기 훅<br/>(패킷-애니메이션 스텝 동기화)"| MapUI

    style Bus fill:#5b21b6,stroke:#a78bfa,stroke-width:2px,color:#ffffff
    style RnrUI fill:#1e293b,stroke:#10b981,stroke-width:2px,color:#e2e8f0
    style MapUI fill:#1e293b,stroke:#38bdf8,stroke-width:2px,color:#e2e8f0
```
