
## 시나리오 배경: 네트워크 응답 증발 시 `Idempotency-Key` 기반 중복 배차 방어

물류·제조 현장의 무선 네트워크 구간에서는 **"서버는 명령을 정상 수행했으나, 클라이언트로 돌아오는 응답(ACK) 패킷만 유실되는 현상"**이 빈번하게 발생합니다. 이때 클라이언트가 단순 재전송을 수행하면 **하나의 작업 지시에 로봇 2대가 동시에 투입되는 중복 배차 사고**로 이어집니다.

아래 다이어그램은 단일 프로세스 루프백 테스트베드에서 이 장애 상황을 인위적으로 재현하고 방어하는 구조를 나타냅니다.

* **장애 재현 (`ChaosHttpHandler`):** 서버(`Kestrel`) 코드는 실제 운영 상태 그대로 유지한 채, 클라이언트 수신 직전 파이프라인에서 `201 Created` 응답만 증발시켜 현실의 네트워크 타임아웃을 그대로 연출합니다.
* **방어 처리 (`_idempotencyCache`):** 클라이언트가 타임아웃 직후 **동일한 `Idempotency-Key`로 로봇을 재호출**하더라도, 서버는 신규 채번이나 중복 배차를 실행하지 않고 캐싱된 최초 처리 영수증을 안전하게 돌려줍니다.

## 아키텍처 구조 (v1.0) 

```mermaid
flowchart TB
    subgraph Process["MiniROP.exe (Single Process / Multi-Thread)"]
        direction TB

        subgraph SlotA["HttpClient: Ex001Runner(WMS)"]
            A_Node["HttpClient <br/> 동일 멱등키 두번 재전송"]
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

        subgraph UI["ChaosRuntime & WPF UI"]
            StepUI["LogAsync() 실시간 패킷 트레이스 / TaskCompletionSource 스텝 제어"]
        end

        %% 모든 연결을 서브그래프 외곽끼리 위 -> 아래 순서로만 선언!
        %% 1) 내려가는 요청 (굵은 실선 ==>)

        Proxy -..->|"4. 응답 전달 / Timeout"| SlotA
        SlotB -..->|"3. 201 응답 반환"| Proxy
        SlotA ==>|"1. HTTP POST 요청"| Proxy
        Proxy ==>|"2. TCP Loopback (:5000)"| SlotB

        %% 2) 올라오는 응답 (선언 순서는 위->아래로 유지하되 역방향 화살촉 <.-- 사용)

        

        %% 3) 맨 아래 관제 UI 고정
        SlotB -.->|"실시간 로깅 & 싱글스텝 대기"| UI
    end

    style PostDrop fill:#991b1b,stroke:#f87171,stroke-width:2px,color:#ffffff
    style IdemCache fill:#065f46,stroke:#34d399,stroke-width:2px,color:#ffffff

```

## 실행 및 패킷 트레이스 검증 결과
![Day 1 실행 결과](./images/day01_trace.png)