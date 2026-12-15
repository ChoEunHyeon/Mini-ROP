## 시나리오 설명: "응답이 씹혔을 때" 로봇 중복 배차 막기

> **한 줄 요약:** 로봇 호출 응답이 네트워크 문제로 유실되어 클라이언트가 **똑같은 멱등키(`Idempotency-Key`)로 다시 요청**하더라도, 서버가 로봇을 2대 부르지 않고 **기존 배차 결과를 안전하게 돌려주는 과정**입니다.

1. **사전 세팅 (`DropNextResponse = ON`):**
   테스트를 시작할 때 장애 주입 프록시(`ChaosHttpHandler`)의 **`DropNextResponse`(다음 응답 버리기) 스위치가 켜진 상태(ON)**로 출발합니다. 이 스위치는 **1회용 함정**이라 응답을 딱 한 번만 삼키고 나면 자동으로 꺼집니다(`OFF`).
2. **1차 호출 — 서버는 배차 완료, 응답만 증발 (`ON ➔ OFF`):**
   * 상위 시스템(WMS)이 로봇을 호출하면, 서버(ROP)는 정상적으로 로봇(`AMR-01`)을 배차하고 영수증(`ORD-5001`)을 `_idempotencyCache`에 저장한 뒤 `201 Created` 응답을 돌려보냅니다.
   * 하지만 돌아오는 길에 켜져 있던 **`DropNextResponse` 함정이 작동해 `201` 응답을 버리고 스위치는 자동으로 꺼집니다(`OFF`).**
   * 응답을 못 받은 WMS는 **Timeout 에러**를 겪게 됩니다.
3. **2차 재호출 — 함정은 꺼졌고, 서버는 중복 배차 차단 (`OFF` 유지):**
   * 배차가 됐는지 알 길이 없는 WMS는 **1차 때와 똑같은 `Idempotency-Key`를 들고 다시 호출(Retry)**합니다.
   * 서버는 `_idempotencyCache`를 확인해 **아까 이미 배차 끝난 요청**라고 판단하고, **새 로봇을 중복 배차하지 않은 채** 아까 저장해 둔 `ORD-5001 / AMR-01` 응답을 그대로 다시 꺼내 줍니다.
   * 이번에는 `DropNextResponse` 스위치가 **꺼져 있으므로(`OFF`)**, 응답이 증발하지 않고 WMS까지 무사히 도착해 상황이 종료됩니다.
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