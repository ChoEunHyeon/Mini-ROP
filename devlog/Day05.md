# Ex006 "로봇이 엘리베이터 문턱에서 진입이 지연되는 동안 도어 자동 닫힘 타이머가 만료되었을 때"

> [!NOTE]
> 현장 상황: 1층에서 5층으로 이동하려는 로봇(`AMR-01`)이 빌딩 구형 엘리베이터(`EV-01`)에 탑승을 시도함. 승강장 문턱(Sill) 단차 감속으로 인해 로봇이 케이지 내부(`N3_CABIN`)로 진입하는 데 `4.5초`가 소요되지만, 승강기의 일반 승객용 도어는 열림 후 `3.0초`가 지나면 자체 타이머에 의해 자동으로 닫히도록 설정되어 있음

---

## 1. 방어 OFF — 일괄 진입 지시 및 승객용 자동 닫힘 타이머로 인한 도어 끼임 사고
> [!CAUTION]
> 방어 OFF: 관제 서버(ROP)가 승강기에 일반 열림(`OPEN_AUTO_CLOSE`) 명령만 내리고, 대기점 분할 없이 케이지 내부까지의 경로(`N1_1F→N2_WAIT→N3_CABIN`)를 한 번에 하달함. 로봇이 문턱 위에서 단차 감속(`4.5초`)으로 지연되는 도중 승강기의 `3.0초` 자동 닫힘 타이머가 먼저 만료되면서 문턱을 통과 중이던 로봇과 도어가 충돌하고 비상 정지(`E-STOP`) 사고 발생

<p align="center">
  <img src="./images/06OFF.gif" width="820" alt="방어 OFF 시연" />
</p>

---

## 2. 방어 ON — VDA 5050 대기점 분할 주행 및 승강기 상시 개방(`HOLD_OPEN`) 3자 인터락
> [!TIP]
> 방어 ON: 관제 서버가 로봇을 먼저 승강장 대기선(`N2_WAIT`)까지만 1차 주행(`updateId: 1`)시킨 뒤, 승강기로부터 상시 개방 잠금(`HOLD_OPEN`) 완료 상태를 확인하고 나서야 내부 진입 구간(`N2_WAIT→N3_CABIN`, `updateId: 2`)을 연장함. 탑승 중 `3.0초` 타이머가 경과하더라도 `HOLD_OPEN` 잠금이 자동 닫힘을 차단하며, 로봇의 VDA 5050 상태 보고에서 내부 안착(`lastNodeId == N3_CABIN`)이 검증된 뒤에야 잠금을 해제(`RELEASE_AND_MOVE`)하고 5층으로 안전하게 출발시킴

<p align="center">
  <img src="./images/06ON.gif" width="820" alt="방어 ON 시연" />
</p>

---
### 실제 현장과 다른 점: 기축 빌딩 승강기 제어반의 하위 통신(Modbus/접점 I/O)을 변환하는 Edge 설비 어댑터를 `ElevatorLegacy`로 추상화했으며,<br/>실시간 물리 타이머 경쟁 대신 `OnBeforeNodeArrivalAsync` 훅에서 `SimulateAutoCloseTimerTickAsync()`를 호출해 문턱 통과 중 3초 타이머가 만료되는 순간을 재현함
---

### **요약:** 승객 기준으로 설계된 빌딩 설비의 자체 타이머와 로봇의 물리적 주행 지연 사이의 불일치를 VDA 5050 구간 분할(Base 연장)과 설비 도어 잠금(`HOLD_OPEN`)·안착 검증 인터락으로 동기화하는 3자 오케스트레이션 아키텍처

---

## 다이어그램
```mermaid
%%{init: {"flowchart": {"wrappingWidth": 500, "padding": 20}}}%%
flowchart TB
    subgraph Process["MiniROP.exe"]
        direction TB

        subgraph SlotB["Slot B: RopServer (RopMqtt)"]
            direction TB
            Guard["[3자 설비 인터락 제어기]<br/>1. 로봇 N2_WAIT 대기선 분할 이동 지시<br/>2. 승강기 HOLD_OPEN 잠금 응답 확인 후 진입 연장"]
            Verify["[내부 안착 검증기]<br/>로봇 state(lastNode == N3_CABIN) 확인 후<br/>RELEASE_AND_MOVE(5F) 출발 하달"]

            Guard -->|"탑승 완료 state 확인"| Verify
        end

        subgraph Broker["MqttBroker (TCP :21883)"]
            M_Node["내장 MQTT 이벤트 버스<br/>vda5050/v2/agv/+ 및 facility/v1/elevator/+ 중계"]
        end

        subgraph BottomSlots["현장 설비 & 로봇 계층"]
            direction LR
            SlotC["Slot C: ElevatorLegacy (EV-01)<br/>설비 연동 어댑터<br/>HOLD_OPEN 잠금 시 3초 자동 닫힘 차단"]
            SlotD["Slot D: AmrAgent (AMR-01)<br/>1차: N1_1F → N2_WAIT 대기<br/>2차: 문턱 감속(4.5초) 거쳐 N3_CABIN 안착"]
        end

        %% 상하 순서 강제 고정
        SlotB ~~~ Broker
        Broker ~~~ BottomSlots

        SlotB ==>|"1. 대기점 이동(updateId:1) &<br/>승강기 HOLD_OPEN 발행"| Broker
        Broker ==>|"2. 도어 상시 개방 잠금"| SlotC
        SlotC -.->|"3. HELD_OPEN_LOCKED 보고"| Broker
        Broker ==>|"4. 내부 진입 연장(updateId:2)<br/>& N3_CABIN 안착 검증 후 5F 이동"| SlotD
    end

    style Guard fill:#5b21b6,stroke:#a78bfa,stroke-width:2px,color:#ffffff
    style Verify fill:#1e293b,stroke:#64748b,stroke-width:1px,color:#cbd5e1
```

# Ex007 "신축 빌딩 승강기 서버(EMS)의 비동기 호출 응답(202 Accepted)을 도착 완료로 오판했을 때"

> [!NOTE]
> 현장 상황: 신축 스마트빌딩의 승강기 제조사 연동 서버(`EmsServer`, `HTTP :5002`)는 MQTT가 아닌 REST API와 Webhook 인터페이스를 제공함. 현재 승강기(`EV-01`)가 `8F`에 멈춰 있는 상태에서 관제 서버(`RopServer`, `HTTP :5000`)가 `1F` 호출 API를 요청하면, 승강기가 물리적으로 이동하는 시간이 걸리므로 EMS는 작업 접수 의미인 `HTTP 202 Accepted`를 먼저 반환함

---

## 1. 방어 OFF — `HTTP 202 Accepted` 비동기 상태 오판 및 닫힌 승강장 도어 조기 진입
> [!CAUTION]
> 방어 OFF: 관제 서버가 `202 Accepted`(2xx 성공 코드) 응답을 승강기 도착 및 도어 개방 완료(`200 OK`)로 오인하여, 도착 Webhook이 오기도 전에 로봇(`AMR-01`)에게 케이지 내부 진입 명령(`N1_1F→N2_WAIT→N3_CABIN`)을 즉시 발행함. 승강기는 아직 `8F`에서 내려오는 중이라 `1F` 승강장 도어가 닫혀 있으며, 로봇이 닫힌 도어 앞에서 충돌 위험을 감지하고 급정지함

<p align="center">
  <img src="./images/07OFF.gif" width="820" alt="방어 OFF 시연" />
</p>

---

## 2. 방어 ON — 비동기 대기(`N2_WAIT` 홀딩) 및 EMS 도착 Webhook 수신 기반 하이브리드 제어
> [!TIP]
> 방어 ON: 관제 서버가 로봇을 `1F` 승강장 대기선(`N2_WAIT`)까지만 이동시켜 홀딩한 뒤, EMS(`:5002`)에 `1F` 호출 및 도어 고정 요청과 함께 콜백 주소(`/api/v1/webhooks/elevator`)를 등록함. `202 Accepted` 수신 시 상시 폴링(Polling) 없이 비동기 대기 상태를 유지하다가, 승강기 `1F` 도착 및 도어 개방(`HELD_OPEN`) Webhook이 수신된 직후 VDA 5050 주행 구간을 케이지 내부(`N3_CABIN`)로 연장해 무사고 탑승 및 `5F` 이송을 완료함

<p align="center">
  <img src="./images/07ON.gif" width="820" alt="방어 ON 시연" />
</p>

---
### 실제 현장과 다른 점: 실제 층간 물리 이동 대기 시간 대신 `CompleteTravelAndFireWebhookAsync()`로 층 도착 시점을 제어하여<br/>별도 포트에 구동된 `EmsServer(:5002)`가 `RopServer(:5000)`의 엔드포인트로 실제 역방향 HTTP POST Webhook을 발송하도록 구현함
---

### **요약:** 제조사 고유 REST 규격(`Slot C`)과 로봇 표준 MQTT 규격(`Slot D`)이 혼재된 신축 빌딩 환경에서, 장기 실행 물리 작업의 `HTTP 202` 비동기 생명주기와 `Webhook` 이벤트 콜백을 VDA 5050 주행 명령으로 중계하는 이기종 프로토콜 오케스트레이션 아키텍처

---

## 다이어그램
```mermaid
%%{init: {"flowchart": {"wrappingWidth": 500, "padding": 20}}}%%
flowchart TB
    subgraph Process["MiniROP.exe"]
        direction TB

        subgraph SlotC["Slot C: EmsServer (HTTP :5002)"]
            C_Node["신축 빌딩 승강기 제조사 EMS 서버 (MQTT 미사용)<br/>1. 호출 접수 시 HTTP 202 Accepted 즉시 반환<br/>2. 층 이동(8F→1F) 및 도어 고정 완료 시 Webhook 발송"]
        end

        subgraph SlotB["Slot B: RopServer (HTTP :5000 + RopMqtt)"]
            direction TB
            Guard["[비동기 상태 머신 & Webhook 수신기]<br/>202 수신 시 로봇을 N2_WAIT에 홀딩<br/>POST /api/v1/webhooks/elevator 수신 시 탑승 허가"]
            Bridge["[이기종 프로토콜 브릿지]<br/>설비(REST/Webhook) 이벤트를<br/>로봇(MQTT VDA 5050) 주행 명령으로 변환"]

            Guard -->|"ELEVATOR_ARRIVED 검증"| Bridge
        end

        subgraph Broker["MqttBroker (TCP :21883)"]
            M_Node["내장 MQTT 브로커<br/>vda5050/v2/agv/AMR-01/order & state 중계"]
        end

        subgraph SlotD["Slot D: AmrAgent (AMR-01)"]
            D_Node["1차: N2_WAIT 승강장 대기선 홀딩<br/>2차: Webhook 확인 후 N3_CABIN 내부 탑승 완료"]
        end

        %% 상하 순서 강제 고정
        SlotC ~~~ SlotB
        SlotB ~~~ Broker
        Broker ~~~ SlotD

        SlotB ==>|"1. POST /calls (1F 호출 + Callback 등록)<br/>→ 202 Accepted 응답"| SlotC
        SlotC -.->|"2. 역방향 HTTP Webhook 콜백<br/>(1F 도착 & HELD_OPEN)"| SlotB
        SlotB ==>|"3. VDA 5050 탑승 구간 연장<br/>(updateId:2, N2_WAIT→N3_CABIN)"| Broker
        Broker ==>|"4. 케이지 내부 안전 진입"| SlotD
    end

    style Guard fill:#5b21b6,stroke:#a78bfa,stroke-width:2px,color:#ffffff
    style Bridge fill:#1e293b,stroke:#64748b,stroke-width:1px,color:#cbd5e1
```