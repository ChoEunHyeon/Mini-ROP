## 수정사항
1. 단조 시계(Monotonic Clock) 도입: 서버 간 NTP 시간 동기화 오차로 인한 공방을 줄이기 위해 PacketTrace에 UI 대기 시간이 제외된 순수 시뮬레이션 경과 시각(MonotonicMs)과 직전 스텝 대비 구간 소요 시간(Hop Δms)을 추가.
2. 다중 벤더의 R&R을 판별하기 위한 패킷 콘솔
3. 패킷 로그 ↔ 다층 빌딩 맵 실시간 시각화 연동
---
## 다이어그램
```mermaid
%%{init: {"flowchart": {"wrappingWidth": 520, "padding": 18}}}%%
flowchart TB
    subgraph Runners["시나리오 & 프로토콜 실행 계층"]
        direction LR
        SlotA["Slot A: 상위 WMS/클라이언트"]
        SlotB["Slot B: RopServer"]
        SlotC["Slot C: 빌딩 설비 계층"]
        SlotD["Slot D: AmrAgent (현장 로봇)"]
    end

    subgraph Runtime["중앙 이벤트 & 타이밍 동기화 버스 (SceneRuntime)"]
        Bus["PacketTrace 스트림 + 단조 시계 (MonotonicMs / SimElapsed)<br/>재생 모드 제어 (SlowMotion · SingleStep · Instant) & UI Dispatcher 마샬링"]
    end

    subgraph Views["3대 관제 & 감사 시각화 UI 계층 (WPF)"]
        direction LR
        MainUI["1. MainWindow"]
        RnrUI["2. RnrAuditWindow"]
        MapUI["3. SceneMapBridge → RopMapWindow"]
    end

    Runners ==>|"LogAsync() 패킷·상태 기록"| Runtime
    Runtime ==>|"Traces 바인딩"| MainUI
    Runtime ==>|"TraceAdded 구독<br/>(Hop Δms & 귀책 분류)"| RnrUI
    Runtime ==>|"패킷-애니메이션 스텝 동기화"| MapUI

    style Bus fill:#5b21b6,stroke:#a78bfa,stroke-width:2px,color:#ffffff
    style RnrUI fill:#1e293b,stroke:#10b981,stroke-width:2px,color:#e2e8f0
    style MapUI fill:#1e293b,stroke:#38bdf8,stroke-width:2px,color:#e2e8f0
```
