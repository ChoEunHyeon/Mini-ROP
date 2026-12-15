# Ex002 "상위 시스템이 버그에 걸려 1초에 수백 번씩 API를 호출할 때"

> [!NOTE]
> 현장 상황: 상위 WMS나 외부 설비 연동 모듈에 무한 루프 버그가 터져서, 허용치(시뮬레이터 기준 2초당 최대 3건)를 초과하는 4건 연속 폭주 요청이 서버로 쏟아짐

---

## 1. 방어 OFF — 서버 과부하
> [!CAUTION]
> 방어 OFF: 4건의 패킷이 아무 제지 없이 코어 비즈니스 로직과 MQTT 로봇 배차 구간까지 전부 뚫고 들어감. 실제 운영 환경이라면 DB 커넥션과 메모리가 고갈되어 관제 서버 전체가 멈춤

<p align="center">
  <img src="./images/02OFF.gif" width="820" alt="방어 OFF 시연" />
</p>

---

## 2. 방어 ON — 시간별 수행량 계산, 429 반환
> [!TIP]
> 방어 ON: 요청이 실제 배차 코드(엔드포인트)에 닿기도 전에 서버 최전방 입구(미들웨어)에서 4번째 요청을 즉시 가로채 튕겨냄(Short-Circuit). 이때 그냥 거절만 하는 것이 아니라 429 상태 코드와 Retry-After: 2("2초 뒤에 다시") 헤더를 함께 내려보내고, 클라이언트는 무작정 재시도하지 않고 정확히 2초를 기다린 뒤 재전송해 안전하게 처리함.

<p align="center">
  <img src="./images/02ON.gif" width="820" alt="방어 ON 시연" />
</p>

---

### **요약:** 무거운 DB 조회나 JSON 파싱을 하기 전에 가벼운 앞단 파이프라인에서 과부하를 잘라내는 서버 보호 아키텍처와 클라이언트-서버 간 트래픽 제어 규약

---

## 다이어그램
```mermaid
%%{init: {"flowchart": {"wrappingWidth": 400, "padding": 20}}}%%
flowchart TB
    subgraph Process["MiniROP.exe"]
        direction TB

        subgraph SlotA["Slot A: 상위 WMS Client "]
            A_Node["4건 연속 전송/ <br/> 429 수신 시 Retry-After(2초) 대기 후 재전송"]
        end

        subgraph Proxy["ChaosHttpHandler"]
            P_Node["송수신 패킷 및 응답 헤더 로깅"]
        end

        subgraph SlotB["Slot B: ROP 코어 서버"]
            direction TB
            MW["[선 진입 미들웨어] <br/>2초당 최대 3건 허용<br/>초과 시  즉시 429 반환"]
            Endpoint["[코어 엔드포인트]<br/>JSON 파싱 및 AMR 배차 로직 <br/>(폭주 트래픽 도달 전 보호됨)"]

            MW -->|"1~3번째만 통과 (next)"| Endpoint


        end

        %% 상하 순서 강제 고정
        SlotA ~~~ Proxy
        Proxy ~~~ SlotB

        SlotA ==>|"1. 4건 연속 전송"| Proxy
        Proxy ==>|"2. TCP (:5000)"| SlotB
        SlotB -.->|"3. 429 (Retry-After: 2)"| Proxy
        Proxy -.->|"4. 2초 대기 후 재시도"| SlotA
    end

    style MW fill:#5b21b6,stroke:#a78bfa,stroke-width:2px,color:#ffffff
    style Endpoint fill:#1e293b,stroke:#64748b,stroke-width:1px,color:#cbd5e1
```

## Ex003 "로봇이 이미 무거운 짐을 싣고 달리고 있는데, 상단에서 무조건 취소하라고 할 때"

> [!NOTE]
> 현장 상황: 배차를 받은 AMR-01이 현장에서 이미 팔레트(PLT-990)를 상차하고 목적지로 주행 중(LOADED_MOVING, MQTT 상태 보고 완료) 
> 그런데 현장 상황을 한 박자 늦게 파악한 상위 WMS가 DELETE /api/v1/orders/ORD-5001로 작업 취소를 요청함.


---

## 1. 방어 OFF — 유령 화물 및 주행로 병목
> [!CAUTION]
> 방어 OFF: 서버가 로봇의 물리적 적재 상태를 확인하지 않고 주문을 즉시 CANCELED로 지워버림. 
> 작업 지시를 잃은 로봇은 짐을 실은 채 공장 복도 한가운데 멈춰 서고, 시스템상 주인이 사라진 유령 화물(Orphaned Cargo)과 주행로 병목이 발생함.

<p align="center">
  <img src="./images/03OFF.gif" width="820" alt="방어 OFF 시연" />
</p>

---

## 2. 방어 ON — 409 Conflict 발생, 응답본문에 해결 절차 제시
> [!TIP]
> 방어 ON: 서버 내부의 도메인 상태 머신이 현재 로봇 상태(LOADED_MOVING)와 취소 명령이 양립할 수 없음을 감지해 409 Conflict를 반환함. 
동시에 응답 본문에 해결 절차를 담아 알려주어, WMS가 강제 취소 대신 '하역 버퍼 구역으로 회송(반납)'하는 변경 절차로 안전하게 우회하도록 유도함.

<p align="center">
  <img src="./images/03ON.gif" width="820" alt="방어 ON 시연" />
</p>

---

### **요약:** 앞선 EX-002(429)이 서버 입구 미들웨어에서 막아야 하는 문제라면, EX-003(409)는 반드시 비즈니스 도메인 내부에서 설비의 물리적 상태(State Machine)와 대조해 막아야 하는 문제임을 대비시켜 보여줌. (미들웨어에서 막게 되면 DB 비교, 리소스 부하 심함)
---

## 다이어그램
```mermaid
%%{init: {"flowchart": {"wrappingWidth": 360, "padding": 20}}}%%
flowchart TB
    subgraph Process["MiniROP.exe"]
        direction TB

        subgraph SlotA["Slot A: 상위 WMS Client (Ex014Runner)"]
            A_Node["뒤늦은 DELETE 취소 요청 / 409 수신 시 하역 버퍼 회송으로 전환"]
        end

        subgraph Proxy["ChaosHttpHandler (Client 내부 파이프라인)"]
            P_Node["송수신 패킷 및 409 충돌 사유(JSON) 로깅"]
        end

        subgraph SlotB["Slot B: ROP 코어 서버 (Kestrel :5000)"]
            direction TB
            MW["[1층 정문 미들웨어] RateLimit<br/>정상 트래픽 -> 그대로 통과 (await next)"]
            Endpoint["[2층 코어 엔드포인트] DELETE /api/v1/orders/{id}"]
            StateDB[("_orderStates (도메인 상태 머신)<br/>ORD-5001 = LOADED_MOVING<br/>적재 주행 중 강제 취소 거절 (409)")]

            MW -->|"정상 통과"| Endpoint
            Endpoint <-->|"로봇 물리 상태 대조"| StateDB
        end

        subgraph SlotD["Slot D: 현장 AMR 로봇 (AMR-01)"]
            D_Node["팔레트(PLT-990) 상차 완료 및 목적지 주행 중"]
        end

        %% 상하 4계층(WMS -> Proxy -> ROP -> AMR) 순서 강제 고정
        SlotA ~~~ Proxy
        Proxy ~~~ SlotB
        SlotB ~~~ SlotD

        SlotB ==>|"1. 배차 하달 (MQTT)"| SlotD
        SlotD -.->|"2. 적재 보고 (MQTT)"| SlotB

        SlotA ==>|"3. DELETE 취소 요청"| Proxy
        Proxy ==>|"4. TCP (:5000)"| SlotB
        SlotB -.->|"5. 409 Conflict 반환"| Proxy
        Proxy -.->|"6. 회송 절차로 전환"| SlotA
    end

    style MW fill:#1e293b,stroke:#64748b,stroke-width:1px,color:#cbd5e1
    style StateDB fill:#5b21b6,stroke:#a78bfa,stroke-width:2px,color:#ffffff
```