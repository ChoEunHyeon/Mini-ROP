## 아키텍처 구조 (v1.0) 

```mermaid
flowchart TB
    subgraph Process["MiniROP.exe (Single Process / Multi-Thread)"]
        direction TB

        subgraph SlotA["Slot A: Ex001Runner (WMS)"]
            A_Node["HttpClient (Keep-Alive) + Retry Policy (Max 2, 동일 Idempotency-Key)"]
        end

        subgraph Proxy["ChaosHttpHandler (Client 내부 장애 주입 파이프라인)"]
            direction LR
            PreLog["[전처리] Request 송신 로깅"]
            PostDrop["[후처리] DropNextResponse 발동 시<br/>201 응답 증발 및 Timeout 유발"]
            PreLog ~~~ PostDrop
        end

        subgraph SlotB["Slot B: ROP 코어 서버 (Kestrel :5000)"]
            direction TB
            Endpoint["POST /api/v1/orders"]
            IdemCache[("_idempotencyCache<br/>(ConcurrentDictionary)")]
            Dispatch["AMR 배차 확정 및 채번<br/>(ORD-5001 / AMR-01)"]

            Endpoint <-->|"Key 중복 조회"| IdemCache
            Endpoint -->|"신규 요청 시"| Dispatch
        end

        subgraph UI["ChaosRuntime & WPF UI<BR/>(싱글스텝 관제)"]
            StepUI["LogAsync() 실시간 패킷 트레이스 / TaskCompletionSource 스텝 제어"]
        end

        %% 모든 연결을 서브그래프 외곽끼리 위 -> 아래 순서로만 선언!
        %% 1) 내려가는 요청 (굵은 실선 ==>)
        SlotA ==>|"1. HTTP POST 요청"| Proxy
        Proxy ==>|"2. TCP Loopback (:5000)"| SlotB

        %% 2) 올라오는 응답 (선언 순서는 위->아래로 유지하되 역방향 화살촉 <.-- 사용)
        Proxy <.-|"3. 201 응답 반환"| SlotB
        SlotA <.-|"4. 응답 전달 / Timeout"| Proxy

        %% 3) 맨 아래 관제 UI 고정
        SlotB -.->|"실시간 로깅 & 싱글스텝 대기"| UI
    end

    style PostDrop fill:#991b1b,stroke:#f87171,stroke-width:2px,color:#ffffff
    style IdemCache fill:#065f46,stroke:#34d399,stroke-width:2px,color:#ffffff
```

## 실행 및 패킷 트레이스 검증 결과
![Day 1 실행 결과](./images/day01_trace.png)