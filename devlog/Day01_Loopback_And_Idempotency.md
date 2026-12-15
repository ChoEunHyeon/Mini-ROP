## 아키텍처 구조 (v1.0) 

```mermaid
flowchart TB
    subgraph Process["MiniROP.exe (Single Process / Multi-Thread)"]
        direction TB

        subgraph SlotA["Slot A: 상위 WMS (Ex001Runner)"]
            direction LR
            Client["HttpClient (Keep-Alive)<br/>Timeout = Infinite"]
            Retry["Retry Policy (Max 2)<br/>동일 Idempotency-Key 유지"]
            Client --- Retry
        end

        subgraph Proxy["장애 주입 프록시 (ChaosHttpHandler - Client 내부)"]
            direction LR
            PreLog["1. 전처리 (Request)<br/>송신 패킷 로깅"]
            PostDrop["4. 후처리 (Response)<br/>DropNextResponse 발동 시<br/>201 증발 & Timeout 유발"]
        end

        subgraph SlotB["Slot B: ROP 코어 서버 (Kestrel :5000)"]
            direction TB
            Endpoint["POST /api/v1/orders"]
            IdemCache[("_idempotencyCache<br/>(ConcurrentDictionary)")]
            Dispatch["AMR 배차 확정 및 채번<br/>(ORD-5001 / AMR-01)"]

            Endpoint <-->|"Key 중복 조회"| IdemCache
            Endpoint -->|"신규 요청 시"| Dispatch
        end

        subgraph UI["싱글스텝 관제 엔진 (ChaosRuntime + WPF UI)"]
            direction LR
            Traces["ObservableCollection&lt;PacketTrace&gt;<br/>(실시간 패킷 트레이스)"]
            StepGate["TaskCompletionSource (_stepQueue)<br/>[다음 패킷 ▶] 비동기 인터락"]
            Traces --- StepGate
        end

        %% 실제 왕복(Round-Trip) 패킷 경로
        SlotA ==>|"HTTP POST 호출"| PreLog
        PreLog ==>|"2. TCP Loopback 요청 (:5000)"| Endpoint
        Endpoint ==>|"3. 201 Created 응답 반환"| PostDrop
        PostDrop -.->|"정상 시 응답 전달 / 장애 시 Timeout 예외"| SlotA

        SlotA & Proxy & SlotB -.->|"await LogAsync() 일시정지"| UI
    end

    style IdemCache fill:#004d40,stroke:#26a69a,stroke-width:2px,color:#ffffff
    style PostDrop fill:#7f1d1d,stroke:#ef5350,stroke-width:2px,color:#ffffff
```

## 실행 및 패킷 트레이스 검증 결과
![Day 1 실행 결과](./images/day01_trace.png)