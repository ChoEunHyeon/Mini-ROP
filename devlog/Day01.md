# Ex001 "서버는 이미 로봇을 출발시켰는데, 돌아오는 대답만 끊겼을 때"

> [!NOTE]
> **현장 상황:** 상위 WMS가 팔레트(`PLT-772`) 이송을 요청하고 ROP 서버는 `AMR-01` 배차를 완료했으나, 무선 네트워크 순단으로 **`201 Created` 응답만 중간에 증발**하여 WMS가 재전송(`Retry`)을 수행합니다.

---

## 1. 방어 OFF — 중복 배차 사고 발생
> [!CAUTION]
> 서버가 재전송된 패킷을 새로운 주문으로 착각해 **`AMR-02`를 추가로 배차**합니다. 현장에서는 팔레트 하나를 두고 로봇 2대가 몰려와 동선이 꼬이는 중복 배차 사고로 이어집니다.

<p align="center">
  <img src="./images/01OFF.gif" width="820" alt="방어 OFF 시연" />
</p>

---

## 2. 방어 ON — `Idempotency-Key` 캐시 히트 방어
> [!TIP]
> 클라이언트가 재전송 시 최초 요청과 동일한 **`Idempotency-Key` 헤더**를 유지합니다. 서버는 `_idempotencyCache`에서 이미 처리된 키임을 확인하고, 새 로봇을 부르지 않은 채 **1차 배차 결과(`ORD-5001 / AMR-01`)만 안전하게 재반환**합니다.

<p align="center">
  <img src="./images/01ON.gif" width="820" alt="방어 ON 시연" />
</p>

---

### **설계 의도:** 원래 호출할 때마다 데이터가 새로 생성되는 비멱등 메서드(`POST`)에 멱등성(Idempotency)을 부여하는 표준 인터페이스 설계 패턴입니다.

---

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
