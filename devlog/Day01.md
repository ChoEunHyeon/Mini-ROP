## 시나리오 설명: 서버는 이미 로봇을 출발시켰는데, 돌아오는 대답만 끊겼을 때

현장 상황: 상위 WMS가 팔레트(PLT-772) 이송을 요청했고 ROP 서버는 AMR-01 배차를 완료함. 
하지만 무선 네트워크 순단으로 서버가 보낸 201 Created 응답만 중간에 증발해, WMS는 타임아웃 에러를 겪고 요청을 다시 보냄(Retry).

방어 OFF: 서버가 재전송된 패킷을 새로운 주문으로 착각해 AMR-02를 추가로 배차함. 
현장에서는 팔레트 하나를 두고 로봇 2대가 몰려와 동선이 꼬이는 중복 배차 사고가 나게 됨.

![OFF](./images/01OFF.gif)

방어 ON: 클라이언트가 재전송할 때 처음과 똑같은 영수증 번호(Idempotency-Key)를 헤더에 달아 보냄. 
서버는 _idempotencyCache에서 이미 처리된 번호임을 확인하고, 새 로봇을 부르지 않은 채 1차 때 배차해 둔 ORD-5001 / AMR-01 결과만 그대로 다시 알려줌.

![OFF](./images/01ON.gif)

설계 의도: 원래 호출할 때마다 데이터가 새로 생성되는 비멱등 메서드(POST)에 멱등성(몇 번을 중복 호출해도 결과 상태가 동일함)을 부여하는 표준 인터페이스 패턴


## 다이어그램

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